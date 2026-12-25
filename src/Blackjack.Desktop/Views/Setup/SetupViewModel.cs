using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

[Flags]
public enum SetupChange { None = 0, Setup = 1, Issues = 2, Match = 4, Run = 8, Storage = 16, All = 31 }

/// <summary>Inputs the user types. Invalid text stays visible, adds an error and leaves the setup unchanged.</summary>
public enum SetupInput { Cut, FixedRounds, Burns, PayoutNumerator, PayoutDenominator, MaxHands, Amount, Seed, Workers }

public enum SetupRunPhase { Idle, Running, Stopping, Saved, Discarded, Failed }

/// <summary>PlayerIndex is the analyzed player's position in the run's config, not its archive ID.</summary>
public sealed record SetupRunState(SetupRunPhase Phase, SimulationProgress? Progress = null, Guid? RunId = null,
    int PlayerIndex = 0, string? Error = null);

public sealed record SetupMatch(Guid RunId, int PlayerIndex, ulong DealerRounds);

/// <summary>A problem to list. Input is set when typed text is the cause.</summary>
public sealed record SetupProblem(SetupIssue Issue, SetupInput? Input = null);

/// <summary>
/// Everything Game setup shows, with no Avalonia types. Use on the thread owning the captured context.
/// </summary>
public sealed class SetupViewModel : IAsyncDisposable
{
    private sealed record Draft(string Text, SetupIssue Issue);

    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private readonly RunRepository repository;
    private readonly Func<CancellationToken, Task<IReadOnlyList<CatalogRun>>> catalog;
    private readonly WorkspaceStore workspaceStore;
    private readonly string workspaceFolder;
    private readonly SetupLibraryStore libraryStore;
    private readonly string libraryPath;
    private readonly Dictionary<SetupInput, Draft> drafts = [];
    private readonly string? loadProblem;
    private readonly bool libraryWritable;

    private WorkspaceSnapshot snapshot = new();
    private SetupResolution resolution;
    private SetupLibrary writtenLibrary;
    private WorkspaceSnapshot? writtenSnapshot;
    private CancellationTokenSource? saveDelay;
    private Task saveTail = Task.CompletedTask;
    private int saveRevision;
    private bool dirty;
    private bool disposed;

    private CancellationTokenSource? matchRequest;
    private SetupRun? activeRun;

    /// <summary>Loads the saved setup and library from dataFolder. Never throws for an unreadable file.</summary>
    public SetupViewModel(RunRepository repository, string dataFolder)
        : this(repository, dataFolder, token => repository.FindAsync(cancellationToken: token)) { }

    internal SetupViewModel(RunRepository repository, string dataFolder,
        Func<CancellationToken, Task<IReadOnlyList<CatalogRun>>> catalog)
    {
        this.repository = repository;
        this.catalog = catalog;
        workspaceFolder = Path.GetFullPath(Path.Combine(dataFolder, "workspaces"));
        workspaceStore = new(workspaceFolder);
        libraryPath = Path.GetFullPath(Path.Combine(dataFolder, "setup-library.json"));
        libraryStore = new(libraryPath);

        var problems = new List<string>();
        var workspacePath = workspaceFolder;
        try
        {
            var current = FindWorkspace();
            if (current != null)
            {
                workspacePath = current.FullName;
                var restored = workspaceStore.Open(Guid.Parse(Path.GetFileNameWithoutExtension(current.Name)));
                if (restored.Setup is { } setup && (setup.Game == null || setup.Players == null || setup.Seats == null ||
                    setup.Players.Any(player => player == null) || setup.Seats.Any(seat => seat == null)))
                    throw new InvalidDataException("The game setup is incomplete.");
                snapshot = restored;
            }
        }
        catch (Exception error) when (StorageError(error))
        {
            problems.Add($"Could not open the workspace \"{workspacePath}\". Changes will be saved in a new workspace.");
        }

        Library = new();
        try
        {
            Library = libraryStore.Load();
            libraryWritable = true;
        }
        catch (Exception error) when (StorageError(error))
        {
            problems.Add($"Could not open the setup library \"{libraryPath}\". Its file has been kept.");
        }

        loadProblem = problems.Count == 0 ? null : string.Join(Environment.NewLine, problems);
        StorageProblem = loadProblem;
        writtenLibrary = Library;
        Setup = snapshot.Setup ?? GameSetup.Default();
        resolution = SetupResolver.Resolve(Setup, Library);
        if (resolution.Config is { } config) snapshot = snapshot with { Config = config };
        UpdateProblems();
        if (snapshot.Workers is int workers && !ValidWorkers(workers))
            SetDraft(SetupInput.Workers, workers.ToString(CultureInfo.CurrentCulture), WorkerError);
        RefreshMatch();
    }

