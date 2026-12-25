# Blackjack simulator architecture

The first target is the worked six-deck case in the [requirements](Blackjack-Requirements.md). Use C++ for the simulation engine and C# for the rest of the application. The [desktop plan](UI-Plan.md) uses Avalonia on .NET 10. The [application plan](Application-Plan.md) covers sample selection and job orchestration. [Simulation storage](Storage.md) uses a SQLite catalog and portable binary archives with independently compressed Zstd blocks.

## Running a native shoe

The native entry point for Phases 2–5 is [TablePlan](src/Blackjack.Native/table.hpp). Construct it once from the resolved table, rules, strategy and counting definitions. Each call to `run` starts a fresh shoe. Keep the same stream across successive shoes of one logical batch. The [replay test](tests/replay_test.cpp) runs this example and independently checks the count before each decision.

```cpp
#include "table.hpp"

bj::TableConfig config; // Six decks, 78 cut off, S17, DAS, no RSA, 3:2, one Hi-Lo player
config.rules.late_upcards = 0x7fe; // bits 1 through 10
config.rules.insurance = bj::Insurance::all;
const bj::TablePlan plan(config);
bj::Stream stream(42, 54);
auto result = plan.run(stream, {.trace = true});
```

The first argument can also be a fresh [scripted shoe](src/Blackjack.Native/cards.hpp). A script supplies faces in deal order, including burns and hidden cards. Exhausting that prefix fails the call. The seeded overload commits the new stream position only after success.

The [round controller](src/Blackjack.Native/round.cpp) owns legality and settlement. It supplies the [strategy](src/Blackjack.Native/strategy.hpp) with the visible hand, upcard, phase, origin, legal mask and current observer signals. The table retains the opening count separately. A revealed card has a stable shoe position, so moving it to a split hand or revealing it twice cannot add another tag.

With tracing off, the result contains the shoe stop reason, dealer rounds and selected players' activity. With tracing on, inspect each opening, decision, strategy source ID, public event and spot ledger. A forced shuffle can have an opening without a settlement. The native C++ interfaces remain internal. The [managed runner](src/Blackjack.Application/SimulationRunner.cs) calls ABI v2 for aggregate results. See [reproduction commands](Validation.md#managed-runner).

## Planning each simulator feature

