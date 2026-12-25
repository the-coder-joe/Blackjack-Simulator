using System.Collections.Immutable;

namespace Blackjack.Application;

public sealed record SetupUser(string Name, Guid Id, bool IsSavedPlayer);
public sealed record SetupDeleteResult(GameSetup Setup, SetupLibrary Library, ImmutableList<SetupUser> Users, bool Deleted);

public static class SetupEditing
{
    private static TablePlayer Player(GameSetup setup, Guid id) => setup.Players.First(p => p.Id == id);
    private static GameSetup Put(GameSetup setup, TablePlayer player) => setup with { Players = setup.Players.Replace(Player(setup, player.Id), player) };
    private static string Name(GameSetup setup, string name)
    {
        var names = setup.Players.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(name)) return name;
        // A copy of "Player 1" is "Player 2", not "Player 1 2".
        var space = name.LastIndexOf(' ');
        var stem = space > 0 && int.TryParse(name.AsSpan(space + 1), out _) ? name[..space] : name;
        var n = 2;
        while (names.Contains($"{stem} {n}")) n++;
        return $"{stem} {n}";
    }
    private static string DefaultName(GameSetup setup)
    {
        var n = 1;
        while (setup.Players.Any(p => p.Name.Equals($"Player {n}", StringComparison.OrdinalIgnoreCase))) n++;
        return $"Player {n}";
    }
    private static void Empty(GameSetup setup, int position)
    {
        if (position is < 1 or > 7 || setup.Seats.Any(s => s.Position == position)) throw new ArgumentException("Seat must be empty and between 1 and 7.");
    }
    public static GameSetup AddPlayer(GameSetup setup, SetupLibrary library, int position, Guid? savedPlayerId = null)
    {
        Empty(setup, position);
        var saved = savedPlayerId is Guid id ? library.Player(id) ?? throw new ArgumentException("Saved player not found.") : null;
        var player = new TablePlayer(Guid.NewGuid(), saved == null ? DefaultName(setup) : Name(setup, saved.Name), saved?.Id,
            saved == null ? new(SetupLibrary.BasicId, SetupLibrary.HiLoId) : null);
        return Place(setup, player, position, saved?.Settings.SecondSpotAt != null);
    }
    public static GameSetup AddPlayer(GameSetup setup, SetupLibrary library, int position, Guid? savedPlayerId,
        out bool secondSpotUnavailable)
    {
        var result = AddPlayer(setup, library, position, savedPlayerId);
        secondSpotUnavailable = savedPlayerId is Guid id && library.Player(id)!.Settings.SecondSpotAt != null &&
            !result.Seats.Any(seat => seat.PlayerId == result.Players[^1].Id && seat.Slot == 2);
        return result;
    }
    public static GameSetup DuplicatePlayer(GameSetup setup, Guid id, int position, out bool secondSpotUnavailable)
    {
        var result = DuplicatePlayer(setup, id, position);
        secondSpotUnavailable = setup.Seats.Any(seat => seat.PlayerId == id && seat.Slot == 2) &&
            !result.Seats.Any(seat => seat.PlayerId == result.Players[^1].Id && seat.Slot == 2);
        return result;
    }
    private static GameSetup Place(GameSetup setup, TablePlayer player, int position, bool secondSpot)
    {
        setup = setup with { Players = setup.Players.Add(player), Seats = setup.Seats.Add(new(position, player.Id)) };
        return secondSpot && NextFreeSeat(setup, position) is int next
            ? setup with { Seats = setup.Seats.Add(new(next, player.Id, 2)) } : setup;
    }
    /// <summary>The first empty seat after this one, going round the table. Null when the table is full.</summary>
    public static int? NextFreeSeat(GameSetup setup, int after) => Enumerable.Range(1, 6)
        .Select(offset => (int?)((after - 1 + offset) % 7 + 1))
        .FirstOrDefault(position => !setup.Seats.Any(seat => seat.Position == position));
    public static GameSetup Rename(GameSetup setup, Guid id, string name) => string.IsNullOrWhiteSpace(name)
        ? setup : Put(setup, Player(setup, id) with { Name = name.Trim() });
    /// <summary>
    /// One spot, or two with the second played always or at a count. A new second spot takes the next empty seat;
    /// the setup is returned unchanged when there is none.
    /// </summary>
    public static GameSetup SetSpots(GameSetup setup, SetupLibrary library, Guid id, bool two, int? secondAt = null)
    {
        var player = Player(setup, id);
        if (!two) setup = RemoveSecondSpot(setup, id);
        else if (!setup.Seats.Any(seat => seat.PlayerId == id && seat.Slot == 2))
        {
            if (NextFreeSeat(setup, setup.Seats.First(seat => seat.PlayerId == id).Position) is not int free) return setup;
            setup = AddSecondSpot(setup, id, free);
        }
        return library.Settings(player) is { } settings
            ? SetSettings(setup, library, id, settings with { SecondSpotAt = two ? secondAt : null }) : setup;
    }
    /// <summary>Puts a player's own settings back exactly as they were, for undo.</summary>
    public static GameSetup SetOverrides(GameSetup setup, Guid id, PlayerSettings? overrides) =>
        Put(setup, Player(setup, id) with { Overrides = overrides });
    public static SetupLibrary MoveSavedPlayer(SetupLibrary library, Guid id, int index)
    {
        var player = library.Player(id) ?? throw new ArgumentException("Saved player not found.");
        if (index < 0 || index >= library.Players.Count) throw new ArgumentOutOfRangeException(nameof(index));
        return library with { Players = library.Players.Remove(player).Insert(index, player) };
    }
    public static GameSetup MoveSeat(GameSetup setup, int from, int to)
    {
        if (to is < 1 or > 7) throw new ArgumentOutOfRangeException(nameof(to));
        var source = setup.Seats.First(s => s.Position == from);
        var target = setup.Seats.Find(s => s.Position == to);
        if (from == to) return setup;
        return setup with { Seats = setup.Seats.Select(s => s == source ? s with { Position = to } : s == target ? s with { Position = from } : s).ToImmutableList() };
    }
    public static GameSetup AddSecondSpot(GameSetup setup, Guid id, int position)
    {
        _ = Player(setup, id); Empty(setup, position);
        if (setup.Seats.Any(s => s.PlayerId == id && s.Slot == 2)) throw new ArgumentException("Player already has a second spot.");
        return setup with { Seats = setup.Seats.Add(new(position, id, 2)) };
    }
    public static GameSetup RemoveSecondSpot(GameSetup setup, Guid id) => setup with { Seats = setup.Seats.RemoveAll(s => s.PlayerId == id && s.Slot == 2) };
    public static GameSetup DuplicatePlayer(GameSetup setup, Guid id, int position)
    {
        Empty(setup, position);
        var copy = Player(setup, id) with { Id = Guid.NewGuid(), Name = Name(setup, Player(setup, id).Name), Record = null };
        return Place(setup, copy, position, setup.Seats.Any(s => s.PlayerId == id && s.Slot == 2));
    }
    public static GameSetup RemovePlayer(GameSetup setup, Guid id)
    {
        var players = setup.Players.Remove(Player(setup, id));
        return setup with { Players = players, Seats = setup.Seats.RemoveAll(s => s.PlayerId == id),
            FocalPlayerId = setup.FocalPlayerId == id ? players.FirstOrDefault(p => p.Record != null)?.Id ?? Guid.Empty : setup.FocalPlayerId };
    }
    public static GameSetup Analyze(GameSetup setup, Guid id) => Put(setup, Player(setup, id) with { Record = Player(setup, id).Record ?? CollectionFlags.Standard }) with { FocalPlayerId = id };
    public static GameSetup SetRecording(GameSetup setup, Guid id, CollectionFlags? flags)
    {
        setup = Put(setup, Player(setup, id) with { Record = flags });
        return flags == null && setup.FocalPlayerId == id ? setup with { FocalPlayerId = setup.Players.FirstOrDefault(p => p.Id != id && p.Record != null)?.Id ?? Guid.Empty } : setup;
    }
    private static PlayerSettings Normalize(PlayerSettings settings) => settings.CountId == null ? settings with
        { EnterAt = null, LeaveAt = null, SecondSpotAt = null, StartsPlaying = true } : settings;
    public static GameSetup SetSettings(GameSetup setup, SetupLibrary library, Guid id, PlayerSettings settings)
    {
        var player = Player(setup, id); settings = Normalize(settings);
        var saved = player.SavedPlayerId is Guid savedId ? library.Player(savedId) : null;
        return Put(setup, player with { Overrides = saved != null && saved.Settings == settings ? null : settings });
    }
    public static bool IsModified(TablePlayer player) => player.SavedPlayerId != null && player.Overrides != null;
    public static GameSetup Reset(GameSetup setup, SetupLibrary library, Guid id)
    {
        var player = Player(setup, id);
        if (player.SavedPlayerId is not Guid saved || library.Player(saved) == null) throw new ArgumentException("Saved player not found.");
        return Put(setup, player with { Overrides = null });
    }
    public static (GameSetup Setup, SetupLibrary Library) UpdateSavedPlayer(GameSetup setup, SetupLibrary library, Guid id)
    {
        var player = Player(setup, id);
        var saved = player.SavedPlayerId is Guid savedId ? library.Player(savedId) : null;
        if (saved == null) throw new ArgumentException("Saved player not found.");
        library = library.Save(saved with { Settings = Normalize(library.Settings(player) ?? throw new ArgumentException("Settings missing.")) });
        return (Put(setup, player with { Overrides = null }), library);
    }
    public static (GameSetup Setup, SetupLibrary Library) SaveAsNewPlayer(GameSetup setup, SetupLibrary library, Guid id, string name, Guid newId)
    {
        var player = Player(setup, id);
        if (library.Player(newId) != null) throw new ArgumentException("ID already exists.");
        library = library.Save(new SavedPlayer(newId, name, Normalize(library.Settings(player) ?? throw new ArgumentException("Settings missing."))));
        return (Put(setup, player with { SavedPlayerId = newId, Overrides = null }), library);
    }
    public static ImmutableList<SetupUser> StrategyUsers(GameSetup setup, SetupLibrary library, Guid id) => Users(setup, library, s => s.StrategyId == id);
    public static ImmutableList<SetupUser> CountUsers(GameSetup setup, SetupLibrary library, Guid id) => Users(setup, library, s => s.CountId == id);
    private static ImmutableList<SetupUser> Users(GameSetup setup, SetupLibrary library, Func<PlayerSettings, bool> matches) =>
        library.Players.Where(p => matches(p.Settings)).Select(p => new SetupUser(p.Name, p.Id, true))
            .Concat(setup.Players.Where(p => library.Settings(p) is PlayerSettings s && matches(s)).Select(p => new SetupUser(p.Name, p.Id, false))).ToImmutableList();
    public static ImmutableList<SetupUser> SavedPlayerUsers(GameSetup setup, Guid id) => setup.Players.Where(p => p.SavedPlayerId == id).Select(p => new SetupUser(p.Name, p.Id, false)).ToImmutableList();
    // Counts every player at the table that changes, plus saved players that no unmodified seat already represents.
    public static int Reach(GameSetup setup, SetupLibrary library, Guid id, bool count = false) =>
        (count ? CountUsers(setup, library, id) : StrategyUsers(setup, library, id)).Count(user => !user.IsSavedPlayer ||
            !setup.Players.Any(p => p.SavedPlayerId == user.Id && p.Overrides == null));
    public static (GameSetup Setup, SetupLibrary Library) SaveStrategyAsNew(GameSetup setup, SetupLibrary library, Guid playerId, BasicStrategy item)
    {
        if (library.Strategy(item.Id) != null) throw new ArgumentException("ID already exists.");
        library = library.Save(item); var settings = library.Settings(Player(setup, playerId)) ?? throw new ArgumentException("Settings missing.");
        return (SetSettings(setup, library, playerId, settings with { StrategyId = item.Id }), library);
    }
    public static (GameSetup Setup, SetupLibrary Library) SaveCountAsNew(GameSetup setup, SetupLibrary library, Guid playerId, CountingSystem item)
    {
        if (library.Count(item.Id) != null) throw new ArgumentException("ID already exists.");
        library = library.Save(item); var settings = library.Settings(Player(setup, playerId)) ?? throw new ArgumentException("Settings missing.");
        return (SetSettings(setup, library, playerId, settings with { CountId = item.Id }), library);
    }
    public static SetupDeleteResult DeleteStrategy(GameSetup setup, SetupLibrary library, Guid id, Guid? replacement = null) => DeleteItem(setup, library, id, replacement, false);
    public static SetupDeleteResult DeleteCount(GameSetup setup, SetupLibrary library, Guid id, Guid? replacement = null) => DeleteItem(setup, library, id, replacement, true);
    public static SetupDeleteResult DeleteCountToNone(GameSetup setup, SetupLibrary library, Guid id) => DeleteItem(setup, library, id, null, true, true);
    private static SetupDeleteResult DeleteItem(GameSetup setup, SetupLibrary library, Guid id, Guid? replacement, bool count, bool replaceWithNone = false)
    {
        if (SetupLibrary.IsBuiltIn(id)) throw new ArgumentException("Built-ins cannot be deleted.");
        if ((count ? library.Count(id) == null : library.Strategy(id) == null)) throw new ArgumentException("Item not found.");
        var users = count ? CountUsers(setup, library, id) : StrategyUsers(setup, library, id);
        if (users.Count > 0 && replacement == null && !replaceWithNone) return new(setup, library, users, false);
        if (replacement != null && (replacement == id || (count ? library.Count(replacement.Value) == null : library.Strategy(replacement.Value) == null))) throw new ArgumentException("Replacement not found.");
        PlayerSettings Replace(PlayerSettings s) => Normalize(count ? s.CountId == id ? s with { CountId = replacement } : s : s.StrategyId == id ? s with { StrategyId = replacement!.Value } : s);
        library = library with { Players = library.Players.Select(p => p with { Settings = Replace(p.Settings) }).ToImmutableList(),
            Counts = count ? library.Counts.RemoveAll(c => c.Id == id) : library.Counts,
            Strategies = count ? library.Strategies : library.Strategies.RemoveAll(s => s.Id == id) };
        foreach (var player in setup.Players.Where(p => p.Overrides is { } s && (count ? s.CountId == id : s.StrategyId == id))) setup = SetSettings(setup, library, player.Id, Replace(player.Overrides!));
        return new(setup, library, users, true);
    }
    public static SetupDeleteResult DeleteSavedPlayer(GameSetup setup, SetupLibrary library, Guid id, Guid? replacement = null)
    {
        if (library.Player(id) == null) throw new ArgumentException("Saved player not found.");
        var users = SavedPlayerUsers(setup, id);
        if (users.Count > 0 && replacement == null) return new(setup, library, users, false);
        var target = replacement is Guid rid ? library.Player(rid) : null;
        if (replacement != null && (target == null || replacement == id)) throw new ArgumentException("Replacement not found.");
        setup = setup with { Players = setup.Players.Select(p => p.SavedPlayerId != id ? p : p with
        { SavedPlayerId = replacement, Overrides = p.Overrides == target?.Settings ? null : p.Overrides }).ToImmutableList() };
        return new(setup, library with { Players = library.Players.RemoveAll(p => p.Id == id) }, users, true);
    }
    public static BasicStrategy SetActions(BasicStrategy strategy, IEnumerable<StrategySquare> squares, ImmutableList<PlayAction> actions, Soft17 when = Soft17.Any)
    {
        if (!Enum.IsDefined(when)) throw new ArgumentException("Invalid rule.");
        var edits = strategy.Edits;
        foreach (var square in squares.Distinct())
        {
            if (!StrategyChart.Contains(square)) throw new ArgumentException("Invalid square.");
            if (when == Soft17.Any) edits = edits.RemoveAll(e => e.Square == square).Add(new(square, actions));
            else
            {
                var any = edits.LastOrDefault(e => e.Square == square && e.When == Soft17.Any);
                edits = edits.RemoveAll(e => e.Square == square && (e.When == when || e.When == Soft17.Any));
                if (any != null && !edits.Any(e => e.Square == square && e.When != when))
                    edits = edits.Add(any with { When = when == Soft17.DealerHits ? Soft17.DealerStands : Soft17.DealerHits });
                edits = edits.Add(new(square, actions, when));
            }
        }
        return strategy with { Edits = edits };
    }
    /// <summary>Sets a square's plays for one or both soft 17 rules, keeping only what differs from the built-in charts.
    /// Returns the same strategy when the square already plays that way.</summary>
    public static BasicStrategy SetPlays(BasicStrategy strategy, StrategySquare square, ImmutableList<PlayAction> actions,
        Soft17 when, StrategyChart standsBuiltIn, StrategyChart hitsBuiltIn)
    {
        if (!StrategyPlays.ValidActions(square, actions)) throw new ArgumentException("Invalid plays.");
        bool Plays(StrategyChart builtIn, bool hitSoft17) => !StrategyChart.Applies(when, hitSoft17) ||
            builtIn.With(strategy, hitSoft17)[square].SequenceEqual(actions);
        if (Plays(standsBuiltIn, false) && Plays(hitsBuiltIn, true)) return strategy;
        var result = SetActions(strategy, [square], actions, when);
        return result with { Edits = result.Edits.RemoveAll(e => e.Square == square &&
            (e.When == Soft17.DealerHits || e.Actions.SequenceEqual(standsBuiltIn[square])) &&
            (e.When == Soft17.DealerStands || e.Actions.SequenceEqual(hitsBuiltIn[square]))) };
    }
    /// <summary>Returns squares to the built-in play for one or both soft 17 rules.</summary>
    public static BasicStrategy ResetSquares(BasicStrategy strategy, IEnumerable<StrategySquare> squares, Soft17 when = Soft17.Any)
    {
        var set = squares.ToHashSet();
        if (when == Soft17.Any) return strategy with { Edits = strategy.Edits.RemoveAll(e => set.Contains(e.Square)) };
        var other = when == Soft17.DealerHits ? Soft17.DealerStands : Soft17.DealerHits;
        var edits = strategy.Edits.RemoveAll(e => set.Contains(e.Square) && e.When == when);
        // An edit for both rules stays for the other one, unless that rule already has its own.
        foreach (var edit in edits.Where(e => set.Contains(e.Square) && e.When == Soft17.Any).ToArray())
            edits = edits.Any(e => e.Square == edit.Square && e.When == other)
                ? edits.Remove(edit) : edits.Replace(edit, edit with { When = other });
        return strategy with { Edits = edits };
    }
    /// <summary>Whether two versions of a strategy would save the same thing.</summary>
    public static bool SameStrategy(BasicStrategy a, BasicStrategy b)
    {
        static IEnumerable<string> Keys(BasicStrategy strategy) => strategy.Edits
            .Select(e => $"{e.Square} {e.When} {string.Join(',', e.Actions)}").Order(StringComparer.Ordinal);
        return a.Name == b.Name && Keys(a).SequenceEqual(Keys(b));
    }
    public static BasicStrategy ResetAll(BasicStrategy strategy) => strategy with { Edits = [] };
    public static CountingSystem AddDeviation(CountingSystem count, Deviation deviation) => count.Deviations.Contains(deviation)
        ? throw new ArgumentException("Duplicate deviation.") : count with { Deviations = count.Deviations.Add(deviation) };
    public static CountingSystem RemoveDeviation(CountingSystem count, Deviation deviation) => count with { Deviations = count.Deviations.Remove(deviation) };
    public static CountingSystem ReplaceDeviation(CountingSystem count, Deviation old, Deviation replacement)
    {
        if (!count.Deviations.Contains(old)) throw new ArgumentException("Deviation not found.");
        return AddDeviation(RemoveDeviation(count, old), replacement);
    }
    /// <summary>Adds a deviation, replacing any at the same count and direction on that square for the rules it covers.
    /// Returns the same system when the square already has it.</summary>
    public static CountingSystem PutDeviation(CountingSystem count, Deviation deviation)
    {
        bool Hit(Deviation other) => other.Square == deviation.Square && other.Threshold == deviation.Threshold &&
            other.AtMost == deviation.AtMost;
        if (count.Deviations.Any(other => Hit(other) && other.Action == deviation.Action &&
                (other.When == deviation.When || other.When == Soft17.Any)) &&
            !count.Deviations.Any(other => Hit(other) && other.Action != deviation.Action &&
                (deviation.When == Soft17.Any || other.When == deviation.When))) return count;
        return count with { Deviations = count.Deviations
            .SelectMany(other => Hit(other) ? Outside(other, deviation.When) : [other]).Append(deviation).ToImmutableList() };
    }
    /// <summary>Removes the deviations on these squares for one or both soft 17 rules.</summary>
    public static CountingSystem EraseDeviations(CountingSystem count, IEnumerable<StrategySquare> squares, Soft17 when)
    {
        var set = squares.ToHashSet();
        return count with { Deviations = count.Deviations
            .SelectMany(item => set.Contains(item.Square) ? Outside(item, when) : [item]).ToImmutableList() };
    }
    // What is left of a deviation outside one rule, or outside both.
    private static IEnumerable<Deviation> Outside(Deviation item, Soft17 when) =>
        when == Soft17.Any || item.When == when ? [] : item.When != Soft17.Any ? [item] :
        [item with { When = when == Soft17.DealerHits ? Soft17.DealerStands : Soft17.DealerHits }];
    /// <summary>Whether two versions of a counting system would save the same thing.</summary>
    public static bool SameCount(CountingSystem a, CountingSystem b)
    {
        static IEnumerable<string> Deviations(CountingSystem count) =>
            count.Deviations.Select(item => item.ToString()).Order(StringComparer.Ordinal);
        return a.Name == b.Name && a.Tags.SequenceEqual(b.Tags) && a.Mode == b.Mode && a.Rounding == b.Rounding &&
            a.EstimateCards == b.EstimateCards && a.InsuranceAt == b.InsuranceAt &&
            a.StartingCounts.Keys.Union(b.StartingCounts.Keys)
                .All(decks => a.StartingCounts.GetValueOrDefault(decks) == b.StartingCounts.GetValueOrDefault(decks)) &&
            Deviations(a).SequenceEqual(Deviations(b));
    }
    /// <summary>The card tags or count type differ from those the deviation numbers were accepted under.</summary>
    public static bool NumbersInDoubt(CountingSystem accepted, CountingSystem draft) =>
        !draft.Deviations.IsEmpty && (accepted.Mode != draft.Mode || !accepted.Tags.SequenceEqual(draft.Tags));
    /// <summary>What the tags of one whole deck add to. Zero is a balanced count.</summary>
    public static long DeckSum(CountingSystem count) => 4 * (count.Tags.Take(9).Sum(tag => (long)tag) + 4L * count.Tags[9]);
    public static bool TagsBalanced(CountingSystem count) => count.Tags.Count == 10 && DeckSum(count) == 0;
}
