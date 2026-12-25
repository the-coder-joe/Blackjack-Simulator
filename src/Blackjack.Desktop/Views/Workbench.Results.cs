using System.Collections.Immutable;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using Blackjack.Application;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    readonly ResultsViewModel results = new();
    readonly ResultsView resultsView = new();
    bool resultsCanEdit;
    int archiveReads;
    const int simulationSubmissions = 0;
    readonly DispatcherTimer resultsTyping = new() { Interval = TimeSpan.FromMilliseconds(300) };
    // One visit to a field. However often it pauses, Undo and Escape return to what was there before it.
    (int Key, AnalysisInputs Before, ResultsDisplay? Shown, bool Recorded)? resultsEdit;
    // The figures before the last change, to say what it did.
    ResultsDisplay? resultsBefore;

    void SetupResults()
    {
        ResultsHost.Content = resultsView;
        ShowResults.Classes.Set("primary", true);
        ShowResults.Click += (_, _) => Guard(async () => { if (await LeaveEditor()) SetResultsVisible(true); });
        ShowGameSetup.Click += (_, _) =>
        {
            SetResultsVisible(false);
            GameSetupHost.IsVisible = true;
            HighlightDestination();
        };
        resultsView.GameSetupRequested += () => ShowGameSetup.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        resultsView.OpenResultRequested += () => OpenResult.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        OpenResult.Click += (_, _) => Guard(async () => { if (await LeaveEditor()) await OpenResultFile(); });
        resultsView.WagerDraftChanged += (count, text) => StageResultsDraft(count + 20, text);
        resultsView.WagerCommitted += _ => CommitResultsDrafts();
        resultsView.WagerReverted += count => RevertResultsDraft(count + 20);
        resultsView.BankrollDraftChanged += text => StageResultsDraft(ResultsViewModel.BankrollKey, text);
        resultsView.BankrollCommitted += CommitResultsDrafts;
        resultsView.BankrollReverted += () => RevertResultsDraft(ResultsViewModel.BankrollKey);
        resultsView.PaceDraftChanged += text => StageResultsDraft(ResultsViewModel.PaceKey, text);
        resultsView.PaceCommitted += CommitResultsDrafts;
        resultsView.PaceReverted += () => RevertResultsDraft(ResultsViewModel.PaceKey);
        resultsView.HorizonRequested += results.SetHorizon;
        resultsView.UndoRequested += UndoResultsRamp;
        resultsView.PlayerRequested += id => Guard(() => evaluation = SwitchResultsPlayer(id));
        results.Changed += RefreshResults;
        resultsTyping.Tick += (_, _) => ApplyResultsDrafts(finished: false);
    }

    void SetResultsVisible(bool visible)
    {
        GameSetupHost.IsVisible = false;
        ResultsHost.IsVisible = visible;
        HighlightDestination();
        RefreshResults();
    }

    void HighlightDestination()
    {
        bool visible = ResultsHost.IsVisible;
        ShowResults.Classes.Set("primary", visible);
        ShowGameSetup.Classes.Set("primary", GameSetupHost.IsVisible);
    }

    // Results owns its applied analysis inputs. They do not come from setup controls.
    ResultsSample? resultsRun;
    AnalysisInputs? resultsInputs;
    CancellationTokenSource? resultsPending;
    readonly Stack<BetRamp> resultsHistory = new();
    // Bets and their undo history for the open result's other players.
    readonly Dictionary<Guid, (BetRamp Ramp, BetRamp[] History)> resultsBets = [];
    int resultsRequest;
    bool resultsCalculating;

    bool CanEditResults => resultsCanEdit && resultsRun != null && resultsInputs != null &&
        results.Display?.Price.RunId == resultsRun.Header.RunId;
    bool CanUndoResults => CanEditResults && results.Display?.RampIssue == null && resultsHistory.Count > 0;

    void RefreshResults()
    {
        if (!ResultsHost.IsVisible) return;
        resultsView.Update(results.Display, results.Status, results.Ready, CanUndoResults,
            resultsHistory.Count == 0, CanEditResults, ResultsEditorText,
            key => results.GetError(key is >= -20 and <= 20 ? key + 20 : key), results.LatestError, resultsBefore);
    }

    string? ResultsEditorText(int key)
    {
        var draft = results.GetDraft(key is >= -20 and <= 20 ? key + 20 : key);
        if (draft != null || resultsInputs == null || !CanEditResults) return draft;
        return key switch
        {
            ResultsViewModel.BankrollKey => resultsInputs.Bankroll.ToString(CultureInfo.CurrentCulture),
            ResultsViewModel.PaceKey => resultsInputs.HandsPerHour.ToString(CultureInfo.CurrentCulture),
            >= -20 and <= 20 => resultsInputs.Ramp.X[key + 20].ToString(CultureInfo.CurrentCulture),
            _ => null
        };
    }

    void StageResultsDraft(int key, string text)
    {
        if (!ResultsHost.IsVisible || !CanEditResults) return;
        if (key < 41 && results.Display?.RampIssue != null) return;
        if (resultsEdit?.Key != key) resultsEdit = (key, resultsInputs!, ResultsShowing(resultsInputs!), false);
        CancelResults();
        results.StageDraft(key, text);
        resultsTyping.Stop();
        resultsTyping.Start();
    }

    void CommitResultsDrafts() => ApplyResultsDrafts(finished: true);

    /// <summary>Uses every valid entry. An invalid one is only reported once it is finished, and never holds up the others.</summary>
    void ApplyResultsDrafts(bool finished)
    {
        resultsTyping.Stop();
        if (CanEditResults && results.PendingKeys is { Count: > 0 } pending && resultsInputs != null)
        {
            bool changed = false;
            var showing = ResultsShowing(resultsInputs);
            foreach (int key in pending)
            {
                try
                {
                    var next = WithResultsDraft(resultsInputs, key, results.GetDraft(key)!);
                    changed |= UseResultsInputs(next);
                    results.ClearDraft(key);
                }
                catch (FormatException ex) when (finished)
                {
                    // Drop anything a pause took from this entry, so the figures match the last finished one.
                    if (resultsEdit is { } edit && edit.Key == key) UseResultsInputs(edit.Before);
                    results.Reject(key, ex.Message);
                }
                catch (FormatException) { }
            }
            if (changed)
            {
                resultsBefore = resultsEdit is { } edited ? edited.Shown : showing;
                results.PassError();
            }
            evaluation = EvaluateResults();
        }
        if (finished) resultsEdit = null;
    }

    /// <summary>The display, if it already reflects these inputs. A slow earlier edit must not count toward a later one.</summary>
    ResultsDisplay? ResultsShowing(AnalysisInputs inputs) => results.Display is { } display && display.Inputs is { } used &&
        used.SameWagers(inputs) && used.Bankroll == inputs.Bankroll && used.HandsPerHour == inputs.HandsPerHour ? display : null;

    void CancelResults()
    {
        resultsPending?.Cancel();
        resultsRequest++;
        resultsCalculating = resultsView.Calculating = false;
    }

    /// <summary>Applies inputs, keeping one undo step for the whole visit to a field.</summary>
    bool UseResultsInputs(AnalysisInputs next)
    {
        var current = resultsInputs!;
        bool ramp = !next.Ramp.X.SequenceEqual(current.Ramp.X);
        bool changed = ramp || next.Bankroll != current.Bankroll || next.HandsPerHour != current.HandsPerHour;
        if (ramp)
        {
            if (resultsEdit is not { } edit) resultsHistory.Push(current.Ramp);
            else
            {
                bool differs = !next.Ramp.X.SequenceEqual(edit.Before.Ramp.X);
                if (differs && !edit.Recorded) resultsHistory.Push(edit.Before.Ramp);
                else if (!differs && edit.Recorded) resultsHistory.Pop();
                resultsEdit = edit with { Recorded = differs };
            }
        }
        resultsInputs = next;
        return changed;
    }

    AnalysisInputs WithResultsDraft(AnalysisInputs inputs, int key, string draft)
    {
        if (key == ResultsViewModel.BankrollKey) return inputs with { Bankroll = ResultsNumber(draft, "bankroll", 1_000_000_000) };
        if (key == ResultsViewModel.PaceKey) return inputs with { HandsPerHour = ResultsNumber(draft, "hands per hour", 10_000) };
        var limits = resultsRun!.BetLimits;
        var label = $"{(inputs.Ramp.Signal == CountKey.Running ? "running" : "true")} count {key - 20:+0;−0;0}";
        if (!decimal.TryParse(draft.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var wager) ||
            wager <= 0 || decimal.Round(wager, 2) != wager)
            throw new FormatException($"Enter a bet above $0, in whole cents, for {label}.");
        if (wager > 1_000_000) throw new FormatException($"Enter a bet of $1,000,000 or less for {label}.");
        if (limits.TableMinimum is decimal min && wager < min)
            throw new FormatException($"The bet at {label} is below the ${min:#,0.##} table minimum.");
        if (limits.TableMaximum is decimal max && wager > max)
            throw new FormatException($"The bet at {label} is above the ${max:#,0.##} table maximum.");
        var wagers = inputs.Ramp.X.ToArray();
        wagers[key] = wager;
        return inputs with { Ramp = inputs.Ramp with { X = wagers } };
    }

    static double ResultsNumber(string draft, string label, double most)
    {
        if (!double.TryParse(draft, out var number) || !double.IsFinite(number) || number <= 0)
            throw new FormatException($"Enter a number above 0 for {label}.");
        if (number > most) throw new FormatException($"Enter {most:N0} or less for {label}.");
        return number;
    }

    void RevertResultsDraft(int key)
    {
        if (resultsEdit is { } edit && edit.Key == key)
        {
            UseResultsInputs(edit.Before);
            resultsBefore = null;
        }
        else if (results.GetDraft(key) == null) return;
        resultsTyping.Stop();
        resultsEdit = null;
        results.ClearDraft(key);
        RefreshResults();
        evaluation = EvaluateResults();
    }

    void UndoResultsRamp()
    {
        if (!CanUndoResults || resultsInputs == null) return;
        ForgetResultsEdit();
        results.ClearDrafts();
        resultsBefore = ResultsShowing(resultsInputs);
        resultsInputs = resultsInputs with { Ramp = resultsHistory.Pop() };
        evaluation = EvaluateResults();
    }

    void ForgetResultsEdit()
    {
        resultsTyping.Stop();
        resultsEdit = null;
        resultsBefore = null;
    }

    async Task DimSlowResults(int request)
    {
        await Task.Delay(250);
        if (request == resultsRequest && resultsCalculating) resultsView.Calculating = true;
    }

    async Task EvaluateResults()
    {
        if (resultsRun == null || resultsInputs == null) return;
        resultsPending?.Cancel();
        resultsPending?.Dispose();
        var cts = resultsPending = new();
        var request = ++resultsRequest;
        resultsCalculating = true;
        _ = DimSlowResults(request);
        try
        {
            await results.EvaluateAsync(resultsRun, resultsInputs, [], new bool[41], cts.Token,
                verify ? replyGate : null);
            if (request == resultsRequest)
            {
                resultsCanEdit = true;
                Notice.Text = "";
            }
            RefreshResults();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested || request != resultsRequest) { }
        catch (Exception ex)
        {
            if (request == resultsRequest) { results.Invalidate(ex.Message); RefreshResults(); }
        }
        finally
        {
            if (request == resultsRequest) resultsCalculating = resultsView.Calculating = false;
        }
    }

    async Task SelectResultsRun(Guid id, int? configuredPlayer = null, TableBetLimits? setupLimits = null,
        ImmutableList<string>? setupNames = null)
    {
        var request = ++selection;
        CancelResults();
        resultsCanEdit = false;
        ForgetResultsEdit();
        results.Invalidate("Opening result…");
        resultsView.StartOver();
        var catalog = (await repo.FindAsync(new RunQuery(RunId: id))).FirstOrDefault()
            ?? throw new KeyNotFoundException("That saved result couldn't be found.");
        if (request != selection) return;
        // Showing a different player than the one asked for would be worse than an error.
        var player = catalog.Summary.Run.Players
            .FirstOrDefault(entry => configuredPlayer == null || entry.Coverage.Player == configuredPlayer)
            ?? throw new InvalidOperationException("No results were recorded for that player.");
        var run = catalog.Summary.Run;
        var sample = await LoadResultsSample(id, player.PlayerId);
        if (request != selection) return;
        var limits = setupLimits ?? setup.ResultBetLimits(id);
        resultsRun = new(run, sample, limits, setup.ResultPlayerNames(id) ?? setupNames);
        resultsInputs = new(player.PlayerId, SetupRun.DefaultResultsRamp(run, player.PlayerId, limits), 100, 10000, 100, 2000, .05);
        resultsHistory.Clear();
        resultsBets.Clear();
        results.ClearDrafts();
        resultsCanEdit = false;
        await EvaluateResults();
    }

    /// <summary>Shows another player of the open result. Bankroll and pace carry over. Each player keeps their own bets.</summary>
    async Task SwitchResultsPlayer(Guid playerId)
    {
        if (resultsRun is not { } run || resultsInputs is not { } current || playerId == current.PlayerId && results.Ready) return;
        var request = ++selection;
        CancelResults();
        ForgetResultsEdit();
        results.ClearDrafts();
        if (playerId == current.PlayerId) { await EvaluateResults(); return; }
        resultsCanEdit = false;
        results.Invalidate("Opening player…");
        Pricing.CompactSample sample;
        try { sample = await LoadResultsSample(run.Header.RunId, playerId); }
        catch when (request != selection) { return; }
        catch
        {
            await EvaluateResults();
            throw;
        }
        if (request != selection) return;
        resultsBets[current.PlayerId] = (current.Ramp, resultsHistory.Reverse().ToArray());
        var (ramp, history) = resultsBets.TryGetValue(playerId, out var bets) ? bets :
            (SetupRun.DefaultResultsRamp(run.Header, playerId, run.BetLimits), []);
        resultsRun = new(run.Header, sample, run.BetLimits, run.PlayerNames);
        resultsInputs = current with { PlayerId = playerId, Ramp = ramp };
        resultsHistory.Clear();
        foreach (var earlier in history) resultsHistory.Push(earlier);
        await EvaluateResults();
    }

    // Reads the whole result once. Wager changes then use its totals and never touch the file.
    async Task<Pricing.CompactSample> LoadResultsSample(Guid id, Guid playerId)
    {
        archiveReads++;
        try { return await Pricing.CompactSample.LoadAsync(repo, id, playerId); }
        catch (ArchiveReadLimitException error)
        {
            throw new InvalidOperationException(
                "This result is too large to open. Record fewer optional results or simulate fewer rounds.", error);
        }
        catch (InvalidDataException error)
        {
            throw new InvalidOperationException("The file for this saved result is missing or damaged.", error);
        }
    }
}

