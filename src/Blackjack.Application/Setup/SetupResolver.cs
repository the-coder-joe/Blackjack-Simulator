using System.Collections.Immutable;
using System.Numerics;
using System.Text;

namespace Blackjack.Application;

public enum SetupSeverity { Note, Warning, Error }
public enum SetupSection { Table, Players, Strategy, Counting, Entry, Run }
public enum SetupField { Decks, Burns, Cut, FixedRounds, MaxHands, Payout, SurrenderUpcards, SurrenderOptions, Liability,
    DealerSequence, Seats, AnalyzePlayer, SavedPlayer, Strategy, CountingSystem, EntryRules, LeaveAt, CardTags,
    CountMode, CountRounding, DeckEstimate, StrategySquare, Deviations, Target, Seed, Workers, TableMinimum, TableMaximum }
public sealed record SetupIssue(SetupSeverity Severity, SetupSection Section, string Message, Guid? PlayerId = null,
    StrategySquare? Square = null, Guid? ItemId = null, SetupField? Field = null);

/// <summary>Config is null while any issue is an error.</summary>
public sealed record SetupResolution(SimulationConfig? Config, ImmutableList<SetupIssue> Issues)
{
    /// <summary>Names in the same order as the resolved config's players.</summary>
    public ImmutableList<string> PlayerNames { get; init; } = [];
}

/// <summary>
/// Combines a setup with its saved items into frozen simulator inputs. Equal play always produces equal text,
/// so saved results still match after an item is renamed or its edits are reordered.
/// </summary>
public static class SetupResolver
{
    public static SetupResolution Resolve(GameSetup setup, SetupLibrary library)
    {
        var issues = ImmutableList.CreateBuilder<SetupIssue>();
        void Add(SetupSeverity severity, SetupSection section, string message, Guid? player = null,
            StrategySquare? square = null, Guid? item = null, SetupField? field = null) => issues.Add(new(severity, section, message, player, square, item, field));

        CheckTable(setup, Add);
        var game = setup.Game;
        // Native rejects these deck counts, so there is no chart to compare against.
        if (game.Decks is < 1 or > 8) return new(null, issues.ToImmutable());

        var builtIn = StrategyChart.BuiltIn(game.Decks, game.HitSoft17, game.DoubleAfterSplit);
        var order = setup.Seats.Where(seat => seat.Slot == 1).OrderBy(seat => seat.Position)
            .Select(seat => seat.PlayerId).Distinct().ToList();
        var players = new List<PlayerConfig>();
        var names = ImmutableList.CreateBuilder<string>();
        var coverage = new List<Coverage>();
        var opens = false;
        foreach (var id in order)
        {
            var player = setup.Players.Find(value => value.Id == id);
            if (player == null) continue;
            var settings = library.Settings(player);
            var strategy = settings == null ? null : library.Strategy(settings.StrategyId);
            var count = settings?.CountId is Guid countId ? library.Count(countId) : null;
            if (settings == null || strategy == null || (settings.CountId != null && count == null))
            {
                Add(SetupSeverity.Error, SetupSection.Players, $"{player.Name} uses a saved item that no longer exists.", id, item: settings == null ? player.SavedPlayerId : strategy == null ? settings.StrategyId : settings.CountId,
                    field: settings == null ? SetupField.SavedPlayer : strategy == null ? SetupField.Strategy : SetupField.CountingSystem);
                continue;
            }

            var twoSeats = setup.Seats.Any(seat => seat.PlayerId == id && seat.Slot == 2);
            opens |= CheckEntry(player, settings, count, game.Decks, twoSeats, Add);
            if (count != null) CheckCount(player, count, Add);
            players.Add(new(count != null,
                twoSeats ? settings.SecondSpotAt ?? int.MinValue : null, settings.StartsPlaying,
                settings.EnterAt ?? int.MinValue, settings.LeaveAt ?? int.MinValue,
                count == null ? null : CountText(count), StrategyText(player, settings, strategy, count, builtIn, game, Add),
                count?.StartingCounts.GetValueOrDefault(game.Decks) ?? 0,
                settings.UseDeviations ? count?.InsuranceAt : null));
            names.Add(player.Name);
            if (player.Record is { } flags)
                coverage.Add(new(players.Count - 1, flags,
                    count == null ? CountKey.None : count.Mode == CountMode.RunningCount ? CountKey.Running : CountKey.Rounded,
                    Rounding: count?.Rounding ?? CountRounding.Floor));
        }

        // The engine needs an occupied seat on the first round of every shoe.
        if (players.Count > 0 && !opens)
            Add(SetupSeverity.Error, SetupSection.Entry, "Someone must play the first round. Add a player who plays every round.", field: SetupField.EntryRules);
        if (issues.Any(issue => issue.Severity == SetupSeverity.Error)) return new(null, issues.ToImmutable());
        var focal = order.IndexOf(setup.FocalPlayerId);
        var divisor = (uint)BigInteger.GreatestCommonDivisor(game.NaturalNumerator, game.NaturalDenominator);
        return new(game with
        {
            NaturalNumerator = game.NaturalNumerator / divisor, NaturalDenominator = game.NaturalDenominator / divisor,
            Players = players,
            Seats = setup.Seats.OrderBy(seat => seat.Position)
                .Select(seat => new Seat(order.IndexOf(seat.PlayerId), seat.Slot)).ToArray(),
            Coverage = coverage.OrderByDescending(item => item.Player == focal).ToArray()
        }, issues.ToImmutable()) { PlayerNames = names.ToImmutable() };
    }

