# Table, player and hand model

Accepted ownership and seating design for GAME-08–13, RULE-05–08, SEAT-01/11 and SIM-09. Native layouts and the comparison view remain proposals. See the [contract register](Data-Contracts.md#simulator-contract-register), [rules](Game-Rules.md) and [playing decisions](Playing-Strategy.md).

## Ownership and order

| Object | Identity | Lifetime and responsibility |
|---|---|---|
| Player | Player index | One strategy binding and one observer history if counting. Two spots owned by the same player share both |
| Seat | Position in dealing order | Reserved location in the table configuration. Empty positions receive no cards |
| Spot | Seat activated for this round | One initial wager and all its descendant hands. The player’s slots X and Y retain their identities regardless of position |
| Hand | Round, seat, local slot | One live or completed hand. Preserve original/split origin, split-ace ancestry, stake components and outcome through settlement |
| Dealer | One per round | Own hand and hidden-card state. All players face the same outcome |

A split creates an additional hand under the existing spot. Opening a second spot adds an initial hand at a separate position in each initial dealing pass. Both affect subsequent cards differently. No adjacency requirement. Treat a reserved inactive spot as empty for the whole round.

Seat count is a configuration value. Each player independently selects a versioned strategy and optional counting system. Even when two players select identical definitions, allocate separate observer histories and exposure tracking. Share immutable compiled tables only. Two spots assigned to the same player use one observer. A non-counting player has no count to display.

## Layout and lifetime

Use compact worker-local hand and player records for frequently visited fields. Examples include running hand totals and card count, live action status, active spot, participation state and indices into the plan and other round storage. Keep observer count state in separate arrays indexed by observer. Each observer reads their resolved count system and updates only on exposure events visible to them.

Choose plan variants according to enabled rules and strategies. Keep less frequently consulted fields in worker-local indexed side storage where that suits the access pattern. Preserve exact ranked and suited cards for composition, pair and split tests, and keep stable hand and spot indices for accessing split ancestry, original or added stake origins, liability and insurance components. Preserve dealer and per-player visibility state for the full time it can affect legal decisions and count updates, including cards privately exposed before a later public reveal. Production settlement and decisions must be able to reach every applicable detail independently of diagnostics.

Reset per-round state by its lifetime. Keep observer state until the appropriate shuffle reset. Retain completed hand identities and components through settlement, even when no event trace is captured. Allocate diagnostic event storage only for calls with tracing enabled. Save the normal replay inputs, stream assignments and lineage with production samples. The placement and size of native records remain internal and are selected with whole-round measurements.

## Statistics by player

Select any nonempty subset of players for production statistics. Proposed default is the focal player alone. Freeze the selection as output coverage. Never change the deal, exposure history, actions or random stream when toggling collection. A player with two spots has one collection setting.

Accumulate each selected player's own pre-bet signal, depth, activity, hands and net spot moments by batch. For a non-counter use a single unconditioned band at each depth, with no count index or count-based wager. A surrounding player's single spot uses x. Reserve xy for two spots owned by one player. Players at the same table share outcomes through the dealer and shoe. Separate rows cannot reconstruct exact round-by-round covariance between players.

## Comparing players

Keep two views distinct. In actual play, show each player's own hand and information at their turn. In a same-decision preview, supply the same visible hand, legal mask, dealer upcard, phase and decision event to each compatible strategy. Use each observer's count at that event. Suppress preview if it would disclose private cards. A preview never advances the shoe or changes stakes. It answers what each would choose now, without projecting a hypothetical outcome.

Show the first different count update, first different preview action and subsequent actual decisions separately. Different count systems can have different scales. Show each signal and threshold in that player's units. To isolate strategy effects, assign the same count to both players. To isolate counting effects, use the same strategy and change one count definition.

Application → simulator diagnostic request: compiled plan, replay coordinates or scripted deal, ordered player indices, event range and actual/preview selection. Use the same bounded trace mechanism as the [strategy diagnostics](Playing-Strategy.md). Simulator → application: ordered event number, actor, seat, affected observer, visible card or hidden marker, scaled RC and scale, depth, decision signal, strategy entry ID, action and actual/preview flag or unavailable reason. Return snapshots before executing the selected action. Save replay coordinates and frozen plan inputs alongside the selected players’ aggregates. No callbacks or per-player event arrays in production batches.

## Compile and run

1. Resolve each player’s strategy, observer and [participation policy](Participation.md). Reserve one or two positions per player. Evaluate participation simultaneously and compact the active seats in physical order. Never deal an empty round.
2. Size a contiguous hand pool per worker using checked multiplication of maximum active spots by the effective per-spot cap. Store the dealer separately. Reuse the allocation across rounds. Prefer stable slot indices to pointers into growable containers. No arbitrary seven-seat limit. Reject unsupported capacity and unsafe shoe settings before execution where detectable.
3. Capture one pre-bet snapshot per observer. Choose the active list once. Deal a card to each active seat in order, dealer upcard, then a second pass. American games draw a hidden dealer card. Delayed games defer the draw. Only exposure events update each eligible observer once, even when that observer owns two spots.
4. Play spots in seat order, completing descendants before advancing. Start each spot with slot 0. On split keep the first card in that slot, move the second into the next free slot, and link the new slot immediately after the current one. Mark both as split descendants. Record the split as a trace event. Reset hand-specific state without losing original stake provenance. Moving cards neither draws nor reveals them. Check capacity before mutation.
5. By default draw the replacement for the current split hand, finish it and then draw for its sibling. A resplit of slot 0 can produce play order 0 → 2 → 1. Use the links for play and the contiguous used range for settlement. Slot reuse within the split is visible in the trace via event order. Keep completed slots until settlement. A different replacement-card order changes the sample and requires versioning.
6. Resolve one dealer outcome. Fold all hand returns into their originating spots before computing x², y² or xy. For each selected player include insurance once per eligible original spot. Count their active spots as original hands and successful splits as additional hands. Keep observer history through round reset. Reset counts on shuffle.

## Application → simulator

Embed a table block in bj_config_v1. C# supplies arrays in stable order during compilation. C++ validates and copies them. Use the common plan lifetime, version checks and issue format. Burn and reveal settings remain separate rule inputs.

~~~c
typedef struct {
    uint32_t strategy_index, observer_index, participation_index;
} bj_player_v1;

typedef struct {
    uint32_t position, player_index, player_slot;
} bj_seat_v1;

typedef struct {
    uint32_t size_bytes, version, focal_player_index;
    const bj_player_v1 *players;
    uint32_t player_count;
    const bj_seat_v1 *seats;
    uint32_t seat_count;
} bj_table_v1;
~~~

- Version 1 indices are zero-based. Positions are sorted and unique. Each player has exactly one primary seat (player_slot 1) and optionally a secondary seat (2). The focal player is the default selection. Collect X/Y moments separately for each selected player. Validate participation_index against the policy array.
- Strategy and observer indices must agree with the resolved strategy block. UINT32_MAX means no counting observer for a count-independent player. Independent observers can reuse immutable counting tables without sharing mutable state. Require the corresponding player's observer for count-keyed results or count-dependent decisions.
- Issue field IDs 300–303 identify table shape, player binding, seat binding and capacity. Use item_index for the offending array element. Reject invalid indices, missing X, duplicate Y, conflicting ownership and impossible participation settings. Include ordered positions, bindings, active-seat policy and dealing semantics in compatibility checks. Cosmetic player names stay in C#.

## Simulator → application

Reuse existing compile info, errors, totals and bucket moments. No per-hand buffers for production. In diagnostics attach round number, seat position, player index, player slot, local hand slot, sibling creation event, visible snapshot and stake attribution to ordered events. For dealer-only events use UINT32_MAX for inapplicable IDs. The native trace layout remains open.

[Scripted C++ fixture](tests/table_fixture.cpp) covers the worked examples below. It uses hard values and predetermined actions to isolate ownership, order and public visibility. It is not a generic round engine.

| Case | Expected |
|---|---|
| X splits eights twice, doubles first child, other player stands, Y stands, dealer busts with 24 | Two focal initial hands, two additional hands, X plays 0 → 2 → 1. X nets +4, Y +1 and xy = 4. Dealer ten is counted once on reveal |
| Hand cap reached with another 8–8 | Reject split with both cards and current hand count unchanged |
| Focal hand is 15 in either seat, dealer shows 6. Earlier player hits a 2 if seated first | Hi-Lo at the focal decision is +1 when first and +2 when second |
| A and B both have 9 + 7 against 10. A counts sevens as 0 and stands at RC ≥ 0. B counts sevens as +1 and stands at RC ≥ +1 | At A's turn, A has −1 and hits, B previews stand at +1. A draws 4, so B actually stands at +2. The hidden 6 never enters either count |
| Eight observers, private 5 shown to the last player then revealed publicly | The last player reaches +1 first. Everyone ends at +1, including the original observer |

Before integration, repeat through C# and add watched rounds, forced split aces, no-reveal rounds, exhaustion, reset across shoes and malformed bindings. See [participation timing](Participation.md).

