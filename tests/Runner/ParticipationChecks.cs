using Blackjack.Application;
using System.Text.Json;

// Scripted shoes and expectations follow tests/table_test.cpp, reached here through the saved text.
internal static class ParticipationChecks
{
    private static readonly BatchRequest Request = new(42, 54, 0, 0, 1);
    private static readonly SimulationConfig Pair = new()
    {
        Seats = [new(0, 1), new(1, 1), new(0, 2), new(1, 2)],
        Coverage = [new(0, Signal: CountKey.Running), new(1, Signal: CountKey.Running)]
    };

    public static void Run()
    {
        CheckEntryAndExit();
        CheckSearchAndShuffle();
        CheckStay();
        CheckFractionalGate();
        CheckEquivalence();
        CheckSavedText();
        CheckRejections();
    }

    private static void CheckEntryAndExit()
    {
        const string leaver = "wait=2\nband 0 leave=rc>=3 second=rc>=3";
        const string joiner = "start=watch last=5\nband 0 enter=rc>=3 second=rc>=3";
        var game = Pair with { FixedRounds = 4, Players = [new(Participation: leaver), new(Participation: joiner)] };
        int[] cards = [8, 6, 9, 5, 6, 10, 9, 10, 9, 10, 8, 8, 6, 9, 5, 6, 9, 10, 10, 9, 10, 9, 10, 10, 9, 8];
        // Player 0 plays round 1, sits out two, then returns on two spots. Player 1
        // enters at five cards dealt and plays two, one and two spots.
        var result = Script(game, cards);
        Check(result.DealerRounds == 4 && Rounds(result, 0, 0) == 2 && Hands(result, 0) == 3 &&
            Rounds(result, 1, 0) == 1 && Hands(result, 1) == 5, "entry, exit, wait and second spot");

        var barred = game with { Players = [new(Participation: leaver + "\nreturn=no"), game.Players[1]] };
        Check(Rounds(Script(barred, [8, 6, 9, 5, 6, 10, 9, 10, 9, 10, 8, 8, 6, 9, 5, 6, 10, 9, 10, 9, 10, 8]), 0, 0) == 3,
            "no return after leaving");
        var late = game with { Players = [game.Players[0], new(Participation: joiner.Replace("last=5", "last=4"))] };
        Check(Script(late, cards).DealerRounds == 1, "last entry depth is inclusive");
    }

    private static void CheckSearchAndShuffle()
    {
        const string text = "search=10\nband 0\nband 6 leave=always away=always";
        var game = Pair with { Cut = 298, Players = [new(Participation: text), new()] };
        // Ten rounds of searching overlap two missed deals, leaving eight.
        var result = Script(game with { Seats = [new(0, 1), new(1, 1)] },
            [9, 10, 10, 9, 10, 8, 10, 10, 9, 8, 10, 10, 9, 8]);
        Check(result.DealerRounds == 3 && Rounds(result, 0, 1) == 1 && Rounds(result, 0, 3) == 2 &&
            Rounds(result, 0, 4) == 8 && Rounds(result, 1, 3) == 0, "search time overlaps missed deals");
        var shuffled = Script(game with { Seats = [new(0, 1), new(1, 1)],
            Players = [new(Participation: "shuffle=yes " + text), new()] }, [9, 10, 10, 9, 10, 8]);
        Check(shuffled.DealerRounds == 1 && Rounds(shuffled, 0, 4) == 10, "leaving forces a shuffle");
    }

    private static void CheckStay()
    {
        // The two spots win and lose against 19, so either blocked result keeps the player seated.
        foreach (var (stay, rounds) in new[] { ("", 1UL), ("stay=push", 1UL), ("stay=push,loss", 2UL), ("stay=push,win", 2UL) })
        {
            var game = new SimulationConfig { FixedRounds = 2, Seats = [new(0, 1), new(0, 2)],
                Players = [new(Participation: stay + "\nband 0 leave=always second=always")] };
            Check(Script(game, [10, 10, 10, 10, 8, 9, 10, 10, 10, 10, 8, 9]).DealerRounds == rounds, $"'{stay}' exit restriction");
        }
    }