    private delegate void Report(SetupSeverity severity, SetupSection section, string message, Guid? player = null,
        StrategySquare? square = null, Guid? item = null, SetupField? field = null);

    public const string BetLimitOrderError = "The minimum bet must be at or below the maximum bet.";

    private static void CheckTable(GameSetup setup, Report add)
    {
        var game = setup.Game;
        void Error(SetupSection section, string message, SetupField field) => add(SetupSeverity.Error, section, message, field: field);
        bool ValidBetLimit(decimal? amount, string name, SetupField field)
        {
            if (amount is not decimal value) return true;
            if (value <= 0) Error(SetupSection.Table, $"The {name} bet must be above $0.", field);
            else if (decimal.Round(value, 2) != value) Error(SetupSection.Table, $"Enter the {name} bet in whole cents.", field);
            else return true;
            return false;
        }
        var validMinimum = ValidBetLimit(setup.TableMinimum, "minimum", SetupField.TableMinimum);
        var validMaximum = ValidBetLimit(setup.TableMaximum, "maximum", SetupField.TableMaximum);
        if (validMinimum && validMaximum && setup.TableMinimum > setup.TableMaximum)
            Error(SetupSection.Table, BetLimitOrderError, SetupField.TableMinimum);
        if (game.Decks is not (1 or 2 or 4 or 6 or 8)) Error(SetupSection.Table, "Use 1, 2, 4, 6 or 8 decks.", SetupField.Decks);
        var available = game.Decks * 52 - game.Burns;
        var dealer = game.DealerSequence == DealerSequence.AmericanPeek ? 2 : 1;
        if (game.Burns < 0 || available <= 2 + dealer) Error(SetupSection.Table, "Too many burn cards.", SetupField.Burns);
        else if (game.FixedRounds == 0 && (game.Cut < 0 || game.Cut >= available))
            Error(SetupSection.Table, "The cut must leave at least one card to deal.", SetupField.Cut);
        else if (game.FixedRounds < 0 || game.FixedRounds > available / (2 + dealer))
            Error(SetupSection.Table, "That many rounds cannot fit in the shoe.", SetupField.FixedRounds);
        // One exhausted shoe fails the whole run. Measured limits are in Validation.md.
        else if (game.FixedRounds == 0 && game.Cut < 20 + 5 * setup.Seats.Count)
            add(SetupSeverity.Warning, SetupSection.Table,
                "At this cut, a round may run out of cards, which stops the run. Leave more cards undealt.", field: SetupField.Cut);
        else if (game.FixedRounds > Math.Max(0, (52L * game.Decks - game.Burns - 15) / (5 * setup.Seats.Count + 2)))
            add(SetupSeverity.Warning, SetupSection.Table,
                "With this many rounds, the shoe may run out of cards, which stops the run. Play fewer rounds per shoe.", field: SetupField.FixedRounds);
        if (game.MaxHands < 1) Error(SetupSection.Table, "Allow at least one hand per spot.", SetupField.MaxHands);
        if (game.NaturalNumerator == 0 || game.NaturalDenominator == 0)
            Error(SetupSection.Table, "Enter a blackjack payout.", SetupField.Payout);
        if ((game.EarlyUpcards & game.LateUpcards) != 0)
            Error(SetupSection.Table, "Early and late surrender cannot cover the same dealer card.", SetupField.SurrenderUpcards);
        if ((game.SurrenderAfterSplit || game.SurrenderMulti) && game.LateUpcards == 0)
            Error(SetupSection.Table, "Turn on late surrender to surrender after a split or extra card.", SetupField.SurrenderOptions);
        if (dealer == 2 && game.Liability != Liability.All)
            Error(SetupSection.Table, "Lost-bet rules only apply when the dealer has no hole card until players finish.", SetupField.Liability);
        if (dealer == 1) add(SetupSeverity.Warning, SetupSection.Strategy,
            "Basic strategy here assumes the dealer checks for blackjack first, so some plays may be wrong for this rule.", field: SetupField.DealerSequence);

        if (setup.Players.IsEmpty) Error(SetupSection.Players, "Add at least one player.", SetupField.Seats);
        if (setup.Players.Select(player => player.Id).Distinct().Count() != setup.Players.Count ||
            setup.Seats.Select(seat => seat.Position).Distinct().Count() != setup.Seats.Count ||
            setup.Seats.Select(seat => (seat.PlayerId, seat.Slot)).Distinct().Count() != setup.Seats.Count ||
            setup.Seats.Any(seat => seat.Slot is not (1 or 2) || !setup.Players.Any(player => player.Id == seat.PlayerId)) ||
            setup.Players.Any(player => !setup.Seats.Any(seat => seat.PlayerId == player.Id && seat.Slot == 1)))
            Error(SetupSection.Players, "Each player needs one main seat and at most one second seat.", SetupField.Seats);
        if (setup.Players.Find(player => player.Id == setup.FocalPlayerId)?.Record == null)
            Error(SetupSection.Players, "Choose whose results to show. That player's results must be recorded.", SetupField.AnalyzePlayer);
        if (setup.Target.Count == 0) Error(SetupSection.Run, "Enter how much to simulate.", SetupField.Target);
    }

