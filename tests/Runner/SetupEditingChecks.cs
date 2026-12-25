using System.Collections.Immutable;
using Blackjack.Application;

internal static class SetupEditingChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Reject(Action action) { try { action(); } catch (ArgumentException) { return; } throw new InvalidOperationException("Expected rejection"); }
    public static void Run()
    {
        var square = new StrategySquare(HandKind.Hard, 16, 10);
        var strategy = new BasicStrategy(Guid.NewGuid(), "Shared");
        var saved = new SavedPlayer(Guid.NewGuid(), "Sam", new(strategy.Id, SetupLibrary.HiLoId));
        var library = new SetupLibrary().Save(strategy).Save(saved);
        var setup = new GameSetup();
        setup = SetupEditing.AddPlayer(setup, library, 1, saved.Id);
        setup = SetupEditing.AddPlayer(setup, library, 4, saved.Id);
        var a = setup.Players[0]; var b = setup.Players[1];
        Check(a.Name != b.Name && SetupEditing.Reach(setup, library, strategy.Id) == 2, "unique names and reach");
        strategy = SetupEditing.SetActions(strategy, [square], [PlayAction.Stand]);
        library = library.Save(strategy);
        Check(library.Settings(a)!.StrategyId == strategy.Id && library.Settings(b)!.StrategyId == strategy.Id &&
            StrategyChart.BuiltIn(6, false, true).With(library.Strategy(strategy.Id)!, false)[square].SequenceEqual([PlayAction.Stand]), "shared strategy");
        var fork = strategy with { Id = Guid.NewGuid(), Name = "Fork" };
        (setup, library) = SetupEditing.SaveStrategyAsNew(setup, library, a.Id, fork);
        fork = SetupEditing.SetActions(fork, [square], [PlayAction.Hit]); library = library.Save(fork);
        Check(library.Settings(setup.Players[0])!.StrategyId == fork.Id && library.Settings(setup.Players[1])!.StrategyId == strategy.Id, "strategy fork");
        Check(SetupEditing.IsModified(setup.Players[0]), "modified");
        setup = SetupEditing.Reset(setup, library, a.Id);
        Check(!SetupEditing.IsModified(setup.Players[0]), "reset");
        setup = SetupEditing.SetSettings(setup, library, a.Id, saved.Settings with { EnterAt = 2 });
        setup = SetupEditing.SetSettings(setup, library, b.Id, saved.Settings with { EnterAt = 3 });
        (setup, library) = SetupEditing.UpdateSavedPlayer(setup, library, a.Id);
        Check(library.Player(saved.Id)!.Settings.EnterAt == 2 && !SetupEditing.IsModified(setup.Players[0]) && library.Settings(setup.Players[1])!.EnterAt == 3, "save player preserves overrides");
        (setup, library) = SetupEditing.SaveAsNewPlayer(setup, library, b.Id, "Other", Guid.NewGuid());
        Check(setup.Players[1].SavedPlayerId != saved.Id && !SetupEditing.IsModified(setup.Players[1]), "save new player");
        setup = SetupEditing.SetSettings(setup, library, a.Id, library.Settings(setup.Players[0])! with { CountId = null, StartsPlaying = false, LeaveAt = 1, SecondSpotAt = 4 });
        var cleared = library.Settings(setup.Players[0])!;
        Check(cleared is { CountId: null, EnterAt: null, LeaveAt: null, SecondSpotAt: null, StartsPlaying: true }, "clear count settings");
        setup = SetupEditing.AddSecondSpot(setup, a.Id, 7);
        setup = SetupEditing.MoveSeat(setup, 1, 4);
        Check(setup.Seats.Any(s => s.PlayerId == a.Id && s.Position == 4) && setup.Seats.Any(s => s.PlayerId == b.Id && s.Position == 1), "swap seats");
        setup = SetupEditing.RemoveSecondSpot(setup, a.Id);
        setup = SetupEditing.Analyze(setup, a.Id);
        setup = SetupEditing.DuplicatePlayer(setup, a.Id, 2);
        Check(setup.Players.Last().Record == null && setup.FocalPlayerId == a.Id, "duplicate coverage");
        setup = SetupEditing.Analyze(setup, b.Id);
        setup = SetupEditing.SetRecording(setup, b.Id, null);
        Check(setup.FocalPlayerId == a.Id, "recording reassignment");
        setup = SetupEditing.RemovePlayer(setup, a.Id);
        Check(setup.FocalPlayerId == Guid.Empty && setup.Seats.All(s => s.PlayerId != a.Id), "remove focal");
        var blocked = SetupEditing.DeleteStrategy(setup, library, strategy.Id);
        Check(!blocked.Deleted && blocked.Users.Count > 0, "delete blocked");
        var deleted = SetupEditing.DeleteStrategy(setup, library, strategy.Id, SetupLibrary.BasicId);
        Check(deleted.Deleted && deleted.Library.Player(saved.Id)!.Settings.StrategyId == SetupLibrary.BasicId, "replace strategy");
        var seated = SetupEditing.AddPlayer(new(), library, 1, saved.Id);
        var spare = new BasicStrategy(Guid.NewGuid(), "Spare");
        var swapped = SetupEditing.SaveStrategyAsNew(seated, library, seated.Players[0].Id, spare);
        Check(SetupEditing.IsModified(swapped.Setup.Players[0]) && !SetupEditing.IsModified(SetupEditing.DeleteStrategy(
            swapped.Setup, swapped.Library, spare.Id, library.Player(saved.Id)!.Settings.StrategyId).Setup.Players[0]), "replacement matching saved player");
        var twins = SetupEditing.AddPlayer(seated, library, 2, saved.Id);
        var changed = library.Settings(twins.Players[0])! with { EnterAt = 7 };
        foreach (var twin in twins.Players) twins = SetupEditing.SetSettings(twins, library, twin.Id, changed);
        var updated = SetupEditing.UpdateSavedPlayer(twins, library.Save(spare), twins.Players[0].Id);
        Check(SetupEditing.IsModified(SetupEditing.DeleteStrategy(updated.Setup, updated.Library, spare.Id).Setup.Players[1]),
            "deleting an unrelated item keeps overrides");
        Reject(() => SetupEditing.DeleteStrategy(setup, library, SetupLibrary.BasicId));
        var count = SetupLibrary.HiLo with { Id = Guid.NewGuid(), Name = "Count" };
        (setup, library) = SetupEditing.SaveCountAsNew(setup, library, b.Id, count);
        Check(library.Settings(setup.Players.First(p => p.Id == b.Id))!.CountId == count.Id, "count fork");
        Check(SetupEditing.DeleteCount(setup, library, count.Id, SetupLibrary.KnockOutId).Deleted, "replace count");
        var savedId = setup.Players.First(p => p.Id == b.Id).SavedPlayerId!.Value;
        Check(!SetupEditing.DeleteSavedPlayer(setup, library, savedId).Deleted && SetupEditing.DeleteSavedPlayer(setup, library, savedId, saved.Id).Deleted, "replace saved player");
        var chart = SetupEditing.SetActions(new BasicStrategy(Guid.NewGuid(), "Chart"), [square], [PlayAction.Stand]);
        chart = SetupEditing.SetActions(chart, [square], [PlayAction.Hit], Soft17.DealerHits);
        Check(StrategyChart.BuiltIn(6, false, true).With(chart, false)[square].SequenceEqual([PlayAction.Stand]) &&
            StrategyChart.BuiltIn(6, true, true).With(chart, true)[square].SequenceEqual([PlayAction.Hit]), "rule-specific edit");
        chart = SetupEditing.SetActions(chart, [square], [PlayAction.Stand]);
        Check(chart.Edits.Count == 1 && SetupEditing.ResetSquares(chart, [square]).Edits.IsEmpty && SetupEditing.ResetAll(chart).Edits.IsEmpty, "chart reset");
        var deviation = new Deviation(square, PlayAction.Stand, 4);
        count = SetupEditing.AddDeviation(count, deviation);
        Reject(() => SetupEditing.AddDeviation(count, deviation));
        count = SetupEditing.ReplaceDeviation(count, deviation, deviation with { Threshold = 5 });
        Check(SetupEditing.RemoveDeviation(count, count.Deviations[0]).Deviations.IsEmpty && SetupEditing.TagsBalanced(SetupLibrary.HiLo) && !SetupEditing.TagsBalanced(SetupLibrary.KnockOut), "deviations and tags");
        var two = saved with { Id = Guid.NewGuid(), Settings = saved.Settings with { SecondSpotAt = 2 } };
        var ordered = library.Save(two);
        var moved = SetupEditing.MoveSavedPlayer(ordered, two.Id, 0);
        Check(moved.Players[0] == ordered.Player(two.Id) && moved.Player(two.Id)!.Revision == ordered.Player(two.Id)!.Revision,
            "reorder preserves saved player identity and revision");
        var wrap = SetupEditing.AddPlayer(new(), ordered, 7, two.Id, out var unavailable);
        Check(!unavailable && wrap.Seats.Any(seat => seat.Position == 1 && seat.Slot == 2), "second spot wraps");
        wrap = SetupEditing.DuplicatePlayer(wrap, wrap.Players[0].Id, 6, out unavailable);
        Check(!unavailable && wrap.Seats.Any(seat => seat.Position == 2 && seat.PlayerId == wrap.Players[^1].Id && seat.Slot == 2),
            "duplicated second spot wraps past occupied seats");
        var full = new GameSetup();
        for (var i = 1; i <= 6; i++) full = SetupEditing.AddPlayer(full, ordered, i);
        full = SetupEditing.AddPlayer(full, ordered, 7, two.Id, out unavailable);
        Check(unavailable && full.Seats.Count == 7 && full.Seats.Count(seat => seat.PlayerId == full.Players[^1].Id) == 1,
            "full table reports unavailable second spot");
        var almostFull = new GameSetup();
        almostFull = SetupEditing.AddPlayer(almostFull, ordered, 1, two.Id);
        for (var i = 3; i <= 6; i++) almostFull = SetupEditing.AddPlayer(almostFull, ordered, i);
        almostFull = SetupEditing.DuplicatePlayer(almostFull, almostFull.Players[0].Id, 7, out unavailable);
        Check(unavailable && almostFull.Seats.Count == 7, "duplicate reports unavailable second spot");
        var named = SetupEditing.AddPlayer(GameSetup.Default(), library, 2);
        Check(named.Players[1].Name == "Player 2", "default players are numbered");
        named = SetupEditing.DuplicatePlayer(named, named.Players[0].Id, 3);
        Check(named.Players[2].Name == "Player 3", "a copy takes the next number");
        var renamed = SetupEditing.Rename(named, named.Players[0].Id, " Sam ");
        Check(renamed.Players[0].Name == "Sam" && SetupEditing.Rename(renamed, renamed.Players[0].Id, "  ") == renamed, "rename");
        Check(SetupEditing.NextFreeSeat(named, 7) == 4 && SetupEditing.NextFreeSeat(full, 1) == null, "next free seat");
        var id = named.Players[0].Id;
        var spots = SetupEditing.SetSpots(named, library, id, true, 2);
        Check(spots.Seats.Single(seat => seat.PlayerId == id && seat.Slot == 2).Position == 4 &&
            library.Settings(spots.Players[0])!.SecondSpotAt == 2, "second spot at a count");
        spots = SetupEditing.SetSpots(spots, library, id, true);
        Check(spots.Seats.Count == 4 && library.Settings(spots.Players[0])!.SecondSpotAt == null, "two spots always");
        spots = SetupEditing.SetSpots(SetupEditing.SetSpots(spots, library, id, true, 3), library, id, false);
        Check(spots.Seats.Count == 3 && library.Settings(spots.Players[0])!.SecondSpotAt == null, "one spot");
        Check(SetupEditing.SetSpots(full, ordered, full.Players[0].Id, true) == full, "no free seat for a second spot");
        var entry = SetupEditing.SetSettings(named, library, id, library.Settings(named.Players[0])! with { EnterAt = 3 });
        var before = entry.Players[0].Overrides;
        var uncounted = SetupEditing.SetSettings(entry, library, id, before! with { CountId = null });
        Check(SetupEditing.SetOverrides(uncounted, id, before).Players[0].Overrides == before, "undo restores settings");
        var workspace = new GameSetup(); workspace = SetupEditing.AddPlayer(workspace, library, 6, saved.Id);
        Check(library.Settings(workspace.Players[0]) == library.Player(saved.Id)!.Settings && workspace.Players[0].Record == null && workspace.FocalPlayerId == Guid.Empty && workspace.Seats[0].Position == 6, "saved player travels without seat and coverage");
        ChartPlays();
    }

    // The rules behind the chart editor's buttons, brush, scope and resets.
    private static void ChartPlays()
    {
        var stands = StrategyChart.BuiltIn(6, false, true);
        var hits = StrategyChart.BuiltIn(6, true, true);
        var hard16 = new StrategySquare(HandKind.Hard, 16, 10);
        var pair9 = new StrategySquare(HandKind.Pair, 9, 6);
        const PlayAction H = PlayAction.Hit, S = PlayAction.Stand, D = PlayAction.Double, P = PlayAction.Split,
            R = PlayAction.Surrender;
        static bool Is(IReadOnlyList<PlayAction>? actions, params PlayAction[] expected) =>
            actions != null && actions.SequenceEqual(expected);

        Check(Is(StrategyPlays.Choose(hard16, [R, H], 0, S), S), "stand needs no backup");
        Check(Is(StrategyPlays.Choose(hard16, [S], 0, D), D, S), "a double keeps the old stand");
        Check(Is(StrategyPlays.Choose(hard16, [D, S], 0, R), R, S), "a surrender keeps the old stand");
        Check(Is(StrategyPlays.Choose(hard16, [R, S], 0, R), R, S), "picking the same play keeps its backup");
        Check(Is(StrategyPlays.Choose(hard16, [R, H], 1, D), R, D, H), "backup after a surrender ends in hit or stand");
        Check(Is(StrategyPlays.Choose(hard16, [R, D, H], 2, S), R, D, S), "third choice");
        Check(Is(StrategyPlays.Choose(pair9, [P], 0, null)), "pair as its total");
        Check(Is(StrategyPlays.Choose(pair9, [], 0, P), P) && Is(StrategyPlays.Choose(pair9, [P], 1, D), P, D), "pair plays");
        Check(Is(StrategyPlays.Choose(pair9, [P], 0, R), R, P), "pair surrender falls back to split");
        Check(StrategyPlays.Backups(HandKind.Hard, S).IsEmpty && StrategyPlays.Backups(HandKind.Hard, D).SequenceEqual([H, S]) &&
            StrategyPlays.Backups(HandKind.Pair, P).SequenceEqual([null, H, S, D]) &&
            StrategyPlays.Backups(HandKind.Hard, R).SequenceEqual([H, S, D]) &&
            StrategyPlays.Backups(HandKind.Pair, R, P).SequenceEqual([null, H, S]) &&
            StrategyPlays.Backups(HandKind.Hard, R, S).IsEmpty, "offered backups");
        Check(Is(StrategyPlays.Painted(HandKind.Hard, D, S, H), D, S) && Is(StrategyPlays.Painted(HandKind.Soft, R, D, H), R, D, H) &&
            Is(StrategyPlays.Painted(HandKind.Pair, null, H, H)) && Is(StrategyPlays.Painted(HandKind.Pair, P, null, H), P) &&
            StrategyPlays.Painted(HandKind.Hard, P, null, null) == null && StrategyPlays.Painted(HandKind.Soft, null, H, H) == null &&
            StrategyPlays.Painted(HandKind.Hard, R, P, H) == null, "painted plays and squares that cannot use them");
        foreach (var square in StrategyChart.Squares)
            foreach (var first in StrategyPlays.Choices(square.Hand))
                Check(StrategyPlays.ValidActions(square, StrategyPlays.Choose(square, stands[square], 0, first)), "every button gives a playable square");

        var strategy = new BasicStrategy(Guid.NewGuid(), "Chart");
        BasicStrategy Set(BasicStrategy from, StrategySquare square, Soft17 when, params PlayAction[] actions) =>
            SetupEditing.SetPlays(from, square, [.. actions], when, stands, hits);
        PlayAction First(BasicStrategy from, StrategySquare square, bool h17) =>
            (h17 ? hits : stands).With(from, h17)[square][0];
        Check(ReferenceEquals(Set(strategy, hard16, Soft17.Any, R, H), strategy), "the built-in play stores nothing");
        var both = Set(strategy, hard16, Soft17.Any, S);
        Check(both.Edits.Count == 1 && First(both, hard16, false) == S && First(both, hard16, true) == S &&
            Set(both, hard16, Soft17.Any, R, H).Edits.IsEmpty, "both rules, and back to built-in");
        var one = Set(strategy, hard16, Soft17.DealerHits, S);
        Check(First(one, hard16, false) == R && First(one, hard16, true) == S, "one rule leaves the other");
        var kept = Set(both, hard16, Soft17.DealerHits, H);
        Check(First(kept, hard16, false) == S && First(kept, hard16, true) == H, "splitting a shared edit keeps the other rule");
        var erased = SetupEditing.ResetSquares(both, [hard16], Soft17.DealerHits);
        Check(First(erased, hard16, false) == S && First(erased, hard16, true) == R, "reset one rule keeps the other");
        erased = SetupEditing.ResetSquares(kept, [hard16], Soft17.DealerStands);
        Check(First(erased, hard16, false) == R && First(erased, hard16, true) == H && erased.Edits.Count == 1, "reset the other rule");
        var mixed = both with { Edits = both.Edits.Add(new(hard16, [H], Soft17.DealerHits)) };
        erased = SetupEditing.ResetSquares(mixed, [hard16], Soft17.DealerStands);
        Check(erased.Edits.Count == 1 && First(erased, hard16, true) == H, "reset never doubles a rule");
        var reordered = Set(Set(strategy, pair9, Soft17.Any, S), hard16, Soft17.Any, S);
        Check(SetupEditing.SameStrategy(reordered, Set(both, pair9, Soft17.Any, S)) && !SetupEditing.SameStrategy(both, one) &&
            !SetupEditing.SameStrategy(both, both with { Name = "Other" }), "same strategy ignores edit order");
    }
}
