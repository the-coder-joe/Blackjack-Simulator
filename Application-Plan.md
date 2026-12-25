# Blackjack application layer

Application decisions and remaining proposals · [Architecture](Architecture.md) · [Contracts](Data-Contracts.md) · [Desktop](UI-Plan.md) · [Requirements](Blackjack-Requirements.md)

The first question for `Blackjack.Application` is **which sample, if any, can answer this draft?** A player comparing two bet ramps should be able to isolate the effect of changing the bets. Quietly switching to a larger simulation halfway through would mix that effect with random variation between samples.

## Where state lives

The [C# architecture](CSharp-Architecture.md) maps these responsibilities to projects, service interfaces, lifetimes and integration tests.

| Owner | Responsibility |
|---|---|
| Desktop view model | Keep unfinished text, the current revision, selected sample and last accepted display. Decide whether a reply is still current. |
| Application | Resolve definitions, validate the request, select eligible data, call analysis and assemble one immutable reply. Manage job lifetimes and saved comparisons independently of the editor. |
| Repository | Find completed run summaries, load immutable results by ID and publish completed results atomically. Store versioned definitions, preferences and comparisons. |
| Analysis | Declare the data needed for each calculation and compute values from the selected aggregates. Explain undefined metrics. |
| Runner | Compile the frozen game, schedule complete-shoe batches, report progress and return reconciled results or a failure. |

Keep application contracts in `Blackjack.Contracts`. Keep preparation and evaluation independent of any global “current game”. Two editors can evaluate the same sample with different ramps. A job continues when either editor closes while the application is running.

The existing performance prototype constructs `PrototypeAnalysis` in the window. Leave that benchmark available. For the connected path, supply the application interfaces at desktop startup and exercise the same operations from a headless test driver.

## Resolve every player before matching

The [table model](Table-Model.md) gives **every player** one primary spot X and an optional reserved Y. The focal player is the default selection. Changing focus alone never changes play or requires a new sample. Preserve player identity when seats move, but compare physical deal order, ownership and X/Y assignments when matching runs.

1. Expand [rules](Game-Rules.md) and deck overrides. Resolve each player's [strategy](Playing-Strategy.md), optional [count](Counting-System.md) and [participation](Participation.md), including strategies for players with collection disabled. Check signal conventions, reachable actions, occupied positions and depth bands. Bind both spots to the same player's strategy and observer. Players using identical definitions still have independent observation histories.
2. Preview simultaneous decisions from one pre-bet snapshot, after the stop check. Each player can watch, enter, play one or two spots, leave, return or abandon observation. Validate second-spot gates against reserved seats. Explain blocked exits, cooldowns and shuffle requests. A permitted forced shuffle affects everyone. Flag an empty opening as an error. A later empty table ends the shoe. Keep timing and tie rules versioned with the [participation design](Participation.md#one-simultaneous-decision-before-each-round).
3. Leave dealing, visibility, legality and settlement to [round execution](Round-Execution.md). For a player comparison, request diagnostic replay. Distinguish actual turns from same-event previews, respect private cards and never advance the deal for a preview. Ordinary financial analysis reads saved aggregates.

**Acceptance case.** Bob activates Y at +3 while Alice watches. Both see eligible exposures once. Recording only Alice leaves Bob's actions unchanged. Changing Bob's threshold to +4 requires a compatible game. Changing the player shown in Summary only checks coverage. Reconcile each player's dealer rounds as played + watched + missed. Idle time is missed rounds plus residual search. A ten-round search overlapping two missed deals adds eight residual opportunities to that player alone.

## Saved runs and later analysis

**Decision:** A simulation can run and save a reusable result before the user chooses a wager ramp, metric or report. Save the frozen specification, the actual per-player coverage and resolution, grouped aggregates, and the sample lineage required by the result contract. Keep the collection choices at submission. Choose the analyses and their settings whenever the run is opened. [Simulation storage](Storage.md) · [Aggregation](Aggregation.md)

Each versioned analysis declares its coverage and compatibility requirements. Check them against the saved result before computing a metric, including for runs created before that analysis existed. Return supported metrics from the selected run and identify the missing detail for each unavailable metric. For example, a run with whole-count buckets cannot price a ramp that changes within one of those buckets, and a run with Standard moments alone cannot give the fraction of profitable rounds under a two-spot ramp. An ordered drawdown query requires outcomes in sequence. Offer an eligible saved run or an explicit rerun when supported. Require explicit acceptance of any supported approximation and record its assumptions and source.

The archive schema version describes the saved data. The analysis version identifies the calculation and its conventions. Record run IDs, settings and analysis version in saved comparisons. A calculation can evolve independently of archived runs as long as its requirements are satisfied. Derived results may be cached by run selection, settings and analysis version. The saved run remains the source for recomputation. Keep the existing analysis milestones and add new calculations when their workflows are defined.

## Which players have saved statistics?

**Decision:** Configure collection per player. Keep three choices separate.

| Choice | Effect |
|---|---|
| Who plays and how | Freeze all player bindings, participation policies and physical seat order. Changing another player's play can change the cards everyone receives. |
| Whose statistics to save | Select at least one player. Start the focal player on Standard. Expand each editable [Standard, Extended or Distribution preset](Aggregation.md#collection-modes-per-player) into features and resolutions. Preview memory, archive size and limits on later queries. |
| Whose results to display | Select a covered player and apply their own wagers, bankroll, risk settings and pace. Default to the focal player if covered, otherwise the first recorded player in deal order. Preserve the player ID in pins, exports and restored selections. Non-counters use an unconditional wager per depth and active spot. |

For example, run A records Alice and Bob. Run B records only Alice at the same table. Either can answer Alice's wager edit. Only A can answer Bob's. A+B can answer Alice's if the samples are independent. For Bob, explain that B lacks coverage and offer A separately. Never silently shrink the selected sample. Match players by resolved ownership and seat bindings across runs, ignoring cosmetic names.

When no run covers Bob, offer a new run with Bob selected. A replay of the same shoes shares the original sample lineage. Never pool the duplicate observations. For comparisons within a run, pair results by statistical group and label shared shoes. A difference between players at different seats reflects both the seats and the strategies.

## Individual and combined samples

**Decision:** Support both a single completed run and a collection of compatible runs analyzed together. Each run stays independently usable. A collection references the originals, so combining 100 million, 500 million and 2 billion rounds gives access to 2.6 billion rounds without copying their buckets.

**Proposed workflow:** Select runs in the library, preview eligibility and totals, then choose **Combine**. To extend A, run more shoes as B and offer **Combine A + B** on completion. Keep A selected until the user accepts. Save the exact membership in each pin. Adding C later creates a new selection and leaves earlier comparisons unchanged.

### When can we combine runs?

- Check every member against the same resolved game, compatible engine and aggregation conventions, and requested coverage. Finer buckets may roll up exactly. If one member lacks the requested detail, identify it and offer a narrower view or an explicit change of membership. Never silently drop a member.
- Check independence across members using recorded sample groups and [batch stream assignments](Shuffle.md#replay-contract). Reject duplicate IDs, shared sample groups, replayed streams and overlapping prefixes, including reimports under new IDs. Different run IDs or seeds alone cannot establish independence. If lineage is insufficient, keep runs available separately. Define the accepted stream allocation rules before enabling pooling.
- Preserve each dispatch batch under (run ID, batch ID) and its mapping to independent statistical groups of whole shoes. Merge in stable order. Add counts, sums, squares and cross products before computing metrics. Use [grouped uncertainty](Aggregation.md) with matching omissions on paired samples. Mark A versus A+B as partially shared. If overlap or unequal groups prevent a supported error estimate, keep valid point estimates and explain the missing uncertainty.

For example, if A earned $10 over 10 rounds and B earned $0 over 90 rounds, the combined mean is $10 / 100 = $0.10 per round. Averaging the two displayed rates would give $0.50. Use this as a test alongside duplicate imports, a shorter replay of A, conflicting cut points and reopening A+B after C completes.

## One matching procedure

1. **Resolve the scenario.** Expand versioned references, overrides and defaults. Normalize equivalent inputs, including 1.5 decks cut off and 78 cards remaining. Compare effective values structurally. Preserve source references for display. Reject unresolved versions with a field path.
2. **Determine required detail.** Preparation accepts a coverage request without wagers. Evaluation also validates settings and derives the detail needed by the ramp, view and calculations. A half-count wager boundary can require half-count data even when the chart shows whole counts.
3. **Check eligibility.** Require a completed, readable sample with compatible game semantics, player and wager coverage. Every used bucket must map unambiguously to the requested groups and wagers. A whole-count bin straddling two requested wagers cannot be priced exactly. Check optional calculations separately, including histogram boundaries, action counters, precision and independent statistical groups. An empty covered bin has no measured edge.
4. **Choose a sample** using the table below. Check the selected run first on ordinary edits. Search summary metadata only when needed. Load aggregates only for the chosen run. Recheck the loaded result before analysis.
5. **Answer once.** Return the revision and the [contract outcome](Data-Contracts.md#evaluate-an-edit). Keep data access failures distinct from a successful search with zero matches. Offer retry for a failed read. Never infer that a new simulation is needed from an I/O error.

### Selection policy

**Decision.** Keep a compatible selection. When a live edit needs another sample, automatically open the largest eligible saved run. Filter by game, player and required coverage before ranking. Allow manual override. Combining runs and starting simulations always require explicit action.

| Situation | Application response |
|---|---|
| Preparing a scenario | List all eligible samples with dates, sizes and IDs. Always include a frozen proposal for a fresh sample. |
| Selected run or collection qualifies | Reprice the exact selection, even if a larger or newer sample has appeared. |
| Only an optional metric lacks coverage | Return `Ready` with supported results and an unavailable reason for that metric. Offer alternatives without switching the sample. |
| Explicit collection fails validation | Explain the affected members. Require a new selection or corrected request before changing membership. |
| Selected run absent or incompatible, one or more eligible alternatives | Return `Ready(OpenedMatch, display)` for the largest eligible run. Show its identity and size with the results. A manual choice becomes the current selection. |
| No eligible run | Return `Missing` with specific differences and a proposal where supported. Only offer estimates backed by a defined method. |

Rank by actual completed dealer rounds, counted once per table. For equal sizes, prefer the latest UTC completion, then the smallest canonical run ID in ordinal order. These tie-breaks are proposed defaults. Use the same order in preparation. Ranking never changes an explicit collection's membership.

**Acceptance check.** At 77 cards remaining, A and B have 100 million and 2 billion rounds of Standard coverage, and C has 500 million with Distribution. Switching from 78 to 77 for Standard repricing opens B. A request requiring an exact histogram selects C when finding a new match. Manually selecting A and editing a covered wager keeps A. Reverse catalog order and verify identical choices, zero pooling and zero job submissions.

For a saved pin, reopen every referenced run and the exact analysis version. If any are unavailable, identify the affected row and keep the other rows usable. Automatic matching applies only to live edits. On startup restore the last valid selection and preferences when possible. If that sample is gone, explain the loss and offer available replacements with their actual conditions.

## Named workspaces

**Decision.** Save a study under a name and reopen it later. For example, save “Six-deck baseline” with two ramps, then use **Save as** to explore a different spread without modifying the baseline.

**Proposed first version.** Keep named snapshots locally. **Save workspace** creates or updates the current workspace by ID. **Save as** creates an independent copy with a new ID. **Open workspace** restores a saved snapshot. Editing the open copy leaves the last explicit save intact until the next save. Preserve the previous snapshot if a write fails.

| Save in the workspace | Restore on open |
|---|---|
| Open scenarios, versioned definitions and run options | Restore the game and editable settings, including scenarios with no result yet. Never start a job on open. |
| Selected run IDs or exact collection membership, player, depth and view | Resolve the original samples. Identify missing archives by run ID and offer to locate them. Never silently substitute a newer match. |
| Custom and frozen wagers, constraints, bankroll, risk, pace and method versions | Recompute from saved data when supported. Explain missing methods or coverage. Keep any unfinished edits separate from the inputs behind displayed numbers. |
| Comparison rows, pins, baseline, accepted estimates and assumptions | Preserve row order and shared sample identity. Keep unaffected rows usable if a dependency is unavailable. |

Use the [workspace contract](Data-Contracts.md#named-workspaces). Reference immutable archives by ID so several workspaces can use a large simulation without duplicating it. Keep snapshots independent of the rebuildable archive index and any automatic session recovery. Removing a workspace leaves the underlying simulations intact.

**Acceptance check.** Save two ramps referencing A, then save a copy and edit its +3 wager. Register a larger eligible B. Reopen the original and confirm both rows still use A and the original wagers. Remove A from the test catalog and verify the missing reference is visible. Reimport A and reproduce both rows without a native call.

### Automatic session recovery

Keep a recovery copy of open scenarios, unfinished edits, unpinned comparisons and the active view independently of named saves. Restore the latest session on startup, identify recovered changes and offer the last explicit save when available. Preserve invalid editor text separately from the settings behind the last valid result. Follow the [write and recovery rules](CSharp-Architecture.md#failures-and-recovery). Explicit discard removes the corresponding unsaved changes. Recovery never restarts a simulation.

## Static wager ramps

Keep an editable custom wager, an exact optimal value in base units, and a playable optimized chip wager for each count band, dealt-depth band and reachable spot. An explicit freeze fixes a chip-aligned money value for that optimized cell across recalculation. Show its lock and preserve it in saved settings. Editing an ordinary custom cell leaves the optimizer inputs unchanged. Fill down copies across selected custom cells and preserves frozen values. Support both shortcuts in [BET-07](Blackjack-Requirements.md#bet).

Require positive, chip-aligned playable wagers. Intersect the table minimum and maximum per spot, each spot’s overrides, any forced minimum and the money bounds implied by the base unit and selected spread. For a 1–12 spread with a $10 base, governing spread bounds are $10 through $120 per active spot. A 1–1 spread fixes the wager at one base unit. A separate combined initial exposure limit applies to the sum of active spot wagers, before doubles, splits, insurance or other supplemental stakes. Show this sum for the one- and two-spot cells the policy can reach. Apply constraints against every applicable count and depth cell, including a check for a frozen value or table bound that admits no legal chip wager.

Propose **Nondecreasing wagers** as the default optimizer setting for an easy-to-follow ramp. Allow users to switch it off. Apply it by increasing count, within one depth band and spot at a time. Offer an independent optional maximum money increase between adjacent count bands in those same sequences. Keep the practical optimal ramp distinct from an unrestricted-by-shape DI benchmark. That benchmark uses the same spread and applicable table and exposure bounds while omitting shape and freeze constraints. Label the benchmark’s objective and constraint scope explicitly.

Propose nearest chip, round down, round up and **Constrained rational** as distinct chip methods. Give nearest a deterministic tie rule. For the first three, check the resulting chip ramp against every hard limit and freeze. The constrained rational option jointly chooses legal chip wagers under the selected objective and constraints, including requested shape limits. Keep its solver, tie-breaking and any comparison to reference software as validation work. Recompute performance and modeled risk on the actual chip ramp and report infeasible constraints, risk targets or rounding choices with affected cells and adjustable bounds. Leave valid custom analysis and the DI benchmark available when their own inputs are valid.

Use the same saved sample for changes to any covered static ramp. Keep bankroll, target ruin, Kelly fraction and original hands per hour as analysis inputs. Combine depth-specific contributions using saved moments and statistical groups. Defer sequential bankroll-dependent betting, which needs an ordered simulation model. See [BET-01–09](Blackjack-Requirements.md#bet) and the [analysis contract](Data-Contracts.md#evaluate-an-edit).

## Multi-scenario submissions

Preview the expanded combinations and targets before submission. Freeze one specification, coverage request and target per scenario. Keep three operations distinct.

| Operation | Application behavior |
|---|---|
| Execute compatible stops together | Follow [multi-scenario execution](Multi-Scenario.md). Share only proven identical prefixes of the same stop kind. Run the deepest active member, project the requested coverage and finalize each member's search time at its own boundary. Divergent games use separate plans and disjoint streams. |
| Compare related results | Keep a separate immutable result per scenario. Preserve shared shoe ranges, statistical groups and actual execution horizons, including for the shallow member. Reopen a saved cut directly. Diagnostic replay needs the original group schedule because lazy shuffling affects later shoes. |
| Combine independent runs | Require the same effective game including stop, compatible coverage and independent lineage. Different cuts from a shared execution remain separate results. |

## Job ownership and publication

Validate the reviewed specification, coverage and run options at submission. Resolve an omitted seed once. Keep the job ID separate from the eventual run ID. A repeated click while submission is pending must not start another job.

The application owns [job states](Data-Contracts.md#run-only-after-explicit-submission). Give each scenario its own job ID and publish it independently as soon as it reaches its target. Users can analyze it while other scenarios continue. Cancelling a status poll stops only that wait. Restart creates a new job.

### Stop options

**Decision.** Offer both actions for one scenario or all unfinished scenarios in a submission. Keep completed results in either case.

| Action | Work already dispatched | Library outcome |
|---|---|---|
| **Stop and save** | Stop assigning new work. Finish outstanding batches, including identical short-buffer retries. Validate and merge in logical order up to the normal target limit. | Publish each nonempty result with its requested target, actual totals and completion reason. Show **Saved early** if below target. |
| **Cancel and discard** | Stop assigning new work. Drain native calls safely and discard all unpublished contributions for affected unfinished scenarios, including earlier batches. | No result for discarded scenarios. Keep unrelated scenarios running. |

Serialize stop requests with ordered commits per scenario. Once a target is committed, let publication finish. Otherwise the first accepted stop mode wins. Repeated requests return current status. If draining reaches the target, record normal completion. If no complete shoes were collected, report “Stopped before any shoes completed” without a run ID. An execution or validation failure never counts as an intentional early save.

An early save is an immutable result eligible for normal matching by actual size. Keep original batch ranges, statistical groups and replay horizons. When groups are too few or unequal for the supported estimator, explain why uncertainty is unavailable while retaining supported metrics. Show the early finish and actual sample size in the library, comparisons and exports.

**Acceptance check.** Start four scenarios. Open the first two as soon as they publish. At 65% and 20% progress on the others, test both actions separately. Discard leaves two runs. Save leaves four if both remaining scenarios have valid work. Verify final totals after draining, never the percentages seen at click time. Repeat with a queued job, out-of-order batches, a short buffer, a shared cut and a stop racing final publication.

Persist replay metadata with the sample, including stream assignments and batch boundaries. Check the current draft before offering automatic evaluation of a new result. A job completion alone cannot replace the display.

### Archive lifecycle

Follow [Storage](Storage.md). The SQLite catalog finds candidates. Verify the portable archive metadata before using them. Load only the requested cut, player, statistical groups and data columns from Zstd blocks. Keep active columns in a bounded cache. Preserve [v2 exact moments](Data-Contracts.md#v2-exact-output) with checked widening and retain legacy binary64 precision labels. Never treat legacy approximations as exact.

Keep buffer leases exclusive through background conversion and compression. Count queued work, pooled capacity and compression against the memory budget. Slow dispatch when necessary and fail visibly if one batch cannot fit. Stage and validate the archive, check cancellation, rename atomically on the same volume, then register its members in one SQLite transaction. Report completion only after both steps. Recover a finalized but unregistered archive idempotently. A missing or corrupt file needs repair or reimport. Rebuild a stale catalog from archive metadata without native calls.

### Worker scheduling

C# owns parallelism (SIM-03–06). Start with a fixed set of reusable background workers for the run. Each loops over available batches and makes one synchronous, single-threaded C++ call at a time. Share the immutable plan and give each active call exclusive output buffers. Use a single worker budget across scenarios. Never create a thread per shoe or batch.

Recommend a worker count from available logical processors, initially leaving one free for interactive use where possible. Allow an explicit positive override. For low priority, use dedicated background threads where thread priority is supported. Keep priority changes private to simulation workers. Report effective settings and flag unsupported priority requests. Benchmark the default and batch size against throughput, memory, UI responsiveness and cancellation latency.

Resolve Automatic batch size once per game using hardware and simulation complexity. Benchmark the sizing policy before choosing a duration target. For Manual, validate the positive shoe count before dispatch. Save requested and resolved settings together. Replay uses the saved shoe count even on different hardware. C++ receives only the actual shoe count for each call. Test that Automatic and an equivalent Manual setting produce identical results for the same seed and stream mapping.

1. Freeze the seed, shoes per batch and stream allocation before dispatch. Number batches from zero. Workers claim the next available ID as they finish. Bound outstanding work, including completed results waiting for an earlier ID, initially to twice the worker count.
2. Validate outputs and merge in ascending batch ID order. For a shoe target, shorten only the final batch to hit the exact total. For a minimum round target, retain the shortest prefix of whole batches reaching the target. Stop dispatch, drain calls and exclude later batches from results and progress. Report actual overshoot.
3. Count only merged work toward progress. Publish at most ten updates per second with throughput, elapsed time, estimated time remaining when available, active workers and CPU usage when measurable. Deliver terminal states immediately.
4. Follow the [stop options](#stop-options) for affected scenarios. On fatal error, drain affected calls and fail the affected jobs. Keep a shared plan alive until its last user and native call finish. A short buffer retry contributes once.

Test with a deliberately slow batch zero. If batches 0–2 return 90, 110 and 100 rounds and finish in order 2, 1, 0, a 190-round target must save only 0 and 1 (200 rounds). Compare to one worker, including bucket values and stream IDs. Repeat while zero is running and the others have returned. Discard saves nothing. Stop and save retains 200 rounds for that target or 300 rounds for a 500-round target.

The archive is authoritative for simulation data. Validate requested payloads on ordinary opens and the entire artifact on publication, import or interrupted publication recovery. A rebuilt catalog marks unverified payloads pending. Keep preferences, pins and workspace state separately recoverable. Archive reconstruction alone cannot restore them.

## Delivery order

Follow the [implementation plan](Implementation-Plan.md#phases). Headless tests can use an in-memory repository and recording runner early. Verify the production path in this order.

1. **Phase 7, jobs** (SIM-01–06). Exercise simultaneous scenarios, cancellation, deterministic retries and target handling through the managed adapter.
2. **Phase 8, persistence** (SIM-07, LIB). Publish without analysis, reopen offline, validate selective reads, recover after rename and handle missing archives.
3. **Phase 9, analysis and selection** (FLOW-07–09, SIM-10, BET, CALC). Cover equivalent cuts, one and multiple matches, partial coverage, zero wagers and failed reads. Assert zero submissions from preparation and evaluation. Reconcile the two-round fixture and paired comparisons.
4. **Outlook**. Verify saved-result repricing, stale replies and [responsiveness](UI-Plan.md#responsiveness-and-live-resizing). Other UI workflows require design.

Use the [validation plan](Validation.md) for cross-language, replay, grouped uncertainty and archive checks. The scenarios above are acceptance targets, not completed tests.

## Engineering follow-up

Define the version compatibility matrix, evidence required for independent streams across imports and benchmarked memory and sizing defaults. The linked feature plans own their detailed numerical and rule proposals.
