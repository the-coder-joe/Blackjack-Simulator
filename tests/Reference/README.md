# Reference simulator

A second blackjack simulator, written from the rule documents, used to check the C++ engine. It is slow and plain on purpose. It shares no game logic with the engine.

## Run

Build the native Release DLL first, then from the repository root:

```powershell
dotnet build tests/Reference -c Release -m:1
$reference = 'tests/Reference/bin/Release/net10.0/Reference.dll'
dotnet $reference                 # about 10 seconds
dotnet $reference games 40000     # about 4 minutes
dotnet $reference sample 20000    # about 4 minutes
```

## What to read to trust it

| File | Contents |
|---|---|
| [Table.cs](Table.cs) | One round in dealing order: deal, offers, play, dealer, settlement |
| [Rules.cs](Rules.cs) | Every table rule, in words |
| [Strategy.cs](Strategy.cs) | Choosing a play, and basic strategy typed as charts to compare by eye |
| [Counting.cs](Counting.cs) | Tags and true count |
| [Cards.cs](Cards.cs) | Cards, hand totals and the shuffle |
| [WorkedHands.cs](WorkedHands.cs) | Hands settled on paper, which test this simulator without the engine |

The other files connect it to the engine. They do not decide how blackjack is played.

## What is compared

- **Same shoes.** Both get one shuffled shoe. For every round and player: count before the round, spots played, money on each spot, hits, stands, doubles, splits, surrenders and insurance bets. Each round starts at a different depth, so the engine's totals per depth describe single rounds.
- **Random games.** Random rules, counts, deviations, deliberately bad strategies, up to three players, second spots and back-counting.
- **Own shuffles.** Each simulator shuffles for itself and the share of rounds and player result at each true count are compared. This covers the engine's shuffler and normal batch path.
- **Basic strategy.** The engine's built-in chart against the published chart, 4 to 8 decks.

## Results, 2026-12-24

Windows x64 Release. 758,079 rounds in 64 standard games and 28,774,304 rounds in 40,000 random games matched exactly. The three sampled games, 20,000 groups of 500 shoes each, differed by at most 2.44 standard errors.

Seventeen mistakes were planted in the reference one at a time, before the fixes below. The quick check caught sixteen. The other, adding a resplit hand at the end instead of next in line, swaps two identical one-card hands and cannot change a result.

## Fixed engine faults

The first comparison found these. Saved results from games with early surrender, or without a dealer hole card, were produced by the old behavior and will not repeat exactly.

1. **Early surrender used late surrender advice.** It gave up only hard 15–17. It now follows the [published list](https://wizardofodds.com/games/blackjack/surrender/), which adds hard 5–7 and 12–14 against an ace and 14 against a 10. Six decks, S17, early surrender against ace and ten, 3 million shoes each: the player result was −0.133% with the old list and +0.189% with the new one, against −0.435% with no surrender. Standard errors are about 0.01.
2. **A pair of eights was surrendered early against a 9.** It now splits when a split is allowed.
3. **A dealer without a hole card drew a card nobody needed**, for example after every hand had busted and all bets were lost either way. [Round execution](../../Round-Execution.md) draws only when a blackjack could affect a stake or insurance.

The early surrender list is the four to eight deck one. The same page gives small exceptions for one and two decks, which neither simulator applies.

## Limits

- Both simulators were written against the same documents. A mistake in a document would appear in both.
- Not compared: participation depth bands, leaving the table entirely, search delays, forced shuffles, running counts with side counts, deck estimation steps, half or fractional tags, suit-specific strategy entries and statistics beyond signs, actions and first and second moments.
- The sampled games use one player at one spot.