    /// <summary>Returns whether the player is certain to be dealt the first round.</summary>
    private static bool CheckEntry(TablePlayer player, PlayerSettings settings, CountingSystem? count, int decks,
        bool twoSeats, Report add)
    {
        if (count == null && (settings.EnterAt != null || settings.LeaveAt != null || (twoSeats && settings.SecondSpotAt != null)))
            add(SetupSeverity.Error, SetupSection.Entry, $"{player.Name} needs a counting system to enter, leave or add a spot by count.", player.Id, field: SetupField.CountingSystem);
        if (settings.LeaveAt is int leave && (settings.EnterAt ?? int.MinValue) <= leave)
            add(SetupSeverity.Warning, SetupSection.Entry, $"{player.Name} can leave and re-enter at the same count.", player.Id, field: SetupField.LeaveAt);

        // A nonzero start converts differently by mode, so only a zero start is accepted here.
        return settings.StartsPlaying || settings.EnterAt == null ||
            (count?.StartingCounts.GetValueOrDefault(decks) ?? 0) == 0 && settings.EnterAt <= 0;
    }

    private static void CheckCount(TablePlayer player, CountingSystem count, Report add)
    {
        if (count.Tags.Count != 10) add(SetupSeverity.Error, SetupSection.Counting, $"{count.Name} needs ten card tags.", player.Id, item: count.Id, field: SetupField.CardTags);
        if (count.EstimateCards is < 1 or > 52 || !Enum.IsDefined(count.Rounding) || !Enum.IsDefined(count.Mode))
            add(SetupSeverity.Error, SetupSection.Counting, $"{count.Name} has invalid true count settings.", player.Id, item: count.Id, field: count.EstimateCards is < 1 or > 52 ? SetupField.DeckEstimate :
                !Enum.IsDefined(count.Rounding) ? SetupField.CountRounding : SetupField.CountMode);
    }

