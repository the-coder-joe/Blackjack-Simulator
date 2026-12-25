using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

[Flags]
public enum SetupChange { None = 0, Setup = 1, Issues = 2, Match = 4, Run = 8, Storage = 16, All = 31 }

/// <summary>Inputs the user types. Invalid text stays visible, adds an error and leaves the setup unchanged.</summary>
public enum SetupInput { Cut, FixedRounds, Burns, PayoutNumerator, PayoutDenominator, MaxHands, Amount, Seed, Workers, TableMinimum, TableMaximum }

public enum SetupRunPhase { Idle, Running, Stopping, Saved, Discarded, Failed, PreparingArchive, Saving }

/// <summary>PlayerIndex is the analyzed player's position in the run's config, not its archive ID.</summary>
public sealed record SetupRunState(SetupRunPhase Phase, SimulationProgress? Progress = null, Guid? RunId = null,
    int PlayerIndex = 0, string? Error = null);

/// <summary>Target is what repeating the result will run.</summary>
public sealed record SetupMatch(Guid RunId, int PlayerIndex, ulong DealerRounds, SimulationTarget Target);

/// <summary>Counts typed for one player. They follow the same rules as SetupInput.</summary>
public enum PlayerInput { SecondSpotAt, EnterAt, LeaveAt }

/// <summary>A problem to list. Input or PlayerInput is set when typed text is the cause.</summary>
public sealed record SetupProblem(SetupIssue Issue, SetupInput? Input = null, PlayerInput? PlayerInput = null);

/// <summary>
/// Everything Game setup shows, with no Avalonia types. Use on the thread owning the captured context.
/// </summary>
public sealed partial class SetupViewModel : IAsyncDisposable
{
    private sealed record Draft(string Text, SetupIssue Issue);

    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private readonly RunRepository repository;
    private readonly Func<SetupResolution, CancellationToken, Task<CatalogRun?>> findMatch;
    private readonly WorkspaceStore workspaceStore;
    private readonly string workspaceFolder;
    private readonly SetupLibraryStore libraryStore;
    private readonly string libraryPath;
    private readonly Dictionary<SetupInput, Draft> drafts = [];
    private readonly object notificationGate = new();
    private readonly string? loadProblem;

    private WorkspaceSnapshot snapshot = new();
    private SetupResolution resolution;
    private SetupLibrary writtenLibrary;
    private WorkspaceSnapshot? writtenSnapshot;
    private CancellationTokenSource? saveDelay;
    private Task saveTail = Task.CompletedTask;
    private int saveRevision;
    private bool dirty;
    private volatile bool disposed;

    private CancellationTokenSource? matchRequest;
    private RunSummary? matched;
    private SetupRun? activeRun;

    /// <summary>Loads the saved setup and library from dataFolder. Never throws for an unreadable file.</summary>
    public SetupViewModel(RunRepository repository, string dataFolder)
        : this(repository, dataFolder, (resolution, token) => repository.FindMatchAsync(resolution, cancellationToken: token)) { }

