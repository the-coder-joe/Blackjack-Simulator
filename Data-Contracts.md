# Data contracts for the blackjack simulator

Logical v2 producer contract and desktop design proposals · [Application plan](Application-Plan.md) · [Storage](Storage.md) · [Requirements](Blackjack-Requirements.md)

**The UI asks what a scenario would earn. The simulator reports what happened in units of the original bet.** The C# backend connects them. For example, if a player doubles and wins at +3, C++ records a return of +2. C# can value that outcome at $100 for a $50 bet or $150 for a $75 bet. Neither dollar amount needs to reach C++.

| Boundary | Request | Reply | Lifetime |
|---|---|---|---|
| Desktop → C# analysis | `AnalysisRequest` | `AnalysisResponse` | One draft revision |
| Desktop → C# jobs | `SimulationRequest` | Job ID, then `JobStatus` on demand | Independent of the open draft |
| C# runner → C++ | Frozen game inputs and one `BatchRequest` | Status, batch totals and occupied buckets | One synchronous call on a background worker |
| C# repository → analysis | Run ID | `SimulationResult` | Immutable completed sample, reusable across edits |

The signatures below use record shorthand. Brackets mean immutable sequences, `?` means optional and `|` separates mutually exclusive cases. Use C# records and immutable nested collections for application snapshots. Only the native section describes memory layout.

## 1. What defines a game?

The desktop sends a typed proposal. Keep unfinished text, decimal separators, focus, undo and dirty flags in the view model. The backend resolves versioned references, checks cross-field constraints and freezes the effective values. A scenario can be complete before a wager is chosen.

```text
Scenario(decks, stop, rules, table)
DefinitionRef(id, version)
Stop = Cut(cardsRemaining) | FixedRounds(roundsPerShoe)
Table(focalPlayerId, players[], seats[], burnAndExposure)
Player(id, strategyRef, countRef?, participation)
Seat(position, playerId, playerSlot)
Participation(initialState, depthBands[], lastEntryDepth?, reentry, exitRestriction,
              shuffleOnExit, searchRounds)
DepthPolicy(dealtRange, enterWhen, leaveWhen, stopWatchingWhen, spotsWhenPlaying)
Spots = One | Two | SwitchToTwo(signal, comparison, threshold)

SimulationSpec(schemaVersion, decks, stop, rules, resolvedTable)
ResolvedPlayer(id, playingStrategy, countDefinition?, participation)
```

| Part of the frozen specification | Required meaning |
|---|---|
| Shoe and table | Resolve percent and deck inputs to one legal integer cut. Keep fixed rounds separate. Include every player's primary and optional secondary positions in deal order, ownership, resolved policies, burns, visibility and dealer reveal behavior. The focal ID supplies a default selection. Check the cut before starting each round. |
| Rules | Dealer soft 17, hole card, peek and liability, double restrictions and DAS, pair eligibility and split limits, RSA and ace draws, surrender timing and restrictions, insurance eligibility, net payout ratios and enabled bonus rules. Expand defaults and deck overrides before matching. |
| Count | Embed the versioned [count definition](Counting-System.md), including exact 52-face grids, IRC and offset, depth basis, estimation, conversion segments, rounding and side adjustments. Resolve the effective IRC once. |
| Play | Embed resolved hard, soft and pair cells, ordered composition exceptions, deviations, insurance tests and legal fallbacks. Preserve RC versus TC, comparison direction, exact thresholds, rule context and split origin. |
| Participation | Include play-all or watch, entry, departure, abandonment, last permitted entry depth, return delay, outcome restrictions, forced shuffle, search time and spot decisions. Evaluate using pre-bet information. Zero wagers are invalid. |

Use half-open depth ranges in **cards already dealt** before the round. This coordinate is independent of how the count estimates remaining decks. Validate ranges for gaps and overlaps. Preserve original definition IDs and versions for display and replay. Compare canonical effective contents structurally, including nested tables. A preset name or C# collection reference cannot establish equality.

## 2. Desktop and application

### Evaluate an edit

```text
SampleRef = Single(runId) | Combined(runIds[])
AnalysisRequest(revision, selectedSample?, scenario, playerId, settings, view, estimateChoice?)
AnalysisSettings(customRamp[], frozenWagers[], constraints,
                 bankrollMoney, targetRuin, kellyFraction, originalHandsPerHour,
                 optimizationMethod, roundingMethod, riskModel)
CellKey(countBand, dealtRange, spotNumber)
RampCell(cellKey, wagerMoney)
WagerConstraints(unitMoney, chipMoney, spread, tableMinimumMoney, tableMaximumMoney?,
                 forcedMinimumMoney?, spotLimits[], combinedInitialMaximumMoney?,
                 nondecreasing, adjacentIncreaseMaximumMoney?)
SpotLimit(spotNumber, minimumMoney, maximumMoney?)
RoundingMethod = NearestChip | DownChip | UpChip | ConstrainedRational
View(countResolution, depthSelection, requestedMetrics[], requestedCharts[])
EstimateChoice(sourceRunId, methodVersion, acceptedAssumptions)

AnalysisResponse(revision, outcome)
Outcome = Ready(selection, display)
        | Invalid(errors[])
        | Missing(differences[], compatibleRuns[], proposedRun?, estimateOffers[])
        | AccessFailed(failure)
AccessFailure(operation, runId?, code, message, retryable)
Selection = Repriced | OpenedMatch | Estimated
FieldError(path, code, message)
Difference(path, displayedValue, requestedValue, reason)
EstimateOffer(sourceRunId, methodVersion, assumptions[])
ProposedRun(spec, requiredCoverage)
```

