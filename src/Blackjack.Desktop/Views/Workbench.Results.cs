using System.Globalization;
using Avalonia.Controls;
using Blackjack.Application;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    readonly ResultsViewModel results = new();
    readonly ResultsView resultsView = new();
    bool resultsCanEdit;
    int archiveReads;
    const int simulationSubmissions = 0;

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

    bool CanEditResults => resultsCanEdit && resultsRun != null && resultsInputs != null &&
        results.Display?.Price.RunId == resultsRun.Header.RunId;
    bool CanUndoResults => CanEditResults && results.Ready && results.Display?.RampIssue == null && resultsHistory.Count > 0;

    void RefreshResults()
    {
        if (!ResultsHost.IsVisible) return;
        resultsView.Update(results.Display, results.Status, results.Ready, CanUndoResults,
            resultsHistory.Count == 0, CanEditResults, ResultsEditorText);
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
        resultsPending?.Cancel();
        results.StageDraft(key, text);
    }

    void CommitResultsDrafts()
    {
        if (!CanEditResults || !results.HasDrafts || resultsInputs == null || resultsRun == null) return;
        try
        {
            var ramp = resultsInputs.Ramp;
            var limits = resultsRun.BetLimits;
            var wagers = ramp.X.ToArray();
            for (int i = 0; i < wagers.Length; i++)
            {
                if (results.GetDraft(i) is not string draft) continue;
                if (!decimal.TryParse(draft, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var wager) ||
                    wager <= 0 || decimal.Round(wager, 2) != wager)
                    throw new FormatException($"Enter a bet above $0, in whole cents, for {(ramp.Signal == CountKey.Running ? "running" : "true")} count {i - 20:+0;-0;0}.");
                if (limits.TableMinimum is decimal min && wager < min)
                    throw new FormatException($"The table minimum is ${min:#,0.##}.");
                if (limits.TableMaximum is decimal max && wager > max)
                    throw new FormatException($"The table maximum is ${max:#,0.##}.");
                wagers[i] = wager;
            }
            double bankroll = ResultsNumber(ResultsViewModel.BankrollKey, resultsInputs.Bankroll, "bankroll");
            double pace = ResultsNumber(ResultsViewModel.PaceKey, resultsInputs.HandsPerHour, "hands per hour");
            if (!wagers.SequenceEqual(ramp.X)) resultsHistory.Push(resultsInputs.Snapshot().Ramp);
            resultsInputs = resultsInputs with { Ramp = ramp with { X = wagers }, Bankroll = bankroll, HandsPerHour = pace };
            results.ClearDrafts();
            evaluation = EvaluateResults();
        }
        catch (FormatException ex) { results.Invalidate(ex.Message); }
    }

    double ResultsNumber(int key, double current, string label)
    {
        if (results.GetDraft(key) is not string draft) return current;
        if (!double.TryParse(draft, out var number) || !double.IsFinite(number) || number <= 0)
            throw new FormatException($"Enter a number above 0 for {label}.");
        return number;
    }

    void RevertResultsDraft(int key)
    {
        if (results.GetDraft(key) == null) return;
        results.ClearDraft(key);
        if (!results.HasDrafts) evaluation = EvaluateResults();
        else RefreshResults();
    }

    void UndoResultsRamp()
    {
        if (CanUndoResults && resultsHistory.TryPop(out var ramp) && resultsInputs != null)
        {
            resultsInputs = resultsInputs with { Ramp = ramp };
            evaluation = EvaluateResults();
        }
    }

    async Task EvaluateResults()
    {
        if (resultsRun == null || resultsInputs == null) return;
        resultsPending?.Cancel();
        resultsPending?.Dispose();
        var cts = resultsPending = new();
        var request = ++resultsRequest;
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
    }

    async Task SelectResultsRun(Guid id, int? configuredPlayer = null, TableBetLimits? setupLimits = null)
    {
        var request = ++selection;
        resultsPending?.Cancel();
        resultsCanEdit = false;
        results.Invalidate("Opening result…");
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
        resultsRun = new(run, sample, limits);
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
        resultsPending?.Cancel();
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
        resultsRun = new(run.Header, sample, run.BetLimits);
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