    internal SetupViewModel(RunRepository repository, string dataFolder,
        Func<SetupResolution, CancellationToken, Task<CatalogRun?>> findMatch)
    {
        this.repository = repository;
        this.findMatch = findMatch;
        workspaceFolder = Path.GetFullPath(Path.Combine(dataFolder, "workspaces"));
        workspaceStore = new(workspaceFolder);
        libraryPath = Path.GetFullPath(Path.Combine(dataFolder, "setup-library.json"));
        libraryStore = new(libraryPath);

        var problems = new List<string>();
        try
        {
            snapshot = RestoreWorkspace(problems) ?? snapshot;
        }
        catch (Exception error) when (StorageError(error))
        {
            problems.Add($"Could not open your saved setup \"{workspaceFolder}\". Changes will be saved in a new file.");
        }

        Library = new();
        try
        {
            Library = libraryStore.Load();
            CanEditLibrary = true;
        }
        catch (Exception error) when (StorageError(error))
        {
            problems.Add($"Could not open your saved players, strategies and counts at \"{libraryPath}\". " +
                "Library editing is disabled and the original file has been kept. " +
                "Restore a working copy at that path and reopen the app to edit the library.");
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

    private WorkspaceSnapshot? RestoreWorkspace(List<string> problems)
    {
        FileInfo[] files;
        try
        {
            files = new DirectoryInfo(workspaceFolder).EnumerateFiles("*.bjworkspace")
                .Where(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "D", out _))
                .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal)
                .ToArray();
        }
        catch (DirectoryNotFoundException) { return null; }
        if (files.Length == 0) return null;

        var newestByFileTime = files[0];
        var candidates = files.Select(file => (File: file, SavedAt: ReadSaveTime(file)))
            .OrderByDescending(entry => entry.SavedAt ?? entry.File.LastWriteTimeUtc).ToArray();
        var newestBySaveTime = candidates.FirstOrDefault(entry => entry.SavedAt.HasValue).File;
        var unreadable = new List<FileInfo>();
        WorkspaceSnapshot? restored = null;
        foreach (var (file, _) in candidates)
        {
            // After recovery, only files that could warrant a warning still need checking.
            var reportFailure = file == newestByFileTime || file == newestBySaveTime;
            if (restored != null && !reportFailure) continue;
            try
            {
                var candidate = workspaceStore.Open(Guid.Parse(Path.GetFileNameWithoutExtension(file.Name)));
                if (candidate.Setup is { } setup && (setup.Game == null || setup.Players == null || setup.Seats == null ||
                    setup.Players.Any(player => player == null) || setup.Seats.Any(seat => seat == null)))
                    throw new InvalidDataException("The game setup is incomplete.");
                if (candidate.Queue == null || candidate.Queue.Any(entry => entry == null || entry.Id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(entry.Name) || entry.Target.Count == 0 || !Enum.IsDefined(entry.Target.Kind)) ||
                    candidate.Queue.Select(entry => entry.Id).Distinct().Count() != candidate.Queue.Count)
                    throw new InvalidDataException("The saved queue is incomplete or damaged.");
                restored ??= candidate;
            }
            catch (Exception error) when (StorageError(error) || error is NullReferenceException)
            {
                if (reportFailure) unreadable.Add(file);
            }
        }
        foreach (var file in unreadable)
        {
            var destination = restored == null ? "a new file" : $"your recovered setup \"{restored.Name}\"";
            problems.Add($"Could not open your saved setup \"{file.FullName}\". The file has been kept. Changes will be saved in {destination}.");
        }
        return restored;
    }

