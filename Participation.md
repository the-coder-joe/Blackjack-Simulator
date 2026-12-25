# Participation and Wonging

Each player independently chooses when to watch, play one or two reserved spots, stop playing or abandon observation. See [SEAT-01–11](Blackjack-Requirements.md#seat), [table ownership](Table-Model.md) and the [contract register](Data-Contracts.md#simulator-contract-register). The following timing and tie rules are proposed defaults for a single simulated table.

## Editor

Start with play-all on one spot. Offer presets for watch before entry, departure, and adding a second spot. Allow edits to every preset. Each player gets a starting mode, depth bands, latest entry depth, return permission and delay, exit restrictions, force-shuffle switch and search delay. Each band supplies four conditions: enter, exit, abandon observation, activate second spot. Conditions support always, never or a signed comparison against the player's RC, raw TC or rounded TC. A constant-true second condition plays two throughout. Keep wager amounts separate.

Preview a player's state before and after each boundary, alongside the actual active seat order. Show why an apparent threshold crossing had no effect. Distinguish skipped rounds with observation from absence without observation. Flag a possible empty opening table before starting.

## One simultaneous decision before each round

1. Check the cut or fixed-round stop first. End a finished shoe without evaluating a phantom next round. On a fresh shoe reset counts, prior outcomes and cooldowns. Initialize each player as watching or playing. A player starting in play gets the opening hand before any exit test.
2. Freeze cards dealt, observer signals, previous settled outcomes and cooldowns. Each player evaluates their own policy from this snapshot. No proposal changes another player's input.
3. **Watching:** abandonment wins over entry. Otherwise permit entry if the condition passes, current depth is at or before the inclusive last-entry point, and any return permission and delay are satisfied. A player who never entered is not a returning player.
4. **Playing:** check exit only after a played round. A blocked exit keeps the player in play. An allowed exit goes to watching or directly away if abandonment also matches. Never re-enter in that same decision. A delay of two means two completed watched rounds including the round just sat out. Zero allows return at the next decision. A player remaining in play may add a second spot beyond the entry cutoff.
5. **Away:** no cards or exposure updates until the next shoe. The model does not follow another live table. See search accounting below.
6. Evaluate spot count for each continuing or newly active player. A switch from two to one is not a departure. If any permitted exit requests a shuffle, reset the whole table before dealing. Otherwise compact reserved seats in deal order. If nobody plays, end the shoe without a dealer cycle. An empty opening is an explicit no-opening error to avoid a zero-progress simulation. Require an active player or reachable opening condition. Never insert a synthetic player.
7. Lock the seat list through settlement. Decrement waits only for completed watched rounds. Price all settled hand components in units of their own original spot. Derive one win/push/loss sign per spot, then OR the signs for the previous round. An exit is blocked if **any** prior spot matches the blocked set. Thus win + loss is not a push. This stays invariant under positive per-spot bet changes.

## Time and results

A departure to watching costs no search time. Abandoning observation starts one search delay. Subsequent dealer rounds while away are idle and consume that delay concurrently. At shoe end, including a forced shuffle, add only the unconsumed delay to idle opportunities, then restart observers at the next shoe. Leaving with ten search rounds and two missed deals produces ten idle opportunities, not twelve. Missing twelve deals produces twelve. This is a single-table approximation to searching, with no mid-shoe arrival at a different table.

For each recorded player, dealer rounds = played + watched + missed while away. Idle opportunities = missed while away + residual search. Total opportunities = played + watched + idle. Only played and watched rounds have observed count buckets. An immediate shuffle creates no dealer round. A surrounding player's search time never adds idle time to the focal player's totals. Estimated back-counting and constant two-hand analysis remain separate from direct simulation. Never stack estimates or estimate mid-shoe spot switching.

## Quick estimates

[QuickEstimates](src/Blackjack.Application/Analysis/QuickEstimates.cs) approximates back-counting or constant two-spot play from a run where the player plays one spot every round. The result has its own type, label, source run and assumptions, so it cannot be saved or pinned as a simulated result. It refuses to combine the two estimates or to estimate switching spots during a shoe, and supplies the matching configuration for a direct simulation.

Back-counting plays every round at the entry count or higher. Between the exit and entry counts it assumes the share played rises evenly, as for a random walk. Watched rounds are scaled up because they use fewer cards. Two spots assume a covariance of 0.5 squared units between spots unless another value is given.

One comparison used a million six-deck shoes per run with one other player, $10 bets and $50 from +2. Means are dollars per opportunity.

| Estimate | Played, estimate / direct | Mean, estimate / direct | SD, estimate / direct |
|---|---|---|---|
| Enter +2, leave +1 | 10.1% / 9.9% | 0.087 / 0.077 | 17.8 / 17.6 |
| Enter +2, leave −1 | 23.2% / 14.4% | 0.094 / 0.082 | 18.8 / 17.8 |
| Two spots | 100% / 100% | 0.134 / 0.128 | 39.7 / 39.3 |

The direct standard errors were 0.003 for back-counting and 0.009 for two spots. A wide gap between entry and exit overstates time in play because each shoe starts with the player out. Prefer a direct simulation for decisions.

## Application → simulator

**Production.** The optional `Participation` text on `PlayerConfig` reaches every policy setting through `bj_compile_policies_v2`. Its grammar is in [blackjack.h](src/Blackjack.Native/include/blackjack.h). For example, this player watches first, enters at +1, leaves at −1, and stops entering after 156 cards:

```text
start=watch last=156 wait=2
band 0 enter=>=1 leave=<=-1
```

The original numeric fields still work. Text cannot be combined with them. Null text is left out of the saved JSON, so existing specification hashes do not change. The structs below are the earlier proposal.

Compile one resolved policy per player binding. Pass shared read-only policy, band and predicate arrays in bj_config_v1. All indices are zero-based. Use the normal compile call, validation, copy and release lifecycle. Include effective policies and decision semantics version in sample matching and replay.

~~~c
typedef struct {
    int64_t numerator;
    uint64_t denominator;
    uint32_t signal, comparison;
} bj_gate_v1;

typedef struct {
    uint32_t begin_dealt, end_dealt;
    uint32_t enter_gate, exit_gate, abandon_gate, second_gate;
} bj_band_v1;

typedef struct {
    uint32_t initial_play, first_band, band_count, last_entry_dealt;
    uint32_t allow_return, wait_rounds, blocked_outcomes;
    uint32_t shuffle_on_exit, search_rounds;
} bj_participation_v1;
~~~

- Gate signals 0 never, 1 RC, 2 raw TC, 3 rounded TC, 4 always. Comparison codes follow the strategy contract. Constants use 0/1 with comparison zero. Otherwise require a compatible observer and reduced rational threshold in user count units. Use that observer's rounding convention for rounded TC.
- Bands cover the entire pre-round depth domain with adjacent nonempty half-open intervals in cards dealt (including burns), from 0 to 52 × decks exclusive. Last entry is inclusive, UINT32_MAX means unrestricted. Delays are nonnegative opportunities. Flags are 0 or 1. Block bits are loss 1, push 2, win 4. Support masks 0, 2, 6 and 3.
- Issue field IDs 400–403 identify policy, band, gate and no opening. Return the player block and offending item when applicable. Validate bounds before dereferencing. Reject missing secondary seats for enabled second gates, bad bands, unknown signals and incompatible observers. An empty opening detected during execution fails the batch with no usable rows. Report the reason through diagnostics.
- Precompute depth-to-band indices and compatible integer RC thresholds. Share immutable comparisons, never mutable observer state. For fixed participation cache the ordered seat list. For dynamic play use a preallocated active-index buffer and one ordered pass only when occupancy changes. Avoid enumerating 3^players lineups.

## Simulator → application

Return per-player bucket activities 0–2 for watched and played rounds, 3 for missed deals and 4 for residual search time. Reconstruct idle time per player from 3 and 4. Keep table totals independent of collection settings. Trace-only rows include pre-round depth, player, old and proposed mode, signal and threshold, blocked outcome bits, wait remaining, requested spots, resulting active positions and table-wide shuffle reason. Keep diagnostic rows outside timed production batches. A policy change requires compatible saved data or resimulation.

## Checks

[Scripted fixture](tests/participation_fixture.cpp) drives two independent players with supplied integer signals. Three example thresholds are enter at +2, leave at 0 or lower and two spots at +3. A four-round sequence with two watched rounds tests seat order and reentry. Additional checks cover the depth boundary, last entry, denied reentry, mixed outcome masks, forced shuffle, empty tables and overlapping search time. This fixture does not simulate cards or run the managed adapter.

Before production, run end-to-end tests with real counts, exact threshold ties, a cut during search, inactive observers, a fresh shoe after a forced shuffle and an all-watch invalid configuration. Compare the same scenario with different player storage orders while preserving physical seat order.