    // Hi-Lo with default settings stays null so existing results keep matching.
    internal static string? CountText(CountingSystem count)
    {
        var text = new StringBuilder(string.Join(',', count.Tags));
        if (count.Mode == CountMode.RunningCount) text.Append(";mode=running");
        else
        {
            if (count.Rounding != CountRounding.Floor) text.Append(";round=").Append(count.Rounding switch
            {
                CountRounding.Truncate => "truncate", CountRounding.NearestUp => "up", _ => "even"
            });
            if (count.EstimateCards != 1) text.Append(";estimate=").Append(count.EstimateCards);
        }
        var result = text.ToString();
        return result == string.Join(',', SetupLibrary.HiLo.Tags) ? null : result;
    }

    private static string? StrategyText(TablePlayer player, PlayerSettings settings, BasicStrategy strategy,
        CountingSystem? count, StrategyChart builtIn, SimulationConfig game, Report add)
    {
        void Error(SetupSection section, string message, StrategySquare square) =>
            add(SetupSeverity.Error, section, message, player.Id, square, section == SetupSection.Strategy ? strategy.Id : count?.Id,
                section == SetupSection.Strategy ? SetupField.StrategySquare : SetupField.Deviations);

        foreach (var edit in strategy.Edits)
            if (!StrategyPlays.ValidActions(edit.Square, edit.Actions)) Error(SetupSection.Strategy, $"{strategy.Name} has a square without a playable action.", edit.Square);
        foreach (var repeated in strategy.Edits.GroupBy(edit => (edit.Square, edit.When)).Where(group => group.Count() > 1))
            Error(SetupSection.Strategy, $"{strategy.Name} sets the same square twice.", repeated.Key.Square);

        var chart = builtIn.With(strategy, game.HitSoft17);
        var lines = new List<string>();
        foreach (var square in StrategyChart.Squares)
        {
            var actions = chart[square];
            if (actions.SequenceEqual(builtIn[square])) continue;
            // Split aces may be limited to stand or split. Without either, play would have no legal choice.
            if (square is { Hand: HandKind.Pair, Row: 1 } && !actions.Any(action => action is PlayAction.Stand or PlayAction.Split))
                actions = actions.Concat(chart[new(HandKind.Soft, 12, square.Upcard)]).Append(PlayAction.Stand)
                    .Distinct().ToImmutableList();
            lines.Add($"= {Cell(square)} {(actions.IsEmpty ? "-" : string.Concat(actions.Select(Letter)))}");
        }

        if (count != null && settings.UseDeviations)
        {
            foreach (var group in count.Deviations.Where(item => StrategyChart.Applies(item.When, game.HitSoft17))
                         .GroupBy(item => item.Square).OrderBy(group => group.Key.Hand).ThenBy(group => group.Key.Row)
                         .ThenBy(group => group.Key.Upcard))
            {
                var square = group.Key;
                if (group.Any(item => !StrategyPlays.ValidDeviation(square, item.Action)))
                {
                    Error(SetupSection.Counting, $"{count.Name} has a deviation that cannot be played.", square);
                    continue;
                }
                if (StrategyPlays.Overlap(group))
                    Error(SetupSection.Counting, $"{count.Name} has deviations that overlap on one square.", square);
                var basic = chart[square];
                var on = group.ToArray();
                if (on.Any(item => StrategyPlays.NoEffect(item, on, basic)))
                    add(SetupSeverity.Note, SetupSection.Counting, "This deviation has no effect with this strategy.", player.Id, square, count.Id, SetupField.Deviations);
                lines.AddRange(StrategyPlays.InPriority(group).Select(item =>
                    $"+ {Cell(square)} {Letter(item.Action)} {(item.AtMost ? "<=" : ">=")}{item.Threshold}"));
            }
        }
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    private static string Cell(StrategySquare square) =>
        $"{square.Hand switch { HandKind.Hard => 'H', HandKind.Soft => 'S', _ => 'P' }} {square.Row} {square.Upcard}";

    private static char Letter(PlayAction action) => action switch
    {
        PlayAction.Hit => 'H', PlayAction.Stand => 'S', PlayAction.Double => 'D', PlayAction.Split => 'P', _ => 'R'
    };
}
