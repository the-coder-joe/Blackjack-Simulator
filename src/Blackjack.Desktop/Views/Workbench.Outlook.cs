using System.Globalization;
using Avalonia.Controls;
using Blackjack.Application;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    readonly OutlookViewModel outlook = new();
    readonly OutlookView outlookView = new();
    bool outlookCanEdit;
    int materializedArchiveReads;
    const int simulationSubmissions = 0;

    void SetupOutlook()
    {
        OutlookHost.Content = outlookView;
        ShowOutlook.Classes.Set("primary", true);
        ShowOutlook.Click += (_, _) => Guard(async () => { if (await LeaveEditor()) SetOutlookVisible(true); });
        ShowGameSetup.Click += (_, _) =>
        {
            SetOutlookVisible(false);
            GameSetupHost.IsVisible = true;
            HighlightDestination();
        };
        outlookView.GameSetupRequested += () => ShowGameSetup.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        outlookView.OpenResultRequested += () => OpenResult.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        OpenResult.Click += (_, _) => Guard(async () => { if (await LeaveEditor()) await OpenOutlookResult(); });
        outlookView.WagerDraftChanged += (count, text) => StageOutlookDraft(count + 20, text);
        outlookView.WagerCommitted += _ => CommitOutlookDrafts();
        outlookView.WagerReverted += count => RevertOutlookDraft(count + 20);
        outlookView.BankrollDraftChanged += text => StageOutlookDraft(OutlookViewModel.BankrollKey, text);
        outlookView.BankrollCommitted += CommitOutlookDrafts;
        outlookView.BankrollReverted += () => RevertOutlookDraft(OutlookViewModel.BankrollKey);
        outlookView.PaceDraftChanged += text => StageOutlookDraft(OutlookViewModel.PaceKey, text);
        outlookView.PaceCommitted += CommitOutlookDrafts;
        outlookView.PaceReverted += () => RevertOutlookDraft(OutlookViewModel.PaceKey);
        outlookView.HorizonRequested += outlook.SetHorizon;
        outlookView.UndoRequested += UndoOutlookRamp;
        outlook.Changed += RefreshOutlook;
    }

    void SetOutlookVisible(bool visible)
    {
        GameSetupHost.IsVisible = false;
        OutlookHost.IsVisible = visible;
        HighlightDestination();
        RefreshOutlook();
    }

    void HighlightDestination()
    {
        bool visible = OutlookHost.IsVisible;
        ShowOutlook.Classes.Set("primary", visible);
        ShowGameSetup.Classes.Set("primary", GameSetupHost.IsVisible);
    }

    // Outlook owns its applied analysis inputs. They do not come from setup controls.
    SavedRun? outlookRun;
    AnalysisInputs? outlookInputs;
    CancellationTokenSource? outlookPending;
    readonly Stack<BetRamp> outlookHistory = new();
    int outlookRequest;

    bool CanEditOutlook => outlookCanEdit && outlookRun != null && outlookInputs != null &&
        outlook.Display?.Price.RunId == outlookRun.Summary.Run.RunId;
    bool CanUndoOutlook => CanEditOutlook && outlook.Ready && outlook.Display?.RampIssue == null && outlookHistory.Count > 0;

    void RefreshOutlook()
    {
        if (!OutlookHost.IsVisible) return;
        outlookView.Update(outlook.Display, outlook.Status, outlook.Ready, CanUndoOutlook,
            "", CanEditOutlook, OutlookEditorText);
    }

    string? OutlookEditorText(int key)
    {
        var draft = outlook.GetDraft(key is >= -20 and <= 20 ? key + 20 : key);
        if (draft != null || outlookInputs == null || !CanEditOutlook) return draft;
        return key switch
        {
            OutlookViewModel.BankrollKey => outlookInputs.Bankroll.ToString(CultureInfo.CurrentCulture),
            OutlookViewModel.PaceKey => outlookInputs.HandsPerHour.ToString(CultureInfo.CurrentCulture),
            >= -20 and <= 20 => outlookInputs.Ramp.X[key + 20].ToString(CultureInfo.CurrentCulture),
            _ => null
        };
    }

    void StageOutlookDraft(int key, string text)
    {
        if (!OutlookHost.IsVisible || !CanEditOutlook) return;
        if (key < 41 && outlook.Display?.RampIssue != null) return;
        outlookPending?.Cancel();
        outlook.StageDraft(key, text);
    }

    void CommitOutlookDrafts()
    {
        if (!CanEditOutlook || !outlook.HasDrafts || outlookInputs == null) return;
        try
        {
            var ramp = outlookInputs.Ramp;
            var wagers = ramp.X.ToArray();
            for (int i = 0; i < wagers.Length; i++)
            {
                if (outlook.GetDraft(i) is not string draft) continue;
                if (!decimal.TryParse(draft, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var wager) ||
                    wager <= 0 || decimal.Round(wager, 2) != wager)
                    throw new FormatException($"Enter a positive wager in whole cents for {(ramp.Signal == CountKey.Running ? "running" : "true")} count {i - 20:+0;-0;0}.");
                wagers[i] = wager;
            }
            double bankroll = OutlookNumber(OutlookViewModel.BankrollKey, outlookInputs.Bankroll, "bankroll");
            double pace = OutlookNumber(OutlookViewModel.PaceKey, outlookInputs.HandsPerHour, "hands per hour");
            if (!wagers.SequenceEqual(ramp.X)) outlookHistory.Push(outlookInputs.Snapshot().Ramp);
            outlookInputs = outlookInputs with { Ramp = ramp with { X = wagers }, Bankroll = bankroll, HandsPerHour = pace };
            outlook.ClearDrafts();
            evaluation = EvaluateOutlook();
        }
        catch (FormatException ex) { outlook.Invalidate(ex.Message); }
    }

    double OutlookNumber(int key, double current, string label)
    {
        if (outlook.GetDraft(key) is not string draft) return current;
        if (!double.TryParse(draft, out var number) || !double.IsFinite(number) || number <= 0)
            throw new FormatException($"Enter a positive value for {label}.");
        return number;
    }

    void RevertOutlookDraft(int key)
    {
        if (outlook.GetDraft(key) == null) return;
        outlook.ClearDraft(key);
        if (!outlook.HasDrafts) evaluation = EvaluateOutlook();
        else RefreshOutlook();
    }

    void UndoOutlookRamp()
    {
        if (CanUndoOutlook && outlookHistory.TryPop(out var ramp) && outlookInputs != null)
        {
            outlookInputs = outlookInputs with { Ramp = ramp };
            evaluation = EvaluateOutlook();
        }
    }

    async Task EvaluateOutlook()
    {
        if (outlookRun == null || outlookInputs == null) return;
        outlookPending?.Cancel();
        outlookPending?.Dispose();
        var cts = outlookPending = new();
        var request = ++outlookRequest;
        try
        {
            await outlook.EvaluateAsync(outlookRun, outlookInputs, [], new bool[41], cts.Token,
                verify ? replyGate : null);
            if (request == outlookRequest) outlookCanEdit = true;
            RefreshOutlook();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested || request != outlookRequest) { }
        catch (Exception ex)
        {
            if (request == outlookRequest) { outlook.Invalidate(ex.Message); RefreshOutlook(); }
        }
    }

    async Task SelectOutlookRun(Guid id, int? configuredPlayer = null)
    {
        var request = ++selection;
        outlookPending?.Cancel();
        outlookCanEdit = false;
        outlook.Invalidate("Opening result…");
        var catalog = (await repo.FindAsync(new RunQuery(RunId: id))).FirstOrDefault()
            ?? throw new KeyNotFoundException($"No saved run matches {id:D} and the requested coverage.");
        if (request != selection) return;
        // Showing a different player than the one asked for would be worse than an error.
        var player = catalog.Summary.Run.Players
            .FirstOrDefault(entry => configuredPlayer == null || entry.Coverage.Player == configuredPlayer)
            ?? throw new InvalidOperationException("This result has no recorded results for that player.");
        var saved = await OpenMaterializedResult(id, [], player.PlayerId);
        if (request != selection) return;
        outlookRun = saved;
        outlookInputs = new(player.PlayerId, SetupRun.DefaultOutlookRamp(saved.Summary.Run, player.PlayerId), 100, 10000, 100, 2000, .05);
        outlookHistory.Clear();
        outlook.ClearDrafts();
        outlookCanEdit = false;
        await EvaluateOutlook();
    }

    async Task<SavedRun> OpenMaterializedResult(Guid id, IReadOnlyList<Guid> members, Guid playerId)
    {
        materializedArchiveReads += 1 + members.Count;
        try
        {
            return members.Count == 0
                ? await repo.OpenAsync(id, playerId)
                : await CombinedSample.OpenAsync(repo, id, members);
        }
        catch (ArchiveReadLimitException error)
        {
            throw new InvalidOperationException(
                "This result is too large to open. Record fewer optional results or simulate fewer rounds.", error);
        }
    }
}