For each planning step, update the [contract register](Data-Contracts.md#simulator-contract-register) alongside the design. Record both directions, including explicit cases where nothing new crosses the boundary. Describe units, validation and failures, ownership and lifetime, version and replay impact, and a test through the C# adapter. Separate decisions made during configuration from work repeated for each shoe, round or card.

## Where C# calls C++

The [data contracts](Data-Contracts.md) define the proposed inputs, outputs and ownership of each call, including the batch data C# keeps for analysis.

Compile each frozen configuration once into an immutable native plan, including the [game rules](Game-Rules.md). C# schedules batches of complete shoes on background workers and passes the shared plan handle, a distinct random stream and an output buffer to each call. C++ handles every per-card and per-round operation, including strategy decisions, counting, settlement and accumulation. C# merges completed results while retaining batch identities for uncertainty estimates. It owns progress, persistence, analysis and the UI.

Expose a small versioned C-compatible interface from the C++ library using `extern "C"`. Call it from C# using .NET `LibraryImport`. Use fixed-width fields and explicit buffer lengths. C# owns the exchange buffers and C++ borrows them only during the call. Catch native exceptions before returning and expose failures as status codes. See [Microsoft's native interoperability guidance](https://learn.microsoft.com/en-us/dotnet/standard/native-interop/abi-support).

Use [reusable C# workers](Application-Plan.md#worker-scheduling) and single-threaded native calls. Start with cancellation between batches. Measure cancellation latency alongside throughput when choosing batch size. In step 1, run the same scripted deal directly in C++ and through C# and compare the ledger with the hand-calculated result. Test structure sizes, offsets and a rejected configuration across the boundary.

For [multi-scenario submissions](Multi-Scenario.md), share native round execution across stop variants whose prefixes are provably identical. Compile independent plans for divergent policies. C# tracks each member’s target and sample lineage. C++ reports the execution horizon needed to replay a shared batch with lazy shuffling.

## What happens when a user edits a scenario?

The application keeps the last valid selection while validating a draft. It separates three records.

| Record | Contents | Lifetime |
|---|---|---|
| Simulation specification | Resolved rules, cut, table, count conventions, playing strategy, entry and spot policies | Frozen when the run starts |
| Simulation result | Specification, unique run ID, archive schema, engine and generator versions, seed, worker streams, actual coverage, sample sizes and grouped outcomes | Immutable once complete |
| Analysis settings | Wagers by count and depth, chip constraints, bankroll, risk target and pace | Editable, with settings and analysis version captured for comparisons |

Compare the resolved specification and required data coverage, including engine compatibility. A display name cannot establish a match. A seed identifies how to replay a sample. Two runs of the same game can have different seeds and must remain distinguishable.

1. If only analysis settings changed and the stored data supports the calculation, reuse the selected run.
2. Otherwise open the [largest eligible completed run](Application-Plan.md#selection-policy) for a live edit. Preserve explicit collection membership and saved pins. If no match exists, explain the mismatch and offer a run. Keep the old numbers attached to their original settings.
3. Offer supported approximations only by explicit choice. Label them with the source run and assumptions. Never cache them as direct simulations.

For example, changing a positive wager at +3 is an analysis edit when play is fixed. Sitting out at +3 changes the deal. Represent that choice in the participation policy so a zero in the wager editor cannot silently simulate leaving.

## One application with four internal modules

See the [C# architecture](CSharp-Architecture.md) for the proposed project references, service boundaries, ownership and migration from the desktop prototype.

| Module | Owns | Main test |
|---|---|---|
| Game engine | Shoe, dealing, legal actions, visibility, count updates, strategy decisions and settlement | A scripted shoe produces the expected decision trace and net round ledger. |
| Simulation runner | Seeded shoe streams, jobs, progress, cancellation, batching and aggregation | Replay a seed and reconcile grouped totals with the individual ledgers. |
| Analysis | Repricing, performance metrics, uncertainty, optimization and calculators | Compare results with hand calculations and direct replay. |
| Application | Edit classification, run selection, job orchestration, comparison and export | Reopen a comparison and reproduce both rows from their saved run IDs and settings. |

The desktop UI and a small test driver call the same application operations. Storage sits behind a repository interface for finding, saving and reopening results. The engine has no UI or storage dependencies. Analysis reads completed data without calling the engine. Start with one background worker and add parallel workers over independent shoes after measuring throughput.

### Saved result boundary

The runner returns the agreed aggregates for the resolved collection settings. The repository stores an immutable, versioned result that can be reopened before any analysis is selected. Analysis versions evolve independently of the archive schema and the native ABI. Each calculation reads through the result contract and validates the actual coverage, resolution and lineage it needs. A missing capability produces an explicit unavailable result for that calculation. Optional derived caches can be rebuilt from the saved runs using the corresponding analysis version. Implement the planned collection modes and analysis milestones on their existing schedule. [Application workflow](Application-Plan.md#saved-runs-and-later-analysis)

## Data-oriented C++ execution

Keep rule, strategy, count and participation definitions expressive, with compilers that validate and lower them before simulation. The immutable native plan shares read-only lookup tables, indices and policy data across workers. Mutable shoe, round, observer and collector state lives in each worker’s private execution state. Reset and reuse that state at the appropriate shoe or batch boundary.

Organize native state around the access patterns in the deal, reveal, decision and settlement loops. Keep fields together when a phase accesses them together and use separate arrays where a phase operates on one field across observers. These native layouts are private to C++ and retain the existing versioned C ABI.

### Hybrid layout baseline

| Data | Layout and access pattern |
|---|---|
| [Shoe](Shuffle.md) | Flat array of packed card bytes with cursors for preparation and draws. The engine advances one sequential deal position at a time |
| [Hands and player state](Table-Model.md) | Separate compact arrays of hand and player records. Play and participation usually read several fields from one record at a time |
| [Observer counts](Counting-System.md) | Structure of arrays indexed by observer for mutable count state. Each observer uses its own compiled counting system and receives only the exposure events visible to it |
| [Strategies](Playing-Strategy.md) and [rules](Game-Rules.md) | Flat indexed strategy tables and compact immutable rule data, shared with the compiled plan. Preserve ordered overrides and legality checks |
| [Statistical accumulators](Aggregation.md) | Array-of-structures rows for Standard counts and moments, with dense indexing and occupied-slot tracking. Keep Distribution histograms in their separate sparse pages |
| [Archive](Storage.md) | C# converts the occupied native results to independently compressed column blocks for storage and selective reads |

Separate frequently accessed fields from infrequently used details within this baseline. At plan preparation, select the layout and supporting tables needed for the resolved game and coverage. Keep play and participation state, live observer counts, frequently used strategy and rule data, and active accumulator rows on their usual access paths. Put conditional strategy entries, infrequently consulted rule details and optional statistics in separately indexed storage. Classify a field by how often the configured game reads it. An exceptional path in one plan may be routine in another.

[Hands and player records](Table-Model.md#layout-and-lifetime) retain stable indices so composition checks, split ancestry, stake provenance, original-bet liability and visibility can reach the exact state they need. Keep optional diagnostic event buffers out of batches with tracing disabled. The production sample still preserves the frozen plan inputs, versions, stream assignments, batch identity and shared execution horizon needed for deterministic replay. Use whole-round throughput and memory measurements to choose the specific field placement. This policy makes no fixed size commitment and requires no C ABI changes.

Start with compiled rules and lookup tables in a common execution path. Isolate candidate kernels and add a specialized path only when representative whole-round benchmarks justify it. Limit variants to measured cases instead of generating every combination of rules. Keep specialization internal, preserve the full user-visible configuration range, and compare exact outcomes and aggregates on identical deals with the common path.

## Proposed C++ memory layout

These worker-local types illustrate one candidate representation. The sizes below come from a temporary x64 MSVC probe and exclude rules, wagers, random generator state and audit data. Final field placement and sizes depend on the chosen plan variants and benchmark results.

| Type | Fields in order | Bytes |
|---|---|---:|
| Card | Packed rank offset, suit and blackjack value | 1 |
| Hand | 21 inline cards, then one byte each for count, low total and ace count | 24 |
| Shoe | 416 inline cards, then 16-bit active size and next draw index | 420 |

### Card identity and visibility

Pack each card as `RR SS VVVV`, most significant bits first. Store the low blackjack value (ace = 1) in bits 0–3, suit (clubs, diamonds, hearts, spades = 0–3) in bits 4–5 and the rank offset in bits 6–7. The offset is zero for ace through ten, 1 for jack, 2 for queen and 3 for king. Read value with `bits & 15` and recover rank (1–13) with `value + (bits >> 6)`. Test all 52 encodings for uniqueness and round-trip accuracy. Only expose visible cards to strategies.

Packed codes are sparse. Expand configured count tags to 256 entries once per strategy for direct indexing. Validate codes at input boundaries. Omit source deck IDs. Confirm N copies of each face in an N-deck shoe before and after shuffling and consume each position once.

### Hands and scoring

Only the first `count` slots are live. Keep the cards in deal order for composition rules and splitting. Add each card once to the low total with aces worth one. A hand is soft when it has an ace and the low total is at most 11. Add ten exactly once for a soft hand. The scorer can evaluate arbitrary fixtures. The round controller enforces legal draws.

Before a legal hit the low total is at most 20, and each card contributes at least one. Reserving 21 slots therefore covers the next card even if it busts. Check capacity before writes and reject unsupported fixtures. Reset only the three counters. On a split, rebuild two one-card hands from the original cards without exposing either again. Keep split origin, action status and stakes in separate round state. A two-card 21 qualifies as a natural only if its origin and rules allow it.

### Shoe lifecycle

See [random numbers and shuffling](Shuffle.md) for the proposed PCG32 stream mapping, partial Fisher–Yates preparation and benchmark results. Keep the preparation boundary separate from the draw index.

Initialize one copy of every face per deck. Prepare cards from the active pool using the batch's seeded stream. Scripted fixtures supply the order directly. Draw by advancing the logical index after checking for exhaustion and preparing more cards if needed. Treat consumed cards as history. The round controller tracks current locations and visibility, including burns and the discard tray. Drawing alone never changes the count.

For cut-card games check `size - next <= cut` only before the round. At 79 remaining with 78 cut off, finish the entire round even after crossing the cut. At 78 shuffle first. Fixed-round games use a separate round counter. Unexpected exhaustion fails the run explicitly.

Benchmark packed cards against dense face IDs with a value table and two separate bytes for face and value. Compare rounds per second with identical deals and check that ledgers match.

## Counting system

Use the [Level 1 counting model](Counting-System.md) for user-defined tags and conversion policies. Compile the frozen definition once per resolved simulation specification. Share the resulting read-only tables across workers and keep a separate running state per observer.

## Playing strategy

Compile the [playing strategy](Playing-Strategy.md) against the resolved rules and counting system. Keep legal actions in the round engine. The strategy returns a decision without dealing, exposing cards or moving stakes. The round engine checks and executes that action once.

## Table and hand ownership

The [table model](Table-Model.md) separates player identity and observer state from seat order, original wager slots and split hands. Preserve each player's X and Y spot identities through settlement. See the [scripted fixture](tests/table_fixture.cpp) for deal order and resplit checks.

## Inside a round

See [round execution and settlement](Round-Execution.md) for phase order, dealer liability, ledger arithmetic and the proposed scripted trace interface.

1. Check the cut before starting the round. Freeze all observers' pre-bet snapshots and resolve [participation](Participation.md) simultaneously. Apply any table-wide shuffle before locking the active seat order.
2. Deal from a scripted or shuffled shoe. Only exposure events update each observer's count. Give strategies a view of visible information and legal actions. Keep the actual shoe and hidden cards private to the engine.
3. Take separate snapshots at insurance and play decisions. Track original, split, doubled and insurance stakes through settlement.
4. Emit one round result containing net returns per original spot in units of its initial bet. Attach split outcomes to their originating spot. Keep watched, played and idle opportunities distinct.

The same engine supports an optional detailed trace for debugging. Production runs aggregate as they go so storage need not grow by one record per round.

## What must survive aggregation?

See [statistical aggregation](Aggregation.md) for the proposed storage layout, denominators, paired uncertainty and limitations on queries after simulation.

Collect [statistics per selected player](Table-Model.md#statistics-by-player). Keep all players in the deal. Share table and batch identities across their results. Apply the grouping and spot formulas below separately to each recorded player.

Group by pre-bet count, depth and spot configuration within independent batches of complete shoes. Retain opportunity and hand counts, sums of unit returns and sums of squared returns. For two spots also retain the sum of products of their returns.

For unit returns x and y and wagers a and b, round profit is ax + by. Its square is a²x² + 2abxy + b²y². The shared dealer makes the middle term important. Without it, a saved run could reproduce expected profit while misreporting volatility.

Keep batch identities across buckets so a new ramp can be applied to each batch before estimating uncertainty. Preserve shared sample identities across related cut points. C# converts native rows to archived columns and holds the active selection in memory for analysis. Verify reconstruction and benchmark block sizes at realistic bucket counts. Treat missing detail as a coverage limit. See the [storage design](Storage.md).

## Vertical integration milestones

The [implementation plan](Implementation-Plan.md) gives the ten phases in build order and their exit checks. The milestones below track the worked six-deck scenario across those phases.

| Step | Deliverable and exit check | Requirements in focus |
|---|---|---|
| 1 | Trace a scripted heads-up round through settlement. Test cut boundaries, a hidden hole card, a natural, a split followed by a double and a surrender. | GAME-04, GAME-11–12, RULE-07–08, RULE-11, RULE-19, QA-01 |
| 2 | Run the six-deck fixture with Hi-Lo and a versioned basic strategy. Reproduce a seeded sample and check visible counts at each decision. | COUNT-04, COUNT-15, PLAY-03, PLAY-15, SIM-06 |
| 3 | Aggregate one-spot results. Change the +3 wager from $50 to $75 and match direct replay for profit and variance. Check batch uncertainty separately. | SIM-08, SIM-11, BET-09, STAT-09 |
| 4 | Save and compare two ramps in a minimal workspace. Change the cut from 78 to 77, then enable a second spot at +3. Select or run matching data for each. Export, reopen and reconcile. | FLOW-05, FLOW-08, SEAT-01, SIM-09–10, REPORT-09 |
| 5 | Expand rules, count systems, strategy editing and entry policies. Benchmark parallel jobs, cancellation, archive size and large counters before generating the preset library. | GAME, RULE, COUNT, PLAY, SEAT, SIM, LIB, QA-05 |
| 6 | Complete optimization, risk models, calculators, reporting and desktop workflows. Validate each against independent examples and document model assumptions. | BET, STAT, CALC, REPORT, FLOW, QA |

Track requirement IDs and evidence with tests from step 1. Follow the [validation plan](Validation.md) for scripted shoes, property checks, independent calculations, statistical checks and cross-language regressions. Keep standalone reference verification open until supported by evidence. Companion features remain separate from standalone completion.

## Decisions for later phases

- For phases 3 and 4, specify the fixture's dealer peek, split limits, true-count rounding and strategy table before their production walkthroughs. Save each choice alongside its tests.
- For phase 9, specify the full 1–12 fixture ramp and save it alongside the analysis tests.
- For phase 10, verify the Avalonia prototype on Windows, Linux and macOS before selecting the final grid and chart controls.