    private static void CheckFractionalGate()
    {
        SimulationConfig Game(string start) => new() { Decks = 1, Cut = 0, FixedRounds = 1, Players = [new(
            CountTags: $"0,0,0,0,0,0,0,0,0,0;start={start}", Participation: "start=watch\nband 0 enter=raw>=2.5")] };
        // One full deck remains, so the raw true count equals the starting count.
        Check(Script(Game("5/2"), [10, 9, 9, 8]).DealerRounds == 1, "enter at exactly +2.5");
        Rejects(() => Script(Game("2.49"), [10, 9, 9, 8]), "no active seat");
    }

    private static void CheckEquivalence()
    {
        var game = new SimulationConfig { Seats = [new(0, 1), new(1, 1), new(0, 2)],
            Coverage = [new(0, (CollectionFlags)15), new(1, (CollectionFlags)15)] };
        string Seeded(PlayerConfig player)
        {
            using var plan = new NativePlan(game with { Players = [player, new()] });
            return JsonSerializer.Serialize(plan.Run(Request with { Shoes = 20 }) with { Retries = 0 });
        }
        var numbers = Seeded(new(SecondAt: 3, InitiallyPlaying: false, EnterAt: 1, LeaveAt: -1));
        Check(Seeded(new(Participation: "start=watch\nband 0 enter=>=1 leave=<=-1 second=>=3")) == numbers,
            "text matches the original numeric settings");
        Check(Seeded(new(Participation: "start=watch\nband 0 enter=>=1 leave=<=-1 second=>=3\nband 104 enter=>=1 leave=<=-1 second=>=3")) == numbers,
            "splitting a band without changing it has no effect");
    }

    private static void CheckSavedText()
    {
        Check(!JsonSerializer.Serialize(new PlayerConfig()).Contains("Participation"), "unused field stays out of saved runs");
        var player = new PlayerConfig(Participation: "wait=2\nband 0 leave=raw<=-1.5");
        Check(JsonSerializer.Deserialize<PlayerConfig>(JsonSerializer.Serialize(player)) == player, "participation JSON round trip");
    }

    private static void CheckRejections()
    {
        foreach (var (text, message) in new[]
        {
            ("wait", "key=value"), ("wait=-1", "0 to 1000000"), ("wait=1 wait=2", "duplicate participation"),
            ("wait=1\nwait=2", "duplicate participation"), ("start=away", "play or watch"), ("last=312", "within the shoe"),
            ("return=1", "yes or no"), ("stay=win", "must be push"), ("leave=always", "unknown participation setting"),
            ("band", "starting depth"), ("band 5", "start at 0"), ("band 0\nband 0", "start at 0"),
            ("band 0\nband 312", "beyond the shoe"), ("band 0 wait=1", "unknown participation band"),
            ("band 0 leave=never leave=always", "duplicate participation"), ("band 0 leave=3", "requires >= or <="),
            ("band 0 leave=>=2.5", "use raw"), ("band 0 second=always", "reserved Y seat")
        })
            Rejects(() => new NativePlan(new() { Players = [new(Participation: text)] }).Dispose(), message);
        foreach (var player in new PlayerConfig[] { new(SecondAt: 1), new(InitiallyPlaying: false), new(EnterAt: 1), new(LeaveAt: 0) })
            Rejects(() => new NativePlan(new() { Players = [player with { Participation = "wait=1" }],
                Seats = [new(0, 1), new(0, 2)] }).Dispose(), "conflicts with player entry settings");
        Rejects(() => new NativePlan(new() { Players = [new(Counting: false, Participation: "band 0 leave=<=0")],
            Coverage = [new(Signal: CountKey.None)] }).Dispose(), "requires a counting player");
    }

    private static ulong Rounds(BatchResult result, int player, int activity) => result.Players[player].Rows
        .Where(row => row.Key.Activity == activity).Aggregate(0UL, (sum, row) => sum + row.Rounds);
    private static ulong Hands(BatchResult result, int player) => result.Players[player].Rows
        .Aggregate(0UL, (sum, row) => sum + row.OriginalHands);

    private static BatchResult Script(SimulationConfig config, int[] ranks)
    {
        using var plan = new NativePlan(config);
        var used = new int[14];
        return plan.Scripted(Request, ranks.Select(rank => (byte)(4 * (rank - 1) + used[rank]++ % 4)).ToArray());
    }

    private static void Rejects(Action action, string message)
    {
        try { action(); }
        catch (NativeSimulationException error) when (error.Message.Contains(message)) { return; }
        throw new InvalidOperationException($"Expected rejection: {message}");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Participation: " + message);
    }
}
