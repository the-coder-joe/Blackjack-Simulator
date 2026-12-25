using Blackjack.Reference;

int failures = 0;
switch (args)
{
    case ["games", var games]: CompareShoes(int.Parse(games)); break;
    case []: CompareShoes(300); break;
    default: Console.WriteLine("Usage: Reference [games N]"); return 2;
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
    long rounds = 0;
    Parallel.For(0, randomGames, seed => Attempt(() => Interlocked.Add(ref rounds, ShoeComparison.Run(RandomGames.Create(seed), 40, seed))));
    Console.WriteLine($"Compared {rounds:N0} rounds in {randomGames:N0} random games.");
}

void Attempt(Action check)
{
    try { check(); }
    catch (Exception error)
    {
        if (Interlocked.Increment(ref failures) <= 5) lock (args) Console.WriteLine($"\nFAILED {error.Message}\n");
    }
}
