# C# application architecture

Proposed implementation of the [application workflows](Application-Plan.md) on .NET 10. The [data contracts](Data-Contracts.md) own record fields and units. The [implementation plan](Implementation-Plan.md#phases) owns production delivery order.

## One application, two independent paths

The most important dependency decision is that **collecting a sample and asking a question about it are separate operations**. A six-deck run can finish before anyone picks a wager. Months later, a new calculation can use its archived observations if the recorded coverage is sufficient.

```text
Prepare → resolve game → preview coverage and matches
Start   → freeze proposal → runner → stage and publish → immutable run ID
Evaluate → resolve draft → match → read selected columns → calculate → display
```

Only explicit submission can start a production simulation. Diagnostic replay has its own entry point. Evaluating a wager never initializes a native plan. An archive writer never asks the optimizer which fields to save.

## Project references

Each row lists direct production references. The desktop startup code constructs concrete implementations and passes only the relevant contract interfaces into view models. The headless driver can construct the same services with test implementations. Keep ordinary constructor injection and in-process calls.

| Project | References | Owns |
|---|---|---|
| Blackjack.Contracts | None | Public client operations and immutable request, response, selection, job and workspace records. No arrays of simulation observations |
| Blackjack.Results (new) | Contracts | Backend data shared across collection, storage and calculation. Exact column descriptors, batch and statistical group identities, lineage, coverage, metadata and read-only blocks |
| Blackjack.Application | Contracts, Results | Scenario resolution, selection, job and publication policy, comparisons and workspace operations. Defines the interfaces it needs from the runner, persistence and analysis |
| Blackjack.Runner (new) | Application, Results, Contracts | Worker pool, native adapter, plan handles, deterministic dispatch, buffer leases, validation and ordered batch delivery |
| Blackjack.Storage (new) | Application, Results, Contracts | SQLite catalog, immutable archives, bounded column cache, definitions, workspace and recovery persistence |
| Blackjack.Analysis | Application, Results, Contracts | Versioned coverage requirements and calculations over immutable inputs. No file, catalog or native calls |
| Blackjack.Desktop | Contracts, plus Application, Runner, Storage and Analysis at startup | Avalonia views, view models, text parsing, undo, revision checks and startup wiring |

**Migration from the current solution.** Contracts, Application, Analysis and Desktop exist. Application currently references Analysis and the prototype constructs `PrototypeAnalysis` in the window. Remove the Application → Analysis reference before adding Analysis → Application to avoid a cycle. Give Desktop a direct Analysis reference for the benchmark when the transitive reference goes away. Keep `IPrototypeAnalysis` and the prototype verifier separate from production operations. Introduce the new projects as the corresponding code lands. No empty projects are required up front.

The shared Results assembly lets the archive reader and runner agree on exact values without exposing the native ABI or archive byte layout. Each adapter translates its own representation. Legacy precision stays explicit. No adapter references a sibling adapter.

## Client operations

Group by what a caller wants to do. These interfaces live in Contracts. Add individual methods with their first workflow. The names below are proposed C# surface area.

| Interface | Operations | Rule |
|---|---|---|
| `IScenarioAnalysis` | `PrepareAsync`, `EvaluateAsync` | Preparation needs only a scenario and coverage. Evaluation returns one revision-tagged reply. Both share the resolver and matcher |
| `ISimulationJobs` | `StartAsync`, `StartGroupAsync`, `GetStatusAsync`, `StopAsync` | Submit a group in one call to preserve sharing opportunities. Return one job ID per scenario. Stop by ID with Save or Discard |
| `IRunLibrary` | Find, inspect, check combination, import and export | Return summaries and eligibility reasons. Combining records exact membership without copying observations |
| `IDefinitions` | List, load and save versions | Save edits as new versions. Resolve references against the versions requested |
| `IWorkspaces` | List, open, save, save as and recover | Preserve exact sample references and method versions. Keep automatic recovery separate from explicit saves |
| `IComparisons` | Evaluate pins and export rows | Rebuild each row from its pinned inputs. Use the same values and provenance for display and export |
| `IDiagnostics` | Replay a bounded event range or preview a decision | Invoke the native diagnostic path explicitly. A preview cannot consume a card |

## Application internals

Start with folders for Scenarios, Samples, Jobs, Workspaces and Comparisons. Keep ordinary deterministic logic in concrete classes. Introduce an interface where an external dependency or independently versioned implementation crosses into Application.

| Application dependency | Implemented by | What crosses the boundary |
|---|---|---|
| `IDefinitionStore` | Storage | Immutable definitions by ID and version. The scenario resolver expands effective values once per draft |
| `IRunRepository` | Storage | Find summaries, verify metadata and lease requested partitions by run, player, group and kind. Opening by exact ID never substitutes a match |
| `IRunPublisher` | Storage | Begin staging per member, accept validated contributions, finalize a manifest and publish or abandon staging |
| `ISimulationRunner` | Runner | Frozen members, resolved execution options, per-member stop requests and a bounded output sink. Report committed progress and member completion |
| `IAnalysisMethod` | Analysis | Declare required and optional coverage from settings and view, then evaluate the selected blocks. Register by method ID and version |
| `IWorkspaceStore` | Storage | Atomic named snapshots and independent recovery generations. No window objects or mutable view models |
| `IReplayReader` | Runner | Frozen inputs, replay coordinates and limits in, bounded diagnostic events out |

The application owns the choice of run and when to publish. The runner owns which batch contributions are valid and in order. Storage owns how bytes become durable. Analysis owns the math and its data requirements. For example, a histogram request can require Distribution coverage without putting a list of statistical formulas into the matcher.

### Wiring the first services

Use these proposed constructor dependencies. The host builds each shared dependency once and passes it to the services that need it.

```text
ScenarioResolver(IDefinitionStore)
SampleMatcher(IRunRepository)
ScenarioPreparation(ScenarioResolver, SampleMatcher)
ScenarioEvaluation(ScenarioResolver, SampleMatcher, IRunRepository, analysisMethods)
ScenarioAnalysis(ScenarioPreparation, ScenarioEvaluation) → IScenarioAnalysis

JobCoordinator(ISimulationRunner, IRunPublisher) → ISimulationJobs
WorkspaceService(IWorkspaceStore, IRunRepository, IDefinitionStore) → IWorkspaces
ComparisonService(IRunRepository, analysisMethods) → IComparisons
```

The startup code in [App.axaml.cs](src/Blackjack.Desktop/App.axaml.cs) creates the production services before constructing the main window. A headless collection tool can use just preparation and jobs. A read-only viewer can omit the runner and diagnostics. Key the analysis registry by ID and version, reject duplicate registrations at startup and surface an unavailable saved version on reopen. Comparisons load exact IDs directly so the live editor's fallback selection can never replace a pin.

The coordinator creates a staging session for each member and supplies a sink to the runner. A contribution identifies the member, batch and statistical group, carries its source range and exposes read-only typed columns. The sink acknowledges consumption once those columns can be released. This acknowledgment is separate from durable publication. If a shared native buffer contains several members, release it only after every consumer has finished or relinquished its share. A member may finish publishing while that group's next batch is running.

## Walk one edit through the services

1. The editor increments its revision on every edit, even invalid text. On a valid +3 change from $50 to $75 it submits the typed draft, selected player and run A. It can cancel its previous wait.
2. The application resolves the game and validates custom wagers separately from optimization. The selected analysis method declares its data requirements. The matcher keeps A if eligible. A changed cut may require a catalog lookup under the [selection policy](Application-Plan.md#selection-policy).
3. The repository leases just the required columns. A warm edit should reuse the active blocks. The method reprices by statistical group and returns detached metrics, rows and chart series. Release the lease even on failure or cancellation.
4. Assemble one immutable display including sample identity and method version. The editor applies it only if the workspace instance and revision still match. Reject a late reply even if a reopened workspace happens to reuse the same revision.

There is no job dependency in this evaluation path. For the [two-round fixture](Data-Contracts.md#4-walk-one-edit-through-both-boundaries), expect $112.50 of profit, $23,906.25 of summed squared profits and zero dispatches. A missing optional metric leaves supported results visible.

## Ownership under load

| Lifetime | Owner and release rule |
|---|---|
| Desktop process | Startup owns the job coordinator, one worker and memory budget across submissions, repository cache and method registry. Create native resources on demand. Closing an editor leaves jobs running |
| Workspace instance | View models own draft text, the last display, selection and pending waits. A separate recovery writer serializes revisions. No global current player or game |
| Submission and member | The coordinator owns member state transitions and one staging session per member. The runner holds shared plans until all dependent calls drain. Release completed members independently |
| Batch | Runner leases exclusive output buffers. A failed or short attempt contributes nothing. The async sink completes only after storage has converted and compressed the accepted data. Until then the lease stays charged to the budget. Bound queued work and slow dispatch when storage falls behind |
| Evaluation | Read-only block leases prevent eviction while calculations use them. Share immutable blocks between editors. Keep display records independent of the leases |

The sink belongs to the application boundary. Runner supplies validated batch views and awaits consumption. Storage may queue compression within the shared budget. Preserve logical commit order even if writes finish out of order. Keep pointers and native handles private to Runner. The coordinator serializes [stop decisions](Application-Plan.md#stop-options) with each member's final commit. A failed write cannot publish half a result. Registration after rename follows [archive recovery](Storage.md#collection-publication-and-recovery).

## Failures and recovery

Use typed outcomes for expected failures. Invalid input identifies the field. A successful search with no eligible sample returns Missing. A read failure identifies the operation, affected run when known, reason and whether retry is useful. A missing optional metric carries its own reason. Keep the last valid display in each case where no replacement is available. Cancellation of a caller's wait must never become a job stop.

For workspace recovery, persist a typed snapshot and a separate versioned desktop draft containing raw text and its parsing culture. Coalesce pending writes, serialize them per workspace instance and atomically replace the recovery copy only with a newer generation. Flush on orderly close. A crash can lose edits since the last successful write. Restore into a fresh instance, validate again and preserve the last explicit save. Discarding unsaved changes clears the matching recovery copy so it cannot reappear. Never resume or submit jobs from an editor snapshot.

## Verification and rollout

- **Phase 7.** Create Results and the runner boundary when native batch output is ready. Exercise a recording sink with no storage or analysis service. Delay batch zero, force a short buffer, stop one member and verify the shared plan's lifetime.
- **Phase 8.** Connect Storage. Publish with no analysis methods registered. Reopen and inspect in a process with the native library absent. Test registration recovery and concurrent lease pressure.
- **Phase 9.** Connect Analysis. Test the edit above, multiple eligible runs, a missing archive, an unavailable optional histogram and paired comparisons. Verify two editors can reprice the same sample independently.
- **Phase 10.** Wire the desktop at startup. Test reversed replies, closing and reopening during analysis, interrupted recovery writes, export provenance and the existing resize and warmed-edit budgets.

Check project references for cycles and forbidden dependencies in the build. Run the desktop benchmark separately. The proposed interfaces and acceptance checks describe future production work.