Use decimal money and exact input thresholds. Probabilities are fractions, so the initial target of 13.5% is 0.135. Use explicit open ends for extreme count bands. Define the mapping from count keys to bands in the count convention, including negative ties. Require exactly one positive, chip-aligned wager per active spot and reachable band for custom pricing. A missing cell and a deliberate decision to sit out have different remedies.

Use the same cell key for custom wagers and explicitly frozen optimizer wagers. Resolve the chip grid and table, spot, spread and combined initial exposure bounds in C#. Treat table bounds as per-spot bounds, with any spot limits further restricting the applicable range. Apply shape constraints to optimal wagers within a spot and depth band. Check the increase limit in money per adjacent count-band pair. Include every reachable activation pattern in the exposure check. Resolve and validate the custom and optimizer settings separately so a valid custom ramp remains priceable when optimization has conflicting freezes, bounds or targets. See [static wager ramps](Application-Plan.md#static-wager-ramps).

1. Increment the revision on every edit or scenario switch, even when invalid text prevents submission. Ignore late replies. Keep revisions unique for the lifetime of the workspace.
2. Validate and resolve. If invalid, return field paths precise enough to select the affected cell. Keep the last valid display intact.
3. Check the selected sample against the effective spec, engine compatibility and required coverage. Reprice if possible. Otherwise apply the [selection policy](Application-Plan.md#selection-policy) and return the largest eligible saved run as `OpenedMatch`. Order preparation matches by the same rule. Preserve explicit collections and pinned run IDs. A missing optional metric alone leaves the sample selected.
4. If no match exists, return the differences and available actions. Evaluation never queues work. A proposed run contains the exact resolved inputs the user reviewed. An estimate requires a separate explicit choice and retains its source and assumptions.

### Replace the displayed result in one update

```text
Display(spec, playerId, settings, provenance, custom, optimization, diBenchmark?, rows[], charts[])
Provenance(sampleRef, memberSummaries[], analysisVersion, estimateChoice?)
RunSummary(runId, completedAtUtc, engineVersion, generatorVersion, seed,
           sampleGroupId, sampleSizes, coverage, requestedTarget, completionReason)
SampleSizes(shoes, dealerRounds, dispatchBatches, independentStatisticalGroups, playerSizes[])
PlayerSizes(playerId, watchedRounds, playedRounds, idleOpportunities, missedWhileAway, originalHands, splitHands)
Performance(winMoneyPerHour, sdMoneyPerHour, actualRuin, score, extraMetrics[])
Metric = Available(value, unit, denominator, standardError?, method)
       | Unavailable(reason)
CountRow(countBand, dealtRange, spots, eligibleHands, frequency, edge,
         customWagers[], customInitialExposureMoney, optimizedInitialExposureMoney?)
Optimization = Available(methodVersion, optimalWagers[], performance)
             | Infeasible(conflicts[]) | Unavailable(reason)
OptimalWager(cellKey, exactUnits, roundedMoney, frozen)
WagerConflict(code, fieldPaths[], cells[], message)
DiBenchmark(methodVersion, exactWagers[], di)
IdealWager(cellKey, exactUnits)
Chart(series[], xUnit, yUnit)
Pin(sampleRef, playerId, settings, view, analysisVersion, estimateChoice?)
```

Each performance field, frequency and edge uses `Metric`. Keep the frequency denominator visible. For example, 20 eligible original hands out of 1,000 give 2% even if some split. Empty bins have no measured edge. Hide unsupported optimization. Keep target risk in settings and actual modeled risk in performance. For an estimate, label the requested spec and expose the source spec through run details.

Return exact-value optimizer outputs in units before chip simplification and playable values in money after the selected method. Return modeled performance for the playable optimized ramp. Show the unrestricted-by-shape DI benchmark separately with its scope and method version. Report conflicts using stable field paths and cell keys, including conflicting frozen wagers, limit/step incompatibility and infeasible risk targets. Preserve the user’s custom and frozen values across an infeasible optimization and report the affected cells without replacing the editable inputs.

Use an immutable `SampleRef` for selection and pins. Combined selections contain at least two distinct run GUIDs in canonical order. Return one matching `RunSummary` per member. Apply the [combination checks](Application-Plan.md#when-can-we-combine-runs) before analysis. Report invalid membership with a field error identifying the member. Keep estimate offers single-source initially.

Fetch full replay metadata by run ID on demand. Pins refer to immutable saved samples and capture the settings used to produce each row. Keep pins independent of subsequent edits. If a saved method version is unavailable, flag the incompatibility before recalculating. Charts and exports use the same provenance as their table.

### Named workspaces

Proposed managed records for [named workspaces](Application-Plan.md#named-workspaces). Store a versioned snapshot atomically. List summaries without loading simulation archives. Load by workspace ID and report unavailable dependencies by scenario or comparison row.

```text
WorkspaceSummary(workspaceId, name, savedAtUtc)
WorkspaceSnapshot(schemaVersion, summary, scenarios[], activeScenarioId?, comparisons[])
WorkspaceScenario(scenarioId, scenario, runOptions, selectedSample?, playerId,
                  settings?, view, lastDisplayedPin?)
WorkspaceComparison(name, rows[], baselineRowId?)
WorkspaceRow(rowId, pin, pinned)
```

Use stable IDs and immutable nested values. Keep versioned definition references resolvable. A scenario can exist before analysis. The last displayed pin captures the inputs behind the numbers separately from edited settings. A comparison row can retain those same inputs without becoming a user pin. Raw unfinished text belongs to desktop editor state. Never serialize native handles, jobs, exchange buffers or computed chart arrays.

### Run only after explicit submission

Add a preparation operation for the New scenario screen. It uses the same resolution and matching logic as evaluation, without requiring analysis settings. Return the frozen proposal even when matches exist so the user can request a fresh sample.

```text
PrepareRequest(revision, scenario, requiredCoverage)
PrepareResponse(revision, Invalid(errors[]) | Prepared(proposedRun, matches[]) | AccessFailed(failure))
SimulationRequest(spec, requiredCoverage, options)
GroupRequest(members[])
GroupMember(scenarioId, simulationRequest)
GroupSubmission(submissionId, jobs[])
SubmittedJob(scenarioId, jobId)
RunOptions(target, seed?, workers, batchSize, priority)
Workers = Automatic | Fixed(positiveCount)
BatchSize = Automatic | Manual(positiveShoesPerBatch)
ResolvedRunOptions(requested, seed, workerCount, shoesPerBatch, effectivePriority)
Target = Shoes(total) | MinimumRounds(total)
JobStatus(jobId, progress, state)
Progress(target, completedShoes, completedRounds, elapsed, roundsPerSecond?,
         eta?, activeWorkers, cpuFraction?)
StopMode = Save | Discard
CompletionReason = TargetReached | SavedEarly
State = Queued | Running | Stopping(mode) | Publishing | Cancelled | StoppedEmpty
      | Failed(code, message, batchId?) | Completed(runId, completionReason)
```

Use GUIDs for submissions, jobs and runs, 64-bit counters for sample sizes. Start returns a job ID promptly. Group submission accepts a nonempty list with unique scenario IDs and returns the scenario-to-job mapping. Resolve an omitted seed once and persist it. Finish whole shoes and report actual totals even when they exceed the round target. A [multi-scenario submission](Multi-Scenario.md) retains one request and target per resolved game. The runner may execute compatible stop variants as a group and records sample lineage for the resulting runs.

Only `Completed` exposes a saved run. Apply [stop options](Application-Plan.md#stop-options) independently by job ID, including when the UI requests a stop for all unfinished members. Save drains and commits valid work. Discard drains and drops that member's work. Cancelling a poll stops the wait. Restart creates a new job. Offer Open if the draft changed. Re-evaluate against the current draft before updating the display.

## 3. C# runner and C++ simulator

Keep the native adapter private to the runner. Lower a validated spec to fixed-width scalars and read-only tables once per run. Share those inputs across workers. Keep packed cards, hand storage, shoe cursors and compiled lookup tables private to C++. The desktop never sees pointers or aggregate buffers.

### Simulator contract register

Maintain this register with every simulator design step. The rows describe the proposed production boundary. The current desktop prototype's bet-array interface remains separate. Each spec edit selects compatible saved data or requires a new run. Rebuild native plans from frozen inputs on replay.

| Step | Application → simulator | Simulator → application | Boundary check |
|---|---|---|---|
| [Saved-run analysis](completed/Analysis-Plan.md) | No native calls or new inputs on repricing | Existing per-spot moments, groups and optional signs or joint frequencies | Reopen and reprice unequal spots, reconcile hand SD and grouped errors to individual outcomes |
| Extended rules and participation | The optional v2 options entry point supplies rule masks, sequence, liability, per-player initial RC and insurance decisions. Defaults retain the original entry point for 4–8 decks. | Existing batch schema with separate player coverage and group identities | Test 1–8 decks, positive and negative TC predicates, delayed dealer, insurance and persisted player selection |
| Pooled samples | Managed-only view over matching game and coverage with disjoint streams. Pins retain the primary run and additional run IDs | Remap archive-local player IDs, batch indices and statistical group keys. Preserve stream identities and pooled denominators | Reject replay overlap and reopen 128 + 32 independent shoes |
| [Game setup](completed/Game-Setup-Plan.md#models-and-contracts) | `SetupResolver` combines a setup and its saved items into `SimulationConfig`. Strategy text accepts `=` base squares with backups and ordered `+` deviations. Count text accepts `mode`, `round` and `estimate`. Count thresholds use RC in running mode. A second-spot threshold of INT32_MIN always plays both and needs no count. Grammar is in [blackjack.h](src/Blackjack.Native/include/blackjack.h) | `bj_builtin_chart_v2` returns 360 squares of up to five action codes. Batch results are unchanged. ABI stays at 2 because every addition is optional | Send all built-in squares explicitly and reproduce default batches for 1, 2 and 6 decks. Script a base change with deviations, a custom backup, count modes and rejected text in [SetupChecks](tests/Runner/SetupChecks.cs) |
| [Game editor](README.md#edit-the-game) | The original v2 compile path handles defaults. Optional per-player UTF-8 tags and strategy lines use `bj_compile_profiles_v2`. Null fields stay absent from JSON. | Existing v2 results. Custom settings are part of the saved specification and match key. | Scripted count and settlement changes, archive specification separation, four-deck reopen, eight-deck compile |
| [Saved-run analysis and desktop](Validation.md#analysis-and-desktop-walkthrough) | Only Run submits frozen settings. Static ramp edits and calculator inputs stay managed | Reuse the archived scale, joint moments, count and depth coverage, replay identities and statistical groups. Pricing, optimization and calculator versions start at 1 | Reprice +3, reopen pins, compare paired groups, reconcile CSV and reproduce stream identities. Reject stale results and incompatible games |
| [C# architecture](CSharp-Architecture.md) | Group submission maps to existing frozen member inputs. Recovery and repository failures stay managed | Existing validated member rows and horizons. No new ABI fields | Start two compatible cuts together, publish separately without analysis and reopen with no native library |
| [Named workspaces](Application-Plan.md#named-workspaces) | No new inputs. Save and open stay in C# | No new outputs. Reuse archived results by ID | Save as a copy, edit it, reopen the original and verify unchanged run IDs and zero native calls |
| [Stop options](Application-Plan.md#stop-options) | C# controls future member inclusion. No new native stop callback or ABI field | Existing whole-batch totals, rows and horizons. C# records completion reason per published run | Stop one shared member during a call. Replay the retained ranges, verify the sibling continues and discard creates no run |
| [Native library discovery](src/Blackjack.Native/include/blackjack.h) | Call `blackjack_abi_version()` with no arguments or allocations | Version 2 as a `uint32_t` | The boundary test and .NET adapter require v2 |
| [Parallel batches](src/Blackjack.Application/NativePlan.cs) | Compile a six-deck profile. Pass seed, logical stream, batch, group and shoe count per call. Diagnostic callers can supply a single scripted prefix | Coverage-ordered rows, contiguous columns within each width, optional counters and joint bins. The compile response gives the column count and wide-bit mask. Status 1 returns required capacities | [C++ comparison](tests/abi_test.cpp) and [managed replay](tests/Runner/Program.cs) verify the same two-round script, exact limbs and identical retries |
| [Player selection](Application-Plan.md#resolve-every-player-before-matching) | Existing per-player bindings and policies. No new native fields for switching views | Existing player rows and statistical group mapping. No native call on a covered selection | Change the displayed player without recompiling. Change another player's entry gate and verify matching rejects the old game |
| [Worker scheduling](Application-Plan.md#worker-scheduling) | Shared plan and one versioned batch descriptor per synchronous call. C# owns worker count, priority, targets and cancellation | Status, batch ID, actual shoes, dealer rounds and occupied rows. C# derives progress | Force out-of-order completion. Compare retained IDs, totals and buckets across worker counts. Cancel during a call and check plan lifetime |
| [Player statistics](Table-Model.md#statistics-by-player) | Nonempty unique player indices and their coverage at compile time | Player-indexed batch rows, shared table totals | Through C# run A alone, B alone and both on identical shoes with both seated. Compare each player's rows, decisions and dealer totals. Reject unknown and duplicate indices |
| [Combined samples](Application-Plan.md#individual-and-combined-samples) | No new fields. C# opens completed runs by ID | No new output. Preserve each member’s replay metadata, batch identities and moments | Verify zero native calls when combining saved runs. Reject a replay with a different run ID |
| [Application selection](Application-Plan.md) | No new native fields. Only explicit submission sends the reviewed spec and coverage through the runner | No new native output. Selection, revisions and pins stay in C# | Through a recording C# adapter, reprice +3 with zero native calls. Accept a missing cut once and verify one plan compilation at 77 cards remaining |
| [Static wager ramps](Application-Plan.md#static-wager-ramps) | Existing coverage and frozen game inputs. C# keeps all wagers, limits, shape, risk and rounding inputs | Existing exact moments and coverage. C# returns custom and optimal results, a separate DI benchmark and any conflicts | Edit covered count, depth and spot wagers with zero native calls. Check combined exposure, frozen values and reported conflicts against a small enumerated chip grid |
| Cards, hands and shoe | Deck count, cut in cards remaining or fixed rounds, burn and visibility settings. Scripted rank and suit pairs only in diagnostics | Production totals and buckets. Ordered deals, reveals and hand totals in trace mode | At 79 remaining with 78 cut, finish the round. Distinguish a drawn card from an exposed one |
| [Counting](Counting-System.md) | Exact scaled tag grids and scales, IRC, depth basis, conversion, rounding and side policies | Signed pre-bet bucket keys, coverage metadata in the saved spec, diagnostic RC and TC snapshots | Round-trip negative half counts and delayed reveals. Reject unsupported precision |
| [Shuffle](Shuffle.md) | Seed, stream ID, batch ID and complete shoe count. Validate selected algorithm versions at compile time | Engine and algorithm versions at compile, batch identity and actual totals at completion | Retry the same batch on another worker and reproduce rows. No generator state crosses per draw |
| [Multi-scenario simulation](Multi-Scenario.md) | Versioned group plan with validated stop kinds and integer values, member IDs and coverage. Batch stream, member shoe ranges and replay horizon | Versioned status, batch identity and executed horizon, member-indexed totals and rows in caller-owned buffers. C# records overlap and lineage | Through C# compare 78 and 77 cuts on identical deals, including residual search. Replay later shallow shoes with the original deep horizon and retry a short buffer |
| [Game rules](Game-Rules.md) | One resolved rule profile per plan, ratios in original stake units, eligibility masks and bonus IDs | Compile diagnostics or plan handle. Ordinary net spot moments. Trace-only legal actions, selected rules and settlement components | Compare scripted DAS on/off, peek and delayed liability through C# |
| [Playing strategy](Playing-Strategy.md) | Frozen cells, ordered overrides, exact composition filters, count predicates, fallback lists and phase defaults per strategy/observer binding | Compile issue or shared plan. No new production rows. Diagnostic decision with source IDs, tested signal, legal mask and chosen fallback | Compare 8–8 with and without room to split. Test negative thresholds, insurance and rule-specific fallbacks through the adapter |
| [Table, players and hands](Table-Model.md) | Ordered seats, per-player X/Y assignments and player, strategy and observer indices | Compile errors or shared plan. Original and additional split counts by recorded player, joint moments for each recorded X/Y. Trace-only seat, hand and split identities | Resplit X, double a child and play Y against one dealer. Reject duplicate seats and mismatched bindings |
| [Native state layout and lifetime](Table-Model.md#layout-and-lifetime) | Existing resolved configuration, coverage and optional diagnostic inputs. C++ selects internal field placement during plan preparation | Existing moments, versions and replay metadata. Diagnostic events only on trace requests. Internal records and indices stay in C++ | Compare trace-enabled and ordinary execution on the same deal with a composition exception, private reveal and original-bet liability after a resplit. Check identical outcomes and replay coordinates |
| [Observer comparison](Table-Model.md#comparing-players) | Diagnostic replay coordinates, player indices, event range and actual/preview modes | Ordered observer snapshots, decisions and reasons. No change to production rows | Verify that a preview consumes no cards, later play sees the actual hit and private reveals count once |
| [Participation](Participation.md) | Per-player gates, bands, delays, prior outcome restrictions and shuffle policy | Played and watched buckets, idle and missed totals. Trace-only decision reasons | Simultaneous entry and departure, mixed outcomes and search overlap |
| [Round execution and settlement](Round-Execution.md) | Shared plan, plus scripted faces and optional actions for diagnostic calls only | Exact native spot settlement in ticks and exact v2 moment sums. Ordered diagnostic events with stake origins, net ticks and scale | Verify insurance before peek, late surrender, original versus split busts and one commit per round |
| [Aggregation](Aggregation.md) | Requested per-player coverage and checked maximum shoes per native call | Selected 64- or 128-bit accumulator widths and compile diagnostics. Caller-owned rows, totals, required capacity or error during execution | Check both width selections, mixed intermediates and rejection beyond supported bounds before dispatch. Retry short buffer and reconcile rows against exact replay |
| [Collection modes](Aggregation.md#collection-modes-per-player) | Resolved per-player options and histogram grouping | Optional mixed moments, sign and action counters, joint frequencies and tick scale | Compare all modes on identical deals. Standard rows must agree. Reject insufficient histogram precision for asymmetric ramps |
| [Native collector layout](Aggregation.md#memory-and-throughput) | Existing plans, batch inputs and coverage | Existing occupied Standard and Distribution outputs. Dense indices, sparse pages and worker scratch are private to C++ | Reuse a worker on contrasting batches and check no stale rows. Retry on a second worker and compare output and totals. Verify budget exhaustion fails the batch |
| [Simulation storage](Storage.md) | Existing plans, coverage and batch inputs. C# owns archive creation, compression and the catalog | Existing occupied rows, totals and replay metadata. C# copies validated outputs and preserves lineage through storage | Round-trip exact rows and lineage, reopen a selected player and cut offline with zero native calls, and recover a failed publication |
| [Boundary validation](Validation.md#boundary-coverage) | Versioned plans, batches, capacities and diagnostic inputs through the production adapter | Existing statuses, diagnostics, occupied data, actual totals and versions | Check layouts, signed limb extremes, required capacities, rejection paths and exact replay through `LibraryImport` |

For each new row record units and enum meanings, who validates and owns the buffers, which values affect replay or compatibility, and one cross-language test. Link detailed layouts from the row. If the public interface is unchanged, state what stays private.

### Earlier v1 plan and batch sketch

The normalized `double` row below records the earlier proposal. Production follows the [exact v2 contract](#v2-exact-output). The v1 sketch remains here for context and for identifying the precision of legacy data.

```c
typedef struct bj_config_v1 bj_config_v1;
typedef struct bj_plan_v1 bj_plan_v1; /* opaque */
typedef struct {
    uint32_t field_id, block_index, item_index, reason;
} bj_issue_v1;
typedef struct {
    uint32_t engine_version, rules_version, play_version, rng_version, shuffle_version, participation_version;
} bj_plan_info_v1;

int32_t bj_compile_v1(const bj_config_v1 *config, bj_plan_v1 **out_plan,
                      bj_plan_info_v1 *info, bj_issue_v1 *issue);
void bj_destroy_plan_v1(bj_plan_v1 *plan);

typedef struct {
    uint64_t seed, stream_id, batch_id, shoe_count;
} bj_batch_v1;

typedef struct {
    uint32_t player_index, has_count;
    int64_t count_key;
    uint32_t dealt_before_round, activity;
    uint64_t rounds, original_hands, split_hands;
    double sum_x, sum_y, sum_xx, sum_yy, sum_xy;
} bj_bucket_v1;

typedef struct {
    uint64_t batch_id, shoes, dealer_rounds, rows_required;
} bj_totals_v1;

int32_t bj_run_batch_v1(
    const bj_plan_v1 *plan, const bj_batch_v1 *batch,
    bj_bucket_v1 *rows, uint64_t capacity, bj_totals_v1 *totals);
```

The logical configuration contents below carry forward to v2. Use a size and ABI version prefix, numeric enum codes, pointer and element-count pairs for arrays, and checked indices for nested ranges. Pass only fixed-width C-compatible values and length-delimited pointers.

| Config group | Lowered inputs |
|---|---|
| Game | Deck count, stop kind and value, [resolved rule profile](Game-Rules.md), requested RNG and shuffle versions |
| Table | [Player and seat blocks](Table-Model.md), burn and exposure settings |
| Observers | Scaled signed tags in rank then suit order, independent scales, effective initial counts, depth and conversion rules, side adjustments |
| Strategies | [Resolved strategy blocks](Playing-Strategy.md) with ordered cells, exceptions and index tests, including exact threshold, per-test rounding override and fallback |
| Participation | [Policy, band and gate arrays](Participation.md) bound by player index |
| Coverage | Borrow a length-delimited array of per-player coverage entries at compile time. Each specifies a zero-based player index, optional signal and quantization, depth resolution and supported joint moments. Copy into the plan |
| Batch bound | Positive 64-bit maximum complete shoes per native call. C# resolves it before compilation and keeps all dispatched batches within the cap. C++ validates the cap on every call |

The versioned compile response must report the selected accumulator widths by supported moment family and identify any player, requested moment, settlement intermediate or batch bound that prevents preparation. Compile checks the conservative bounds for all requested moments and intermediates before the runner dispatches. Keep this metadata with the frozen plan settings for diagnostics and replay. The detailed compile metadata layout remains to be specified.

Use a versioned C ABI with `extern "C"` exports called through C# `LibraryImport`. C# owns the adaptive pool of reusable unmanaged transfer buffers. Estimate initial capacity from the configuration, including coverage, player and cut counts, and batch size. Lease each buffer set exclusively to a single synchronous native call. C++ accumulates rows in private batch state and borrows transfer pointers only to export the result for that call. Transfer capacity has no effect on which outcomes are accumulated. A successful lease passes to C# for column conversion and compression before returning to the pool. Compilation validates all fields, copies required data and retains no managed pointers. On success C++ owns an immutable plan. The runner wraps it in a SafeHandle, keeps it alive for every concurrent batch and diagnostic call, and releases it once all calls finish, including cancellation and failures. Mutable state belongs to each batch. Never serialize a handle. Record returned versions with the effective spec. Reject incompatible replay requests explicitly.

ABI v2 carries exact count tags and initial running counts in the existing UTF-8 `CountTags` field. Decimal and fractional values, including face overrides, use the grammar in [blackjack.h](src/Blackjack.Native/include/blackjack.h). The `Strategy` field likewise carries raw and running count limits, exact-card entries, split-only entries and insurance entries. The existing ABI structs and JSON fields are unchanged. The added `bj_compile_policies_v2` export takes the optional `Participation` text described in [Participation.md](Participation.md#application--simulator). C# requires a DLL with that export for custom settings.

When a transfer buffer is too small, validate all reported required counts and use checked arithmetic to convert them to byte sizes. Acquire space for the required sizes plus bounded headroom, then retry the identical batch and stream. Retain grown buffers for future leases subject to the configurable shared memory budget. Include worker leases, pooled buffers, queued results and compression memory when admitting work. Apply backpressure and reclaim idle buffers when necessary. Use only the required capacity if the budget leaves no room for headroom. If the minimum working set for one batch cannot fit, fail that job explicitly. Commit only a validated successful batch once by its batch ID. Capacity estimates, headroom and budget defaults still require calibration. See [simulation storage](Storage.md#write-and-read-paths).

On compile failure return a null plan and the first issue with a stable field and reason code, zero-based block index (e.g. strategy) and item index (e.g. entry). Use UINT32_MAX for each inapplicable index. Map these codes to editor messages in C#. On success ignore the issue. No batch may run against a failed compile. Test disposal after cancellation, concurrent calls, and modifying input buffers after compilation.

Use a distinct deterministic stream per batch so a retry can repeat the same shoes regardless of worker assignment. Record the mapping. Reject duplicate successful batch IDs during merge.

Each native call runs on its calling thread with no internal parallelism. C# records worker ID for diagnostics only. Exclude it from replay identity and result equality. Preserve batch size and stream mapping on replay even when the worker count changes.

| Status | Contract |
|---|---|
| 0 OK | Consume exactly `rows_required` initialized rows after checking capacity, batch identity and totals. |
| 1 Buffer too small | Only the required capacity is usable. Return the short lease, acquire a sufficiently large buffer and retry the identical batch and stream before committing a result. |
| 2 Invalid input, 3 unsupported version, 4 exhausted shoe, 5 overflow, 6 internal failure | Discard outputs and report the failing batch. Catch exceptions before crossing the ABI. |

Each occupied row represents one selected player, optional pre-bet count key, dealt depth and activity (0 watched, 1 played one spot, 2 played two). Map the plan index back to the saved player ID. For a non-counter set has_count = 0 and ignore the zero-filled count key. For counters use 1, including at a measured count of zero. Watched rounds have zero hands and returns. Split hands count additional hands. Attribute all split, double, surrender and insurance net returns to the originating spot.

Settle spot outcomes in exact integer ticks at the plan scale. Preparation selects checked 64- or 128-bit accumulation from the batch cap, dealer rounds per shoe and actual spot settlement bounds. Select widths for requested mixed moments and intermediate products as well as sums. Bound idle opportunity counts separately. Reject unsupported precision during compile and surface any runtime overflow explicitly. The five `double` fields in `bj_bucket_v1` hold normalized binary64 sums, which can round when a normalized value has a nonterminating binary expansion or requires more than 53 significant binary digits. Preserve any legacy values at their original precision and identify that precision in provenance.

Count shoes and dealer rounds once per batch. For each recorded player reserve activity 3 for missed dealer rounds while away and 4 for residual search time. These two summary rows have no observed count or depth. Zero-fill depth, has_count, key, hands and returns. Use rounds for the number of opportunities. Sum activities 0–3 for dealer rounds, 3–4 for idle opportunities and 0–4 for total opportunities. Never merge idle rows into count bins. Version the row layout and archive coverage before exchange. Treat legacy focal-only results as covering only that player when identity is known.

Keep the count key signed. For half-count coverage, store integer half steps, so +3 is key 6. Convert using the recorded convention. A key of −1 maps to whole −1 under floor and 0 under truncation. Never infer finer resolution from coarser data. Reject unsupported signal ranges or precision.

<a id="proposed-v2-exact-output"></a>

### V2 exact output

Use versioned v2 compile and batch functions through the existing C ABI and `LibraryImport` ownership model. Keep fixed-width base rows for keys, activities and 64-bit counters. Return moment sums in two separate caller-owned buffers. A narrow cell is signed `int64_t`. A wide cell is a two’s-complement signed 128-bit value with an unsigned `uint64_t` low limb first and a signed `int64_t` high limb second. Reconstruct it in C# as `((Int128)high << 64) | (Int128)low`. At width 128, −1 has low `UINT64_MAX` and high −1. Check 16-byte cell size and limb offsets 0 and 8 from both languages. The payload uses fixed-width limbs independently of the implementation of native 128-bit arithmetic.

For each player or member/player span, keep base rows in deterministic order. Attach a descriptor for each enabled moment that identifies its exponents, width (64 or 128), offset in the matching typed buffer, and length matching the base span. A column’s element at index i belongs to base row i within that span. Report the selected widths and enabled slots for each player at compile time. Batch descriptors locate those columns in the buffers, and C# validates every span, width and offset against the compile response. Zero-fill applicable moment columns for watched and idle rows and Y factors for one-spot rows. Keep disabled families absent from the schema. Short-buffer replies give required capacities for all buffers and the runner retries the same batch without committing any partial output.

Order Standard columns as x, y, x², y², xy. Append enabled higher-moment columns in the order x³, x²y, xy², y³, x⁴, x³y, x²y², xy³, y⁴. Let `s` be the positive settlement scale in ticks per original bet unit, recorded in the plan metadata and archive. Each column stores `Σ xTicks^a yTicks^b` and implies a denominator of `s^(a+b)` for normalized units. The basis is `s` for first moments, `s²` for every second moment including xy, `s³` for order three and `s⁴` for order four. Keep the degree and scale as exact metadata and avoid evaluating scale powers in a type that cannot hold them. Group results use the same schema with a separate base span for each member and player. See [aggregation arithmetic](Aggregation.md#accumulate-and-reprice).

Keep v1 binary64 samples distinct from v2 exact samples when matching coverage. A legacy sample cannot satisfy a request for exact moments. The viewer can open legacy samples when supported and show their precision in sample details, while derived metrics and charts may round either representation for display.

### Optional collection data

In v2, attach flags to each player coverage entry (1 higher moments, 2 equal-unit signs, 4 actions, 8 joint histogram) and specify histogram bands as a validated coarsening of base bands. Zero flags selects Standard. Reject unknown bits, unsupported precision and invalid band mappings. Record returned coverage by player and schema version.

For each batch return the base rows and optional separate caller-owned buffers in the same call. Use 64-bit lengths and required capacities per buffer. A short buffer invalidates all outputs except required sizes. Retry the identical stream. Never append a partial result. Keep input and output pointers valid only during the call.

- Higher moments use the exact v2 columns of degrees three and four.
- Equal-unit negative, zero and positive counts and executed action counts keyed by base row index, unsigned 64-bit counts. Missing features are unavailable, not zero.
- Histogram rows keyed by player, histogram count/depth group and played activity, with signed 64-bit x and y ticks, positive unsigned 64-bit scale and frequency. Sum frequencies back to the covered played observations. Resolve local indices before merging or sorting archived data.

Unsupported requests must fail explicitly. Validate the native layout and buffer sizing against this logical contract with interop and memory tests.

### What survives the call

Simulation preparation, execution, validation and [archive publication](Storage.md) require no analysis request. C# freezes concrete coverage with the effective game specification before dispatch. A completed result can be saved and reopened offline before any optimizer, risk model or derived statistic is implemented. See [application preparation and selection](Application-Plan.md#one-matching-procedure).

The storage boundary may spill accepted batches to temporary files and read them back by player and statistical group. Preserve the original batch, stream, group, scale, coverage and joint outcomes through this step. A spill boundary or compressed frame boundary has no statistical meaning. Streaming consumers must finish reading inside the repository operation and release each batch once aggregated. The replay directory remains part of the bounded V2 manifest. No native ABI or archive version change is needed.

```text
SimulationResult(dataSchemaVersion, runId, completedAtUtc, spec, engineVersions,
                 coverage, resolvedRunOptions, completionReason, settlementScale, groups[], batches[])
Batch(batchId, streamId, statisticalGroupId, lineage, totals, baseRows[], momentColumns[], extras)
Lineage(sampleSourceId, contributedShoeRange, sharedGroupId?, executionHorizon?)
Coverage(coverageSchemaVersion, players[])
PlayerCoverage(playerId, count, depthBands[], activities[], standardMoments[],
               collectionFlags, histogramBands?)
CountCoverage = Unconditioned | Conditioned(signal, quantization, rounding, countBands[])
MomentColumn(xExponent, yExponent, widthBits, integerValues[])
```

Persist resolved values, not preset names as a substitute. Require one unique entry per recorded player, with concrete signed count keys or ordered bands in its saved signal convention, half-open dealt-card depth bands and explicit activity coverage. Include the Standard five moment slots with their selected widths and units, even when one spot’s terms are always zero. Record each enabled optional family and its own histogram group mapping where applicable. Unconditional rows have no count key. An occupied row in a declared domain means an observation was recorded. An absent row inside that domain means zero observations, and a field or domain outside coverage is unavailable.

Retain actual 64-bit shoe and dealer-round totals once per batch/member and the player-indexed rows beneath them. Keep the run and logical batch IDs, seed and stream mapping, statistical-group membership, and source shoe ranges with the shared execution horizon for grouped runs. Include algorithm versions and effective group inputs needed to reconstruct the original [lazy shuffle schedule](Multi-Scenario.md#schedule-targets-and-preserve-replay). Worker identity, if retained for diagnostics, supplies no sample identity. A result with no overlap still carries its own source lineage.

Validate versions, plan and player IDs, data types, coverage, keys, moment descriptors and capacities before consuming bytes. Check for duplicate batch IDs and verify reconciliation of applicable rows and counters against the batch/member totals, including histogram frequencies and the separate residual-search rows. Failed or incomplete batches contribute no data. Convert successful rows into backend-owned columns and finish compression before recycling the unmanaged buffer lease. Publish only a completed immutable result with valid lineage.

Version the data and coverage schemas independently of the native ABI, archive encoding, game semantics and analysis methods. The archive declares these producer versions and precision. Analysis methods and versions belong to display provenance, pins or future consumers. A later compatible analysis method can use the same immutable result without rewriting the archive. A new metric must declare its input coverage and report unavailability when the result lacks it.

For spot returns x and y and stakes a and b, compute total profit and total squared round profit from the five sums.

```text
sumProfit        = a·sum_x + b·sum_y
sumSquaredProfit = a²·sum_xx + 2ab·sum_xy + b²·sum_yy
```

Here the second line sums individual squared profits. For one spot the y terms are zero. For per-opportunity statistics include watched and idle zeros in the denominator. Keep original hands separate for pace. These moments support linear repricing. A query needing individual round order or a new decision rule requires additional data or replay.

## 4. Walk one edit through both boundaries

Use a synthetic +3 bucket with two one-spot rounds, a doubled win (+2) and a surrender (−0.5). At scale 2 the v2 row records two original hands and the exact tick moments `sum_x = 3` and `sum_xx = 17`, with implied denominators 2 and 4. The old normalized v1 example has `sum_x = 1.5` and `sum_xx = 4.25`.

| Draft | Backend decision | Observable check |
|---|---|---|
| Six decks, 78 cut, $50 at +3 | Open run A | The bucket contributes $75 and 10,625 dollars². |
| Change +3 to $75 | Reprice A | $112.50 and 23,906.25 dollars². Zero native calls. The old pin still shows $50. |
| Change cut to 77, no match | Return Missing | The display still identifies A and 78. Accepting submits one job for 77. |
| Open completed run B, then add a second spot at +3 | Seek a two-spot match at 77 | Never duplicate the one-spot row. For returns (+1,+1) and (−1,−1), equal $75 bets give profits ±$150. |

### Contract verification

- **FLOW-08–09, SIM-05** — Return responses out of order, clear a field during evaluation and complete an unrelated job. Verify the last consistent display survives.
- **GAME-04, RULE-19, COUNT-15, QA-01** — Provide a separate scripted trace call with ordered card codes, visibility events, decision snapshots, actions and net spot ledgers. Compare direct C++ and managed traces. Keep this diagnostic data out of production rows.
- **SIM-02, SIM-06, SIM-08–11** — Compare field offsets and sizes in both languages, pass counters above 2³², reject an invalid config, retry a short buffer and reconcile grouped results to scripted ledgers. Verify two-spot cross products and batch identities.
- **COUNT-16–17, SEAT-11, STAT-09** — Check negative half steps, sparse bins, two spots, splits and ten idle opportunities. For each recorded player reconcile watched, played and missed rounds against dealer rounds. Add only residual search to dealer rounds to get opportunities.
- **FLOW-05, REPORT-09** — Reopen both pins, recover their settings and sample IDs and compare the exported values.
- **SIM-06–08, SIM-11** — Prepare, run, validate and publish a sample with no analysis settings or analysis service. Reopen its exact player and cut data offline, reconcile values and lineage, then independently match two consumers with different analysis versions against its unchanged coverage.

Implementation work includes the native v2 structures, trace layouts and [binary archive encoding](Storage.md). Consumer-side analysis methods and their numeric tolerances are independent follow-up work.

