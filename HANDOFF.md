# Blackjack Simulator continuation

## Start here

Continue backend work in this checkout. The user wants a reliable simulator, eventual CVCX feature coverage, efficient use of tokens and concise explanations of significant decisions. Prefer Terra for focused engineering and Luna for small independent checks when delegation is available. Keep the next thread small by reading only the files relevant to the current milestone. Do not repeat long benchmarks by default.

**Protect the working tree.** The first commit was made on 2026-12-24. Files on disk may be newer than the last commit. Check status before editing. Do not clean, reset, delete or overwrite the checkout. The published ZIP contains binaries, not a source backup.

The first 16 milestones produced a working Windows preview. The remaining goal is backend correctness, scale and feature coverage. [Implementation-Plan.md](Implementation-Plan.md) gives the roadmap. [Parity-Audit.md](Parity-Audit.md) maps 161 requirements to evidence and gaps. Reconcile claims against the live code. The audit is a snapshot. For example, [Analysis-Plan.md](Analysis-Plan.md), `SavedRunAnalysis.cs` and `Pricing.cs` already contain follow-on work on grouped standard errors. Inspect tests and verify the implementation before treating STAT-08 as missing or complete.

## Current user priority — Game setup page

The user has moved on to the Game setup page. Follow [Game-Setup-Build-Plan.md](Game-Setup-Build-Plan.md). Stages 1 to 5 and the run queue are built and merged into `game-setup-page`. The full walkthrough (`--verify-setup`) and the Runner pass there as of 2026-12-24. The large-result check in stage 6 and the final checks in stage 7 remain. The backend assignments below remain open.

## First assignment — Phase 18, verify uncertainty

Start with [Analysis-Plan.md](Analysis-Plan.md), the STAT-08 row of [Parity-Audit.md](Parity-Audit.md), and `tests/Analysis/PricingChecks.cs`. Check the formulas against independent hand calculations for win fraction, hourly rate, edge and comparative SCORE. Include mixed wagers, watched rounds, zero denominators, uneven groups and comparisons with shared samples. Check both materialized and streamed pricing. Distinguish comparative SCORE from optimized benchmark SCORE. Update the audit only for verified behavior.

## Phase 17 evidence and limits

The backend now spills accepted batches to disk and streams BJARCHV2 validation, import and offline pricing. Use `Pricing.EvaluateAsync(repository, runId, playerId, ramp)` or `SavedRunAnalysis.EvaluateAsync(repository, runId, inputs)` for large samples. See [Validation](Validation.md#storage-and-recovery) for reproduction and measured peaks. Native Release passed 17/17 tests. The solution, Runner, Storage and Analysis built, and the managed suites and an old V2 offline fixture passed.

Read [Storage](Storage.md#working-memory-and-disk) before changing limits. Replay and directory metadata still fit within the V2 manifest. Large archives can exceed the 256 MiB selection budget of materialized `OpenAsync`, which the desktop and pooled analysis still use. The runner waits for group outcomes before publishing each successful scenario. The ten-billion-round throughput run was never archived. The preview ZIP predates these source changes.

## Subsequent backend milestones

| Order | Scope | Evidence to require |
|---|---|---|
| 18 | Reconcile current analysis changes with Analysis-Plan.md and STAT-08. Verify win fraction, hourly rate, edge and comparative SCORE uncertainty. | Hand-calculated leave-one-group-out fixtures, zero/undefined denominators, uneven groups, mixed wagers, watched rounds and same-sample comparisons. Distinguish comparative score from optimized benchmark SCORE. |
| 19 | Independent engine validation and rule coverage. Check short-deck, delayed-dealer liability, surrender, doubling, insurance and Hi-Lo frequencies by count. | Separate scripted settlement expectations from statistical checks. The existing count oracle independently counts exposed cards but uses engine settlements. Match external rules, penetration, strategy and rounding before comparing. |
| 20 | Counting, strategy and participation gaps. Review COUNT, PLAY and SEAT rows. Prioritize side-count betting adjustments, richer tags and conversion controls, composition-specific decisions and explicit approximation limits. | Native decisions, managed transport, saved identity and deterministic replay. Reject unsupported combinations clearly. |
| 21 | Optimizer and risk validation. Exercise chip constraints, depth bands, locked cells, two-spot covariance and benchmark scaling. | Brute-force small problems, measure gaps on larger cases and label bounded solutions. Verify results on held-out samples. Document the fixed-ramp diffusion assumptions. |
| 22 | Reconcile the full audit, then desktop polish and release qualification. | Update IDs with test evidence, repeat desktop and packaging checks, verify keyboard/locale/scaling, and test on a clean Windows machine. Keep proprietary datasets, bonus inventories and vendor-specific parity open until authorized reference material is available. |

## Reproduction shortcuts

**Do not run tests after every change.** Finish the work, be confident in it, then run the relevant tests once. Reuse one build folder per checkout, because a new one means a full rebuild. Add few new tests. For UI work use the matching switch (`--players-only`, `--strategy-only`, `--count-only`, `--queue-only`) instead of the full `--verify-setup`.

Run from the repository root in x64 PowerShell. Use Visual Studio 2022 C++ tools and .NET 10. Single-node builds avoided intermittent MSBuild failures. Run builds sequentially and wait for exit status.

```powershell
$cm = '.\build\tools\cmake\data\bin'
& "$cm\cmake.exe" -S . -B build/native -G "Visual Studio 17 2022" -A x64
& "$cm\cmake.exe" --build build/native --config Release -- /m:1 /nr:false
& "$cm\ctest.exe" --test-dir build/native -C Release --output-on-failure
foreach ($project in 'BlackjackSimulator.slnx','tests/Runner','tests/Storage','tests/Analysis') {
    dotnet build $project -c Release -m:1 -nr:false -p:NuGetAudit=false -p:UseSharedCompilation=false -v:q
    if ($LASTEXITCODE) { throw "Build failed for $project" }
}
dotnet tests/Runner/bin/Release/net10.0/Runner.dll
dotnet tests/Analysis/bin/Release/net10.0/Analysis.dll
$store = 'build/store-' + [guid]::NewGuid().ToString('N')
$test = 'tests/Storage/bin/Release/net10.0/Storage.dll'
dotnet $test save $store build/native/Release/blackjack_native.dll
if ($LASTEXITCODE -eq 0) { dotnet $test offline $store }
```

If the local CMake tools are absent use CMake and CTest from PATH. Production analysis lives under `src/Blackjack.Application/Analysis`. The separate `Blackjack.Prototype` project is the synthetic prototype. Update [Data-Contracts.md](Data-Contracts.md) for boundary changes. Avoid unrelated UI changes while working on storage.

## Previous evidence

- The previous milestone recorded 17 native tests, managed runner, storage and analysis checks and a Windows desktop walkthrough passing. These results predate any further working-tree edits. Rebuild before relying on them.
- [Validation.md](Validation.md) includes the performance protocol. The 10-billion-round result predates ledger reuse. The optimized billion-round run took 54.9 seconds and reproduced the earlier digest. This is local throughput evidence only.
- The previous Windows preview is in `build/packages/Blackjack-x64/Blackjack-x64.zip`. The extracted preview passed `build/release-check/walkthrough.txt`. Build output is ignored and may be absent in another checkout. See [packaging/README.md](packaging/README.md) and [README.md](README.md).

At each milestone, update this file with the next concrete task, tests actually run and unresolved issues. Avoid copying the whole prior conversation into the next thread.
