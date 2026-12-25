using Blackjack.Reference;

// Reference.dll                 the quick check, about ten seconds
// Reference.dll games 20000     the quick check with more random games
// Reference.dll sample 20000    long-run averages with separate shuffles, in groups of 500 shoes
int failures = 0;
switch (args)
{
    case ["sample", var groups]: CompareSamples(int.Parse(groups)); break;
    case ["games", var games]: CompareShoes(int.Parse(games)); break;
    case []: CompareShoes(1000); break;
    default: Console.WriteLine("Usage: Reference [games N | sample N]"); return 2;
}
Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} checks failed.");
return failures == 0 ? 0 : 1;

void CompareShoes(int randomGames)
{
    Console.WriteLine($"{WorkedHands.Run()} worked hands passed.");

    foreach (int decks in new[] { 4, 5, 6, 7, 8 })
        foreach (bool h17 in new[] { false, true })
            foreach (bool das in new[] { false, true })
                Attempt(() => ChartComparison.Run(decks, h17, das));
    Console.WriteLine("Compared the engine's basic strategy with the published charts for 4 to 8 decks.");

    long rounds = 0;
    Parallel.ForEach(StandardGames.All, game => Attempt(() => Interlocked.Add(ref rounds, ShoeComparison.Run(game, 400, seed: 1))));
    Console.WriteLine($"Compared {rounds:N0} rounds in {StandardGames.All.Count} standard games.");

    rounds = 0;
    Parallel.For(0, randomGames, seed => Attempt(() => Interlocked.Add(ref rounds, ShoeComparison.Run(RandomGames.Create(seed), 40, seed))));
    Console.WriteLine($"Compared {rounds:N0} rounds in {randomGames:N0} random games.");
}

void CompareSamples(int groups)
{
    // About 60 numbers are compared per game, so chance alone rarely gives a difference above 4.5.
    const double limit = 4.5;
    foreach (var game in new[] { StandardGames.Create(6, false, true, false, false), StandardGames.Create(8, true, true, true, true), StandardGames.Create(2, true, false, false, false) })
        Attempt(() =>
        {
            double worst = SampleComparison.Run(game, groups);
            Console.WriteLine($"  Largest difference: {worst:F2} standard errors.");
            if (!(worst <= limit)) throw new MismatchException($"{game.Name} differs by more than {limit} standard errors.");
        });
}

void Attempt(Action check)
{
    try { check(); }
    catch (Exception error)
    {
        if (Interlocked.Increment(ref failures) <= 5) lock (args) Console.WriteLine($"\nFAILED {error.Message}\n");
    }
}