    private static DateTimeOffset? ReadSaveTime(FileInfo file)
    {
        try
        {
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            // WorkspaceStore writes the timestamp in the header, before the potentially large payload.
            Span<byte> header = stackalloc byte[4096];
            int length = stream.ReadAtLeast(header, header.Length, false);
            var reader = new Utf8JsonReader(header[..length], length < header.Length, default);
            while (reader.Read())
            {
                if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName ||
                    !reader.ValueTextEquals(nameof(WorkspaceSnapshot.SavedAtUtc))) continue;
                if (!reader.Read()) break;
                return reader.TokenType == JsonTokenType.String && reader.TryGetDateTimeOffset(out var savedAt) &&
                    savedAt != default ? savedAt : null;
            }
            if (length < header.Length) return null;
            stream.Position = 0;
            var metadata = JsonSerializer.Deserialize<WorkspaceInfo>(stream);
            return metadata?.SavedAtUtc is { } timestamp && timestamp != default ? timestamp : null;
        }
        catch (Exception error) when (StorageError(error)) { return null; }
    }

    public event Action<SetupChange>? Changed;

    public GameSetup Setup { get; private set; }
    public SetupLibrary Library { get; private set; }
    public bool CanEditLibrary { get; }
    /// <summary>Errors first, then warnings, then notes. Includes invalid typed text.</summary>
    public ImmutableList<SetupProblem> Problems { get; private set; } = [];
    public bool CanRun => !IsRunActive && !editingQueue && resolution.Config != null &&
        !Problems.Any(problem => problem.Issue.Severity == SetupSeverity.Error);

    public bool IsRunActive => activeRun != null || activeQueue != null;

    /// <summary>Applies a change to the setup, resolves again and schedules a save.</summary>
    public void Update(Func<GameSetup, GameSetup> change) => ApplySetup(change(Setup), Library);

    /// <summary>Applies a library edit and its setup changes together. Returns false if the library could not be loaded.</summary>
    public bool Update(Func<GameSetup, SetupLibrary, (GameSetup Setup, SetupLibrary Library)> change)
    {
        if (!CanEditLibrary) return false;
        var (setup, library) = change(Setup, Library);
        ApplySetup(setup, library);
        return true;
    }

    public bool UpdateLibrary(Func<SetupLibrary, SetupLibrary> change) =>
        Update((setup, library) => (setup, change(library)));

    private void ApplySetup(GameSetup setup, SetupLibrary library, SetupResolution? resolved = null,
        SetupChange flags = SetupChange.None)
    {
        if (setup != Setup || library != Library)
        {
            var previous = Setup;
            var previousLibrary = Library;
            bool hadConfig = resolution.Config != null;
            PrunePlayerDrafts(setup, library);
            if (resolved == null && (setup.Game.NaturalNumerator, setup.Game.NaturalDenominator) !=
                (Setup.Game.NaturalNumerator, Setup.Game.NaturalDenominator))
            {
                drafts.Remove(SetupInput.PayoutNumerator);
                drafts.Remove(SetupInput.PayoutDenominator);
            }
            Setup = setup;
            Library = library;
            resolution = resolved ?? SetupResolver.Resolve(setup, library);
            RecheckDrafts();
            flags |= SetupChange.Setup;
            if (!hadConfig || resolution.Config == null || previousLibrary != Library ||
                Setup with { TableMinimum = previous.TableMinimum, TableMaximum = previous.TableMaximum } != previous)
                flags |= RefreshMatch();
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
            SetupInput.TableMinimum => Setup.TableMinimum,
            SetupInput.TableMaximum => Setup.TableMaximum,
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
                SetDraft(input, text, input == SetupInput.Seed ? "Enter a nonnegative whole number for the random seed." : WorkerError);
            return;
        }

        var candidate = ParseSetupInput(input, text);
        if (candidate == null)
        {
            SetDraft(input, text, NumberError(input));
            return;
        }
        var resolved = candidate == Setup ? resolution : SetupResolver.Resolve(candidate, Library);
        if (InputIssue(input, resolved) is { } error)
        {
            SetDraft(input, text, error.Message);
            return;
        }
        var flags = drafts.Remove(input) ? SetupChange.Setup : SetupChange.None;
        ApplySetup(candidate, Library, resolved, flags);
    }

    private GameSetup? ParseSetupInput(SetupInput input, string text)
    {
        var game = Setup.Game;
        GameSetup? candidate = null;
        if (input is SetupInput.TableMinimum or SetupInput.TableMaximum)
        {
            decimal? amount = null;
            if (!string.IsNullOrWhiteSpace(text))
            {
                if (!decimal.TryParse(text, NumberStyles.Integer | NumberStyles.AllowDecimalPoint,
                    CultureInfo.CurrentCulture, out decimal bet)) return null;
                amount = bet;
            }
            candidate = input == SetupInput.TableMinimum ? Setup with { TableMinimum = amount } :
                Setup with { TableMaximum = amount };
        }
        else if (input == SetupInput.Amount)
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
        // Zero rounds means shuffling at a cut, which has its own button.
        else if (int.TryParse(text, out int value) && (input != SetupInput.FixedRounds || value != 0))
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

        return candidate;
    }

    private static string NumberError(SetupInput input) => input switch
    {
        SetupInput.FixedRounds => "Enter a whole number, 1 or more.",
        SetupInput.TableMinimum or SetupInput.TableMaximum => "Enter a dollar amount or leave it blank.",
        _ => "Enter a whole number."
    };

    private static SetupIssue? InputIssue(SetupInput input, SetupResolution resolved) =>
        resolved.Issues.Find(issue => issue.Severity == SetupSeverity.Error && (issue.Field == Field(input) ||
            input == SetupInput.TableMaximum && issue.Message == SetupResolver.BetLimitOrderError));

    private void RecheckDrafts()
    {
        // Applying one draft can change the validity of another. Each pass either removes a draft or finishes.
        bool applied;
        do
        {
            applied = false;
            foreach (var (input, draft) in drafts.OrderBy(pair => pair.Key).ToArray())
            {
                if (!IsActive(input) || input is SetupInput.Seed or SetupInput.Workers) continue;
                if (ParseSetupInput(input, draft.Text) is not { } candidate)
                {
                    drafts[input] = draft with { Issue = draft.Issue with { Message = NumberError(input) } };
                    continue;
                }
                var resolved = candidate == Setup ? resolution : SetupResolver.Resolve(candidate, Library);
                var issue = InputIssue(input, resolved);
                // The resolver checks burn cards before either shoe length. Wait until it can validate the draft.
                if (input is SetupInput.Cut or SetupInput.FixedRounds)
                    issue ??= InputIssue(SetupInput.Burns, resolved);
                if (issue != null)
                {
                    drafts[input] = draft with { Issue = draft.Issue with { Message = issue.Message } };
                    continue;
                }
                drafts.Remove(input);
                Setup = candidate;
                resolution = resolved;
                applied = true;
            }
        } while (applied);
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
        SetupInput.TableMinimum => SetupField.TableMinimum,
        SetupInput.TableMaximum => SetupField.TableMaximum,
        _ => throw new ArgumentOutOfRangeException(nameof(input))
    };

    private bool IsActive(SetupInput input) => input switch
    {
        SetupInput.Cut => Setup.Game.FixedRounds == 0,
        SetupInput.FixedRounds => Setup.Game.FixedRounds != 0,
        _ => true
    };

    private SetupChange UpdateProblems()
    {
        var typed = drafts.Where(pair => IsActive(pair.Key)).OrderBy(pair => pair.Key)
            .Select(pair => new SetupProblem(pair.Value.Issue, pair.Key)).ToArray();
        var problems = typed.Concat(resolution.Issues
            .Where(issue => !typed.Any(problem => issue.Severity == SetupSeverity.Error && issue.Field == problem.Issue.Field))
            .Select(issue => new SetupProblem(issue))).Concat(PlayerDraftProblems())
            .OrderByDescending(problem => problem.Issue.Severity).ToImmutableList();
        if (Problems.SequenceEqual(problems)) return SetupChange.None;
        Problems = problems;
        return SetupChange.Issues;
    }

    private readonly Dictionary<(Guid Player, PlayerInput Input), string> playerDrafts = [];

    /// <summary>Text that was typed for a player's count and is not valid. Null when the setting is current.</summary>
    public string? PlayerText(Guid player, PlayerInput input) => playerDrafts.GetValueOrDefault((player, input));

    /// <summary>Blank means any count for entry and never for leaving. A second spot needs a number.</summary>
    public void SetPlayerText(Guid playerId, PlayerInput input, string text)
    {
        if (Setup.Players.Find(player => player.Id == playerId) is not { } player ||
            Library.Settings(player) is not { } settings) return;
        int? value = null;
        var valid = input != PlayerInput.SecondSpotAt && string.IsNullOrWhiteSpace(text);
        if (int.TryParse(text.Replace('\u2212', '-'), NumberStyles.Integer, CultureInfo.CurrentCulture, out var number))
            (value, valid) = (number, true);
        if (!valid)
        {
            if (PlayerText(playerId, input) == text) return;
            playerDrafts[(playerId, input)] = text;
            Notify(SetupChange.Setup | UpdateProblems());
            return;
        }
        var flags = playerDrafts.Remove((playerId, input)) ? SetupChange.Setup : SetupChange.None;
        settings = input switch
        {
            PlayerInput.SecondSpotAt => settings with { SecondSpotAt = value },
            PlayerInput.EnterAt => settings with { EnterAt = value },
            _ => settings with { LeaveAt = value }
        };
        ApplySetup(SetupEditing.SetSettings(Setup, Library, playerId, settings), Library, flags: flags);
    }

    /// <summary>Drops typed text when an explicit choice replaces or removes its control.</summary>
    public void ClearPlayerText(Guid playerId, params PlayerInput[] inputs)
    {
        var removed = false;
        foreach (var input in inputs) removed |= playerDrafts.Remove((playerId, input));
        if (removed) Notify(SetupChange.Setup | UpdateProblems());
    }

    // A draft goes with its player, its control, or a new value for its setting.
    private void PrunePlayerDrafts(GameSetup setup, SetupLibrary library)
    {
        foreach (var key in playerDrafts.Keys.ToArray())
        {
            var player = setup.Players.Find(value => value.Id == key.Player);
            var now = player == null ? null : library.Settings(player);
            var before = Setup.Players.Find(value => value.Id == key.Player) is { } old ? Library.Settings(old) : null;
            static int? Value(PlayerSettings? settings, PlayerInput input) => input switch
            {
                PlayerInput.SecondSpotAt => settings?.SecondSpotAt,
                PlayerInput.EnterAt => settings?.EnterAt,
                _ => settings?.LeaveAt
            };
            if (now?.CountId == null || Value(now, key.Input) != Value(before, key.Input) ||
                (key.Input == PlayerInput.SecondSpotAt &&
                    !setup.Seats.Any(seat => seat.PlayerId == key.Player && seat.Slot == 2)))
                playerDrafts.Remove(key);
        }
    }

    private IEnumerable<SetupProblem> PlayerDraftProblems() => playerDrafts.Keys.OrderBy(key => key.Player)
        .ThenBy(key => key.Input).Select(key =>
        {
            var name = Setup.Players.Find(player => player.Id == key.Player)?.Name;
            var (field, what) = key.Input switch
            {
                PlayerInput.SecondSpotAt => (SetupField.EntryRules, "second spot"),
                PlayerInput.EnterAt => (SetupField.EntryRules, "entry"),
                _ => (SetupField.LeaveAt, "leaving")
            };
            return new SetupProblem(new(SetupSeverity.Error, SetupSection.Entry,
                $"Enter a whole number for {name}'s {what} count.", key.Player, Field: field), PlayerInput: key.Input);
        });

    private static readonly string WorkerError = $"Enter 1 to {SimulationRunOptions.MaxWorkerCount} CPU threads, or leave it blank for automatic.";
    private static bool ValidWorkers(int workers) => SimulationRunOptions.IsValidWorkerCount(workers);

    public bool LowPriority
    {
        get => snapshot.LowPriority;
        set => ApplyRunSettings(snapshot with { LowPriority = value });
    }

    /// <summary>What Workers means when its box is empty.</summary>
    public int AutomaticWorkers => SimulationRunOptions.AutomaticWorkerCount;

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
        if (clear)
        {
            Match = null;
            matched = null;
        }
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
        RunSummary? found;
        try
        {
            found = (await Task.Run(() => findMatch(requested, token), token).ConfigureAwait(false))?.Summary;
        }
        catch (Exception)
        {
            // The catalog is optional for starting a new run.
            return;
        }
        var match = found == null ? null : new SetupMatch(found.Run.RunId, requested.Config!.Coverage[0].Player,
            found.Run.DealerRounds, SetupRun.RepeatTarget(found.Run));
        await OnContextAsync(() =>
        {
            if (token.IsCancellationRequested || Match == match) return;
            Match = match;
            matched = found;
            Notify(SetupChange.Match);
        }).ConfigureAwait(false);
    }

    public SetupRunState Run { get; private set; } = new(SetupRunPhase.Idle);
    /// <summary>The Table page's limits. A matching result uses these because the cards do not depend on them.</summary>
    public TableBetLimits CurrentBetLimits => new(Setup.TableMinimum, Setup.TableMaximum);
    public TableBetLimits ResultBetLimits(Guid runId) => snapshot.RunBetLimits?.GetValueOrDefault(runId) ?? default;
    internal ImmutableList<string> CurrentPlayerNames => resolution.PlayerNames;
    internal ImmutableList<string>? ResultPlayerNames(Guid runId) => snapshot.RunPlayerNames?.GetValueOrDefault(runId);
    /// <summary>Completes after the terminal update, and reports failures from run notifications.</summary>
    public Task RunFinished { get; private set; } = Task.CompletedTask;

    private SimulationRunOptions RunOptions => new(snapshot.Workers, LowPriority: LowPriority);

    /// <summary>Deals new cards, even when a saved result has the same seed.</summary>
    public void StartRun()
    {
        if (disposed || !CanRun) return;
        Follow(SetupRun.Start(repository, Setup, Library, snapshot.Seed, RunOptions, snapshot.Queue),
            resolution.Config!.Coverage[0].Player, CurrentBetLimits, CurrentPlayerNames);
    }

    /// <summary>Deals the matching saved result's cards again and saves them as another result.</summary>
    public void RepeatMatch()
    {
        if (disposed || !CanRun || Match is not { } match || matched is not { } saved) return;
        Follow(SetupRun.Repeat(repository, saved, RunOptions), match.PlayerIndex, CurrentBetLimits, CurrentPlayerNames);
    }

    private void Follow(SetupRun session, int playerIndex, TableBetLimits limits, ImmutableList<string> names)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        activeRun = session;
        CurrentScenario = null;
        Run = new(SetupRunPhase.Running, PlayerIndex: playerIndex);
        RunFinished = finished.Task;
        try { Notify(SetupChange.Run); }
        finally { _ = Task.Run(() => RelayRunAsync(session, playerIndex, limits, names, finished)); }
    }

    public void StopAndSave() => RequestStop(discard: false);
    public void CancelAndDiscard() => RequestStop(discard: true);

    private void RequestStop(bool discard)
    {
        if (!IsRunActive || IsStopping || (discard && Run.Phase == SetupRunPhase.Saving)) return;
        var mode = discard ? SimulationStopMode.CancelAndDiscard : SimulationStopMode.StopAndSave;
        if (activeQueue != null)
        {
            queueStopping = true;
            activeQueue.Stop(mode);
        }
        else if (!activeRun!.TryStop(mode)) return;
        if (Run.Phase is SetupRunPhase.Running or SetupRunPhase.PreparingArchive)
            Run = Run with { Phase = SetupRunPhase.Stopping };
        Notify(SetupChange.Run);
    }

    private async Task RelayRunAsync(SetupRun session, int playerIndex, TableBetLimits limits, ImmutableList<string> names,
        TaskCompletionSource finished)
    {
        var errors = new List<Exception>();
        try
        {
            await foreach (var update in session.ReadUpdatesAsync().ConfigureAwait(false))
            {
                await OnContextAsync(() =>
                {
                    if (update.Terminal is not { } terminal)
                    {
                        var state = Run with { Phase = RunPhase(update.Stage), Progress = update.Progress };
                        if (Run == state) return;
                        Run = state;
                        NotifyRun();
                        return;
                    }

                    SetRunOutcome(terminal, update.Progress, playerIndex, limits, names);
                    if (Run.RunId != null) ScheduleSave(immediate: true);
                    activeRun = null;
                    NotifyRun();
                }).ConfigureAwait(false);
            }
            await session.Completion.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            errors.Add(error);
        }
        finally
        {
            if (errors.Count == 0) finished.SetResult();
            else
            {
                finished.SetException(errors);
                // RunFinished still faults for awaiters. The UI may start a run without awaiting it.
                _ = finished.Task.Exception;
            }
        }

        void NotifyRun()
        {
            try { Notify(SetupChange.Run); }
            catch (Exception error) { errors.Add(error); }
        }
    }

    private SetupRunPhase RunPhase(SetupRunStage stage) => stage switch
    {
        SetupRunStage.Publishing => SetupRunPhase.Saving,
        _ when IsStopping => SetupRunPhase.Stopping,
        SetupRunStage.PreparingArchive => SetupRunPhase.PreparingArchive,
        _ => SetupRunPhase.Running
    };

    private void SetRunOutcome(SetupRunResult terminal, SimulationProgress? progress, int playerIndex, TableBetLimits limits,
        ImmutableList<string>? names)
    {
        Run = terminal switch
        {
            { RunId: Guid id } => new(SetupRunPhase.Saved, progress, id, playerIndex),
            { Status: SimulationStatus.Discarded or SimulationStatus.StoppedEmpty } =>
                new(SetupRunPhase.Discarded, progress, PlayerIndex: playerIndex),
            _ => new(SetupRunPhase.Failed, progress, PlayerIndex: playerIndex,
                Error: terminal.Error?.GetBaseException().Message ?? "No result could be saved.")
        };
        if (Run.RunId is not Guid runId) return;
        if (names != null)
            snapshot = snapshot with
            {
                RunPlayerNames = (snapshot.RunPlayerNames ?? ImmutableDictionary<Guid, ImmutableList<string>>.Empty)
                    .SetItem(runId, names)
            };
        if (limits.IsSet)
            snapshot = snapshot with
            {
                RunBetLimits = (snapshot.RunBetLimits ?? ImmutableDictionary<Guid, TableBetLimits>.Empty).SetItem(runId, limits)
            };
        RefreshMatch(clear: false);
    }

    /// <summary>A file that could not be read or written, for display. Null when storage is fine.</summary>
    public string? StorageProblem { get; private set; }

    /// <summary>The last write failed or has not happened yet.</summary>
    public bool HasUnsavedChanges => dirty;

    private void ScheduleSave(bool immediate = false)
    {
        snapshot = snapshot with
        {
            Id = snapshot.Id == Guid.Empty ? Guid.NewGuid() : snapshot.Id,
            Setup = Setup,
            Config = resolution.Config ?? snapshot.Config
        };
        dirty = true;
        QueueSave(immediate);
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
            try { await previous.ConfigureAwait(false); }
            catch (Exception) { } // The previous save already reports its own failure.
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
        if (writtenLibrary != library)
        {
            if (!CanEditLibrary) return "Library changes cannot be saved until the library is restored.";
            try
            {
                libraryStore.Save(library);
                writtenLibrary = library;
            }
            catch (Exception error) when (StorageError(error))
            {
                // A setup can refer to an item from this write.
                return $"Could not save your players, strategies and counts at \"{libraryPath}\".";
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
                return $"Could not save your setup \"{path}\".";
            }
        }
        return null;
    }

    private static bool StorageError(Exception error) => error is IOException or UnauthorizedAccessException or
        JsonException or NotSupportedException or InvalidDataException or ArgumentException or InvalidOperationException;

    public async ValueTask DisposeAsync()
    {
        lock (notificationGate)
        {
            if (disposed) return;
            disposed = true;
        }
        var run = RunFinished.IsCompleted ? Task.CompletedTask : RunFinished;
        matchRequest?.Cancel();
        matchRequest?.Dispose();
        activeRun?.CancelAndDiscard();
        activeQueue?.Stop(SimulationStopMode.CancelAndDiscard);
        try
        {
            await QueueEditFinished;
            await Task.WhenAll(SaveNowAsync(), run).ConfigureAwait(false);
        }
        finally { saveDelay?.Dispose(); }
    }

    private void Notify(SetupChange flags)
    {
        if (flags == SetupChange.None) return;
        lock (notificationGate)
        {
            if (!disposed) Changed?.Invoke(flags);
        }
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
