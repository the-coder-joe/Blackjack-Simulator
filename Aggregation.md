# Statistical aggregation

Logical collection design for SIM-02 and SIM-08–11. The collector produces reusable data before any analysis runs. Repricing and uncertainty sections describe consumers for BET-08–09 and STAT-01–09. See the [producer contract](Data-Contracts.md#what-survives-the-call), [ledger](Round-Execution.md), [storage](Storage.md) and [sample selection](Application-Plan.md).

## Native collector

Construct one [Collector](src/Blackjack.Native/aggregation.hpp) per worker. It compiles the table and coverage, then observes decisions and settled rounds with tracing off. Each call produces a separate result for a whole-shoe batch. The caller supplies the group and batch IDs and assigns a distinct logical stream to each independent batch. Reusing an identity replays that batch. The future runner owns duplicate detection and group assembly.

```cpp
#include "aggregation.hpp"

bj::TableConfig table;
table.rules.late_upcards = 0x7fe;
table.rules.insurance = bj::Insurance::all;
bj::Coverage focal;
focal.signal = bj::CountSignal::raw;
focal.steps = 2; // Half steps, so +3 maps to 6.
focal.flags = bj::higher | bj::signs | bj::actions | bj::distribution;
bj::Collector worker(table, {{focal}, 100});
auto result = worker.run({.seed = 42, .stream = 54, .batch = 0, .group = 0, .shoes = 100});
```

An empty coverage list selects Standard for the focal player. The default uses the observer’s rounded true count, running count for an RC-only system, or no count for a non-counter. Raw TC and RC use the requested quantization and rounding. Keys at the specified minimum and maximum explicitly include their outer tails. A ramp that changes inside a tail requires finer coverage. Depth keys are lower boundaries measured in cards dealt. Histogram grouping combines adjacent base bins from the minimum count key and depth zero.

Each player’s occupied rows sort by activity, signed key and depth. The moment columns follow the [v2 order](Data-Contracts.md#v2-exact-output). Read `moments[i].at(row)` for a signed pair of limbs regardless of the compiled width. Each column identifies its exponents and carries a denominator implied by the batch tick scale. Action counters include executed decisions, with accepted offers counted as insurance purchases or early surrenders. Forced stops and declines add no action. Scripted results carry a diagnostic marker.

`info()` reports per-player widths, dense slots and estimated payload bytes. The default 128 MiB collection budget covers dense tallies, occupied indices, enabled columns, depth lookup and histogram pages and directories. Players requesting histograms share the remaining budget equally. `bytes()` includes retained sparse allocations. Fixed object metadata, allocator overhead, simulation state and caller-owned result buffers are outside this payload budget. A failed batch returns no rows. The next call resets touched slots and reuses retained pages. See [verification and timings](Validation.md#optimized-benchmarks).

## Collection modes per player

Use editable presets. Start the focal player on Standard. Other players can opt in independently. Turning collection off never changes play, participation, observer updates or random streams. Resolve and freeze each player's concrete coverage separately from the game definition and any prospective analysis. Record its signal, quantization, rounding, count and depth bands, activities, moment widths, collection flags and optional histogram mapping. The collector can publish all enabled outputs with no wagers or analysis methods configured.

| Preset | Initial selection | Adjustable options |
|---|---|---|
| Standard | Counts, five return moments and independent group identities | Count granularity and depth bands within supported coverage |
| Extended | Standard plus orders three and four, equal-unit outcome signs and action counters | Toggle each additional family independently |
| Distribution | Standard plus exact frequencies of (x,y) in integer settlement ticks | Histogram count and depth grouping, optional action counters. Derive higher moments and signs from the histogram when resolution permits |

Show a customized preset as modified. Use the actual selected data for matching. Distribution without action counters cannot recover split decisions from final returns. Sequential storage is deferred. Diagnostic traces remain a separate replay operation.

Only played buckets need extras. For Extended, store all mixed sums of x^(d−j)y^j for orders d = 3,4 and j = 0…d. This adds nine terms for two spots. Price each order with the binomial expansion using both wagers. For a single spot store x powers only. Sign counters classify x+y under equal unit bets. A zero-net round may include offsetting wins and losses. Separate counters track executed hit, stand, double, split, surrender and insurance purchase events. Report frequencies only with a defined denominator.

Distribution groups by player, statistical group, played activity, configured pre-bet count and depth bands. Store exact signed (x,y) tick pairs plus multiplicities. For one spot y is zero. Price each pair using exact wager increments, combine identical monetary returns, then classify signs. Never join independent marginal histograms. Default to matching Standard resolution. Coarser histogram bands save space but cannot answer a distribution query if wagers vary inside a band. Standard metrics can still use finer buckets. Show unavailable results explicitly. Histograms preserve no ordering or cross-player dependence.

Select collectors during compilation. Keep optional data separate from standard rows. Check integer products for overflow before multiplying, especially fourth powers. Budget memory by player and worker and show the estimated size before submission. If sparse collection exceeds the supported budget, fail visibly without silently dropping outcomes or changing resolution.

[Collection fixture](tests/collection_fixture.cpp) compares full repriced histograms and mixed moments to individual replay over 144 wager pairs in one synthetic played bucket. Zero-net rounds change from four to one when only X doubles. This verifies the arithmetic, not the production collector, UI or archive.

## What is one observation?

Finalize the dealer cycle once. For each recorded player, combine all splits, doubles and insurance into x and y, each net of stake and in units of its own initial spot. Set y to zero for one spot. Store one observation per player per dealer cycle, plus residual search opportunities. A player with two spots has two original hands but shares one dealer cycle. Never sum dealer rounds across players.

Key each occupied bucket by run and batch, player index, optional signed pre-bet count key, depth before the round and activity. Save the signal, rounding and resolution by player. Store unavailable counts separately from measured zero. Group activities 3 and 4 only by player and batch. Treat missing rows as no observations only inside declared coverage. Include extreme counts in totals. Distinguish absent coverage from an empty bin. Keep the exact tick scale, moment exponents and width for each moment column, even when every covered observation in that column is zero.

| Activity | Contribution |
|---|---|
| 0 watched | Dealer cycle and observed count, zero return |
| 1 played X | One original hand, x return |
| 2 played X and Y | Two original hands, joint return |
| 3 missed while away | Dealer cycle without observation, zero return |
| 4 residual search | Extra idle opportunity, no dealer cycle |

For each player, activities 0–3 sum to dealer rounds, 0–4 to opportunities, 1–2 to played rounds and 3–4 to idle time. Original hands = n1 + 2n2. Count additional split hands separately. Report the denominator in every metric.

## Accumulate and reprice

Settle each original spot in exact signed integer ticks at the checked plan scale. Combine splits, doubles and insurance before forming a product. Keep n, original and additional split counts plus Σx, Σy, Σx², Σy² and Σxy. Select exact 64- or 128-bit integer accumulation at plan preparation for each requested moment, including all enabled mixed and higher moments. Widen operands before multiplication when the plan selects a wider representation. Keep overflow checks on runtime operations and fail the batch if a check fails.

- Derive an absolute settlement bound for each spot in ticks from its resolved rules. Include maximum split and double exposure, insurance, liability, bonuses and any intermediate exposure or payout product required by the settlement path.
- Multiply the maximum shoes per native call by a conservative dealer-round bound per shoe. Every completed dealer round consumes at least one card, so the number of cards in the shoe bounds the number of rounds. Apply a tighter fixed-round cap where one is configured. Allow every dealer round in the batch to land in a single bucket. Check separately bounded counters for original and split hands, action events, missed deals and residual search. Residual search adds opportunities independently of dealt rounds and its bound must include the maximum applicable delay per shoe and player.
- For each requested moment x^a y^b, use the absolute spot bounds raised to the respective exponents, then multiply by the bucket observation bound to bound the sum. Check power and product intermediates as well as the final bound using checked or capped arithmetic. Account for signed mixed products without assuming cancellation. Select the narrowest supported width that covers the entire path. Reject configurations requiring more than 128 bits or otherwise unsupported arithmetic before dispatch. The 128-bit path needs a supported implementation on each target and cannot assume MSVC provides `__int128`.

Keep the integer moments and their scale together in the [v2 output](Data-Contracts.md#v2-exact-output), archive and managed aggregation. The moment for x^a y^b uses scale `s^(a+b)`. Save unsigned event frequencies and hand and opportunity counts as typed counters, with coverage indicating whether a counter was collected. Collector output always keeps its data schema version independent of any later analysis version.

For each bucket with a constant wager per spot a and b, C# computes the following from the exported moments.

~~~text
P = a Σx + b Σy
Q = a² Σx² + 2ab Σxy + b² Σy²
I = n (a + b)
~~~

Use zero for inactive spots. Add P, Q and I across included rows before computing rates. C# merges integer moments and counters with checked arithmetic. Start with the natural width, promote from `long` to `Int128` as needed, then to `BigInteger` when a managed sum or product exceeds `Int128` capacity. Keep wager-weighted numerators exact with integer amounts in a common decimal quantum and carry the denominators from wager and settlement scales. When combining compatible data with differing scales, rescale to a common exact basis before summing or require compatible scales.

With denominator N opportunities, mean = P/N and empirical population variance = Q/N − (P/N)². Form ratios at the derived-statistics stage. Compute cancellation-sensitive differences from exact numerators and denominators where available, then apply the documented numeric algorithm for operations such as square roots and risk models. For played-round metrics restrict N accordingly. Initial bet advantage = P/I. Empty denominators are unavailable. Report the population convention separately from an unbiased sample estimate. Legacy floating-point data needs stable reductions, finite checks and a documented tolerance for rounding-sized negative variance. Preserve batch-level moments for all revaluations. The UI and exports format derived figures and carry the archived precision in sample provenance.

The five moments support fixed-policy linear bets that are constant inside each bucket. Reject a ramp that splits a stored bucket. A changed payout, strategy, occupancy or bankroll-dependent decision can change the simulated process. Exact drawdowns, arbitrary threshold win frequencies, round order and cross-player same-round covariance cannot be recovered from these sums. Capture additional breakdowns or replay when needed. For a percentage of profitable rounds under arbitrary two-spot bets, even a win counter for the original ramp is insufficient.

## Uncertainty and comparisons

Round SD describes the empirical spread of round outcomes. Standard error describes uncertainty in an estimate. Keep complete shoes together in independent statistical groups. The unit of scheduling may be smaller. Freeze the grouping before looking at outcomes. Never split a shoe, merge duplicate streams or assume disjoint samples solely from file names. Use comparable groups of equal shoe counts for the first implementation.

For a metric such as profit per opportunity, compute the point estimate from pooled sums. Recompute it omitting each of B groups in turn, including recomputing the denominator. For leave-one-out estimates t_i with mean m, the delete-group jackknife SE is sqrt((B−1)/B × Σ(t_i−m)²). For paired comparisons omit the same group on both sides and compute each difference before estimating SE. Identical ramps on identical data have exactly zero difference uncertainty. Do not treat the two samples as independent. Different players on one table can have different denominators. Preserve shared sample IDs across cuts and runs.

Mark uncertainty unavailable for insufficient independent groups, undefined replicates, unresolved overlap, or unsupported group designs. Do not force unequal pooled runs or partially overlapping collections into a simple paired calculation. Validate actual interval coverage on independent experiments before release. For long horizons with shoe dependence, multiplying single-round variance by time is an independence assumption. Label that model separately from batch uncertainty.

## Memory and throughput

- Use dense direct indexing in C++ for Standard, including the Standard component of the other presets. At compile time derive depth-to-band mappings, player offsets, signed count range offsets and checked strides. Append an index to the occupied list on first use. Export the occupied rows in deterministic key order and reset those slots before reusing the worker scratch for another batch. Treat missing counts, watched and idle categories according to their existing key rules. Reject unsupported dimensions explicitly if exact coverage cannot fit the budget.
- Use sparse paged storage for Distribution's joint histogram. Allocate pages on demand for reached regions of the histogram key space, preserve exact signed tick pairs and multiplicities, and export only occupied entries. Keep page allocation and scratch worker-local and reclaim or reset used pages between batches. Bound page growth and include retained scratch in the configured worker memory budget. Report exhaustion explicitly without clamping, dropping entries or coarsening coverage. Extended's private layout remains open.
- Keep worker writes local. Avoid per-round locks and managed calls. Omit unused moments in private one-spot storage, expanding to the uniform output format on export. A six-deck example with 234 possible pre-cut depths, 81 displayed half-step keys and three observed activities has 56,862 candidate rows, using about 222 KiB for an occupied list of 32-bit indices at full occupancy. V2 sizes also depend on the enabled columns and selected widths. Measure dense occupancy, touched-slot reset cost, sparse page usage and peak worker memory.
- Keep dispatch batches separate from archived statistical groups. Record their mapping and stream lineage. Retaining a full sparse cube for every small scheduling batch can dominate storage. Choose group count and depth coverage after measuring compressed size and SE stability. Never collapse across a requested wager boundary.
- For interactive edits cache scenario-wide sums by editable wager cell and retain per-group contributions. A wager change updates only affected contributions to P, Q and I. Rebuild periodically and compare to a full reduction to detect numerical drift.

## Application ↔ simulator

C# passes per-player coverage and the maximum shoes per call at compilation. C++ reports selected widths and preparation diagnostics. The runner dispatches whole-shoe batches within the compiled cap. C++ returns v2 base rows, exact moment buffers, totals and status. The application owns group membership, lineage checks, repricing, units and uncertainty. Joint outcome histograms and additional breakdowns require explicit coverage.

Before saving, reconcile activity counts with the actual dealer rounds and opportunities, and reconcile collected histogram frequencies with the played observations in the associated groups. Preserve each batch’s relationship to its statistical group and source shoe ranges, including overlap between related cuts. Subsequent analysis declares the coverage it needs and consumes the same immutable sample when supported. The readiness of a consumer does not affect whether the result can be published.

Dense Standard slots, occupied indices, sparse Distribution pages and worker scratch are private to C++. These layouts use the existing planned output ABI and coverage semantics. Verify a short-buffer retry, repeated batches on one worker and equivalent batches on different workers return the same occupied rows and exact counts.

Use 64-bit counts at the native boundary. Verify both v2 widths and sign reconstruction against an exact tick oracle, including near width-selection thresholds and cases that widen beyond `Int128` on the managed side. Legacy v1 rows carry normalized binary64 moments. For example, a net payout of 6:5 has an exact tick representation, while its normalized value of 1.2 and its square of 1.44 both require binary64 rounding. Conversion from a v1 row cannot recover the exact tick sums. Retry insufficient buffers with identical batch identity. Reject duplicate batches, malformed counts and nonfinite legacy values.

## Evidence

[Aggregation fixture](tests/aggregation_fixture.cpp) checks 91 ramps against direct replay on two players and three synthetic groups with unequal opportunity counts. Includes half-count keys, depth-dependent wagers, joint gains and losses, offsetting spots, idle time, a split return, natural, double, surrender and a counter above 2³². Inputs are fabricated bucket observations. Three groups demonstrate mechanics only. The fixture is neither a statistical validation of interval coverage nor a production accumulator benchmark.