    private FileInfo? FindWorkspace()
    {
        try
        {
            return new DirectoryInfo(workspaceFolder).EnumerateFiles("*.bjworkspace")
                .Where(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "D", out _))
                .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal)
                .FirstOrDefault();
        }
        catch (DirectoryNotFoundException) { return null; }
    }

    public event Action<SetupChange>? Changed;

    public GameSetup Setup { get; private set; }
    public SetupLibrary Library { get; private set; }
    /// <summary>Errors first, then warnings, then notes. Includes invalid typed text.</summary>
    public ImmutableList<SetupProblem> Problems { get; private set; } = [];
    public bool CanRun => activeRun == null && resolution.Config != null &&
        !Problems.Any(problem => problem.Issue.Severity == SetupSeverity.Error);

    /// <summary>Applies a change to the setup, resolves again and schedules a save.</summary>
    public void Update(Func<GameSetup, GameSetup> change) => ApplySetup(change(Setup), Library);

    public void UpdateLibrary(Func<SetupLibrary, SetupLibrary> change) => ApplySetup(Setup, change(Library));

    private void ApplySetup(GameSetup setup, SetupLibrary library, SetupResolution? resolved = null,
        SetupChange flags = SetupChange.None)
    {
        if (setup != Setup || library != Library)
        {
            if (resolved == null && (setup.Game.NaturalNumerator, setup.Game.NaturalDenominator) !=
                (Setup.Game.NaturalNumerator, Setup.Game.NaturalDenominator))
            {
                drafts.Remove(SetupInput.PayoutNumerator);
                drafts.Remove(SetupInput.PayoutDenominator);
            }
            Setup = setup;
            Library = library;
            resolution = resolved ?? SetupResolver.Resolve(setup, library);
            flags |= SetupChange.Setup | RefreshMatch();
            ScheduleSave();
        }
        else if (flags != SetupChange.None) RetryFailedSave();
        Notify(flags | UpdateProblems());
    }

    /// <summary>The text to show: what was typed if it is invalid, otherwise the current value.</summary>
    public string Text(SetupInput input)
    {
        if (drafts.TryGetValue(input, out var draft)) return draft.Text;
        IFormattable? value = input switch
        {
            SetupInput.Cut => Setup.Game.Cut,
            SetupInput.FixedRounds => Setup.Game.FixedRounds,
            SetupInput.Burns => Setup.Game.Burns,
            SetupInput.PayoutNumerator => Setup.Game.NaturalNumerator,
            SetupInput.PayoutDenominator => Setup.Game.NaturalDenominator,
            SetupInput.MaxHands => Setup.Game.MaxHands,
            SetupInput.Amount => Setup.Target.Count,
            SetupInput.Seed => snapshot.Seed,
            SetupInput.Workers => snapshot.Workers,
            _ => throw new ArgumentOutOfRangeException(nameof(input))
        };
        return value?.ToString(null, CultureInfo.CurrentCulture) ?? "";
    }

    /// <summary>Null when the text is valid.</summary>
    public string? InputError(SetupInput input) => drafts.GetValueOrDefault(input)?.Issue.Message;

    /// <summary>Clears a draft when a control is replaced by an explicit selection.</summary>
    public void ClearText(SetupInput input)
    {
        if (!drafts.Remove(input)) return;
        RetryFailedSave();
        Notify(SetupChange.Setup | UpdateProblems());
    }

    public void SetText(SetupInput input, string text)
    {
        if (input is SetupInput.Seed or SetupInput.Workers)
        {
            if (input == SetupInput.Seed && ulong.TryParse(text, out ulong seed))
                ApplyRunSettings(snapshot with { Seed = seed }, input);
            else if (input == SetupInput.Workers && string.IsNullOrWhiteSpace(text))
                ApplyRunSettings(snapshot with { Workers = null }, input);
            else if (input == SetupInput.Workers && int.TryParse(text, out int workers) && ValidWorkers(workers))
                ApplyRunSettings(snapshot with { Workers = workers }, input);
            else
                SetDraft(input, text, input == SetupInput.Seed ? "Enter a nonnegative whole number for the seed." : WorkerError);
            return;
        }

        var game = Setup.Game;
        GameSetup? candidate = null;
        if (input == SetupInput.Amount)
        {
            if (ulong.TryParse(text, NumberStyles.Integer | NumberStyles.AllowThousands,
                CultureInfo.CurrentCulture, out ulong amount))
                candidate = Setup with { Target = Setup.Target with { Count = amount } };
        }
        else if (input is SetupInput.PayoutNumerator or SetupInput.PayoutDenominator)
        {
            if (uint.TryParse(text, out uint payout))
                candidate = Setup with { Game = input == SetupInput.PayoutNumerator
                    ? game with { NaturalNumerator = payout } : game with { NaturalDenominator = payout } };
        }
        else if (int.TryParse(text, out int value))
        {
            candidate = Setup with { Game = input switch
            {
                SetupInput.Cut => game with { Cut = value },
                SetupInput.FixedRounds => game with { FixedRounds = value },
                SetupInput.Burns => game with { Burns = value },
                SetupInput.MaxHands => game with { MaxHands = value },
                _ => throw new ArgumentOutOfRangeException(nameof(input))
            } };
        }

        if (candidate == null)
        {
            SetDraft(input, text, "Enter a whole number.");
            return;
        }
        var resolved = candidate == Setup ? resolution : SetupResolver.Resolve(candidate, Library);
        var error = resolved.Issues.Find(issue => issue.Severity == SetupSeverity.Error && issue.Field == Field(input));
        if (error != null)
        {
            SetDraft(input, text, error.Message);
            return;
        }
        var flags = drafts.Remove(input) ? SetupChange.Setup : SetupChange.None;
        ApplySetup(candidate, Library, resolved, flags);
    }

    private void SetDraft(SetupInput input, string text, string message)
    {
        var section = input is SetupInput.Amount or SetupInput.Seed or SetupInput.Workers ? SetupSection.Run : SetupSection.Table;
        var draft = new Draft(text, new(SetupSeverity.Error, section, message, Field: Field(input)));
        if (drafts.GetValueOrDefault(input) == draft) return;
        drafts[input] = draft;
        RetryFailedSave();
        Notify(SetupChange.Setup | UpdateProblems());
    }

    private static SetupField Field(SetupInput input) => input switch
    {
        SetupInput.Cut => SetupField.Cut,
        SetupInput.FixedRounds => SetupField.FixedRounds,
        SetupInput.Burns => SetupField.Burns,
        SetupInput.PayoutNumerator or SetupInput.PayoutDenominator => SetupField.Payout,
        SetupInput.MaxHands => SetupField.MaxHands,
        SetupInput.Amount => SetupField.Target,
        SetupInput.Seed => SetupField.Seed,
        SetupInput.Workers => SetupField.Workers,
        _ => throw new ArgumentOutOfRangeException(nameof(input))
    };

    private SetupChange UpdateProblems()
    {
        var typed = drafts.Where(pair => pair.Key switch
        {
            SetupInput.Cut => Setup.Game.FixedRounds == 0,
            SetupInput.FixedRounds => Setup.Game.FixedRounds != 0,
            _ => true
        }).OrderBy(pair => pair.Key).Select(pair => new SetupProblem(pair.Value.Issue, pair.Key)).ToArray();
        var problems = typed.Concat(resolution.Issues
            .Where(issue => !typed.Any(problem => issue.Severity == SetupSeverity.Error && issue.Field == problem.Issue.Field))
            .Select(issue => new SetupProblem(issue))).OrderByDescending(problem => problem.Issue.Severity).ToImmutableList();
        if (Problems.SequenceEqual(problems)) return SetupChange.None;
        Problems = problems;
        return SetupChange.Issues;
    }

    private const string WorkerError = "Enter a positive worker count, or leave it blank for automatic.";
    private static bool ValidWorkers(int workers) => workers is > 0 and <= int.MaxValue / 2;

    public bool LowPriority
    {
        get => snapshot.LowPriority;
        set => ApplyRunSettings(snapshot with { LowPriority = value });
    }

    /// <summary>What Workers means when its box is empty.</summary>
    public int AutomaticWorkers => Math.Max(1, Environment.ProcessorCount - 1);

    private void ApplyRunSettings(WorkspaceSnapshot updated, SetupInput? input = null)
    {
        var flags = input is { } key && drafts.Remove(key) ? SetupChange.Setup : SetupChange.None;
        if (snapshot != updated)
        {
            snapshot = updated;
            ScheduleSave();
            flags |= SetupChange.Setup;
        }
        else if (flags != SetupChange.None) RetryFailedSave();
        Notify(flags | UpdateProblems());
    }

    public SetupMatch? Match { get; private set; }
    internal Task MatchLookup { get; private set; } = Task.CompletedTask;

    private SetupChange RefreshMatch(bool clear = true)
    {
        matchRequest?.Cancel();
        matchRequest?.Dispose();
        matchRequest = null;
        var flags = clear && Match != null ? SetupChange.Match : SetupChange.None;
        if (clear) Match = null;
        if (disposed || resolution.Config == null) MatchLookup = Task.CompletedTask;
        else
        {
            matchRequest = new();
            MatchLookup = FindMatchAsync(resolution, matchRequest.Token);
        }
        return flags;
    }

    private async Task FindMatchAsync(SetupResolution requested, CancellationToken token)
    {
        SetupMatch? match;
        try
        {
            match = await Task.Run(async () =>
            {
                var found = SetupRun.FindMatch(requested, await catalog(token).ConfigureAwait(false));
                return found == null ? null : new SetupMatch(found.Summary.Run.RunId,
                    requested.Config!.Coverage[0].Player, found.Summary.Run.DealerRounds);
            }, token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The catalog is optional for starting a new run.
            return;
        }
        await OnContextAsync(() =>
        {
            if (token.IsCancellationRequested || Match == match) return;
            Match = match;
            Notify(SetupChange.Match);
        }).ConfigureAwait(false);
    }

    public SetupRunState Run { get; private set; } = new(SetupRunPhase.Idle);
    /// <summary>Completes when no run is active and its last update has been applied.</summary>
    public Task RunFinished { get; private set; } = Task.CompletedTask;

    public void StartRun()
    {
        if (disposed || !CanRun) return;
        var playerIndex = resolution.Config!.Coverage[0].Player;
        var session = SetupRun.Start(repository, Setup, Library, snapshot.Seed, new(snapshot.Workers, LowPriority: LowPriority));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        activeRun = session;
        Run = new(SetupRunPhase.Running, PlayerIndex: playerIndex);
        RunFinished = finished.Task;
        try { Notify(SetupChange.Run); }
        finally { _ = Task.Run(() => RelayRunAsync(session, playerIndex, finished)); }
    }

    public void StopAndSave() => RequestStop(discard: false);
    public void CancelAndDiscard() => RequestStop(discard: true);

    private void RequestStop(bool discard)
    {
        if (activeRun == null || Run.Phase != SetupRunPhase.Running) return;
        if (discard) activeRun.CancelAndDiscard();
        else activeRun.StopAndSave();
        Run = Run with { Phase = SetupRunPhase.Stopping };
        Notify(SetupChange.Run);
    }

    private async Task RelayRunAsync(SetupRun session, int playerIndex, TaskCompletionSource finished)
    {
        try
        {
            await foreach (var update in session.ReadUpdatesAsync().ConfigureAwait(false))
            {
                await OnContextAsync(() =>
                {
                    if (update.Terminal is not { } terminal)
                    {
                        if (Run.Progress == update.Progress) return;
                        Run = Run with { Progress = update.Progress };
                        Notify(SetupChange.Run);
                        return;
                    }

                    Run = terminal switch
                    {
                        { RunId: Guid id } => new(SetupRunPhase.Saved, update.Progress, id, playerIndex),
                        { Status: SimulationStatus.Discarded or SimulationStatus.StoppedEmpty } =>
                            new(SetupRunPhase.Discarded, update.Progress, PlayerIndex: playerIndex),
                        _ => new(SetupRunPhase.Failed, update.Progress, PlayerIndex: playerIndex,
                            Error: terminal.Error?.GetBaseException().Message ?? "No result could be saved.")
                    };
                    activeRun = null;
                    if (Run.Phase == SetupRunPhase.Saved) RefreshMatch(clear: false);
                    Notify(SetupChange.Run);
                }).ConfigureAwait(false);
            }
        }
        finally { finished.TrySetResult(); }
    }

    /// <summary>A file that could not be read or written, for display. Null when storage is fine.</summary>
    public string? StorageProblem { get; private set; }

    private void ScheduleSave()
    {
        snapshot = snapshot with
        {
            Id = snapshot.Id == Guid.Empty ? Guid.NewGuid() : snapshot.Id,
            Setup = Setup,
            Config = resolution.Config ?? snapshot.Config
        };
        dirty = true;
        QueueSave(immediate: false);
    }

    private void RetryFailedSave()
    {
        if (dirty && StorageProblem != loadProblem) QueueSave(immediate: false);
    }

    /// <summary>Writes pending changes now.</summary>
    public Task SaveNowAsync()
    {
        if (dirty) QueueSave(immediate: true);
        return saveTail;
    }

    private void QueueSave(bool immediate)
    {
        saveDelay?.Cancel();
        saveDelay?.Dispose();
        saveDelay = new();
        var token = saveDelay.Token;
        var previous = saveTail;
        var saved = snapshot;
        var library = Library;
        var revision = ++saveRevision;
        saveTail = Task.Run(async () =>
        {
            if (!immediate)
            {
                try { await Task.Delay(500, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            // Even a superseded timer must keep the next write behind its predecessor.
            await previous.ConfigureAwait(false);
            if (!immediate && token.IsCancellationRequested) return;
            var problem = WriteFiles(saved, library);
            await OnContextAsync(() =>
            {
                if (revision != saveRevision) return;
                dirty = problem != null;
                var combined = loadProblem == null ? problem : problem == null ? loadProblem :
                    loadProblem + Environment.NewLine + problem;
                if (StorageProblem == combined) return;
                StorageProblem = combined;
                Notify(SetupChange.Storage);
            }).ConfigureAwait(false);
        });
    }

    private string? WriteFiles(WorkspaceSnapshot saved, SetupLibrary library)
    {
        string? problem = null;
        if (libraryWritable && writtenLibrary != library)
        {
            try
            {
                libraryStore.Save(library);
                writtenLibrary = library;
            }
            catch (Exception error) when (StorageError(error))
            {
                problem = $"Could not save the setup library \"{libraryPath}\".";
            }
        }
        if (writtenSnapshot != saved)
        {
            try
            {
                workspaceStore.Save(saved);
                writtenSnapshot = saved;
            }
            catch (Exception error) when (StorageError(error))
            {
                var path = Path.Combine(workspaceFolder, $"{saved.Id:D}.bjworkspace");
                var message = $"Could not save the workspace \"{path}\".";
                problem = problem == null ? message : problem + Environment.NewLine + message;
            }
        }
        return problem;
    }

    private static bool StorageError(Exception error) => error is IOException or UnauthorizedAccessException or
        JsonException or NotSupportedException or InvalidDataException or ArgumentException or InvalidOperationException;

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        matchRequest?.Cancel();
        matchRequest?.Dispose();
        try { await SaveNowAsync().ConfigureAwait(false); }
        catch (Exception) { }
        finally { saveDelay?.Dispose(); }
    }

    private void Notify(SetupChange flags)
    {
        if (flags != SetupChange.None) Changed?.Invoke(flags);
    }

    private Task OnContextAsync(Action action)
    {
        if (context == null || SynchronizationContext.Current == context)
        {
            action();
            return Task.CompletedTask;
        }

        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(_ =>
        {
            try
            {
                action();
                applied.SetResult();
            }
            catch (Exception error) { applied.SetException(error); }
        }, null);
        return applied.Task;
    }
}
