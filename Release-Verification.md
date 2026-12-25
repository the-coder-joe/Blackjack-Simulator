# Windows 1.0.0 verification · 2026-12-25

**Rebuild and qualify the installer before publishing.** The original 1.0.0 build reproduced the three failures below. The source fixes described here postdate that installer.

The original review covered `658414d` with the local packaging, icon and desktop changes subsequently committed in `35a4e6b`.

## Fixes and regression checks

| Issue | Complexity | Behavior after the fix |
|---|---|---|
| Damaged queue | Low | Restore checks entries before rendering. An omitted queue loads as empty. Invalid queues trigger recovery without overwriting the bad file. Ten cases covered both the presence and absence of an older valid workspace. |
| Excessive worker count | Low to medium | The desktop and runner enforce 1–64 workers. Automatic selection also respects the cap. Jobs with a known batch count avoid excess workers. Runner tests cover extreme values and one- and two-batch jobs. |
| Unreadable library | Medium to high | Library editing is disabled after a load failure. Ordinary setup changes still save. Failed library writes block dependent workspace writes, and success notices wait for persistence. Recovery checks cover retry and reopen. |
| Cancellation and publication | High | Discard can interrupt a lock wait before publication. Once the final save begins, the UI shows Saving and prevents discard. Writer lock waits time out after five seconds. The `--verify-setup <folder> --run-lock-only` walkthrough covers cold and warm catalogs, retry, closing and queued work. |

The checks below describe the original release candidate. The old installer hash does not identify a build containing these fixes.

## Original reproductions

Use disposable data folders for each check.

1. **Startup crash.** Put `{"SchemaVersion":2,"Id":"e736d7b3-e24e-461c-8b4c-269018926471","Queue":[null]}` in `workspaces/e736d7b3-e24e-461c-8b4c-269018926471.bjworkspace` under an empty test folder. Run `Blackjack.Desktop.exe --verify-setup <folder> --queue-only`. [RestoreWorkspace](src/Blackjack.Desktop/Views/Setup/SetupViewModel.cs) accepts the file. [UpdateQueue](src/Blackjack.Desktop/Views/Setup/QueueSection.cs) throws an unhandled NullReferenceException during window construction. Validate the queue and its entries before accepting the snapshot. Retest with a missing, null and damaged queue, with and without an older valid workspace. Preserve unreadable files and explain recovery.
2. **Lost edits after a library read failure.** Start with invalid JSON in `setup-library.json`. The view model warns on load and keeps the damaged file. A probe against the published assemblies added a strategy through UpdateLibrary and awaited SaveNowAsync. The strategy count went from one to zero after reopening. The same check with a healthy library retained one. [WriteFiles](src/Blackjack.Desktop/Views/Setup/SetupViewModel.cs) skips the library while the [editor](src/Blackjack.Desktop/Views/Setup/SetupEditor.cs) reports success. Block library changes until recovery or save to a recoverable copy. Verify that the workspace cannot retain references to unsaved items. Update [CheckRecovery](src/Blackjack.Desktop/Views/Setup/SetupStateChecks.cs), which currently expects the new strategy to disappear.

3. **Discard and close can stall on a storage lock.** Hold `runs/.blackjack-writer.lock` exclusively in a scratch repository, start a run, request discard and release the lock after 1.2 seconds. The probe stayed in Stopping for the full wait in both cases. A cold catalog then finished as Discarded with zero archives. A one-shoe run with a warm catalog finished as Saved with one archive. [Publication](src/Blackjack.Application/Storage/RunPublication.cs) deliberately completes accepted results, but the UI still offers discard. [AcquireWriter](src/Blackjack.Application/Storage/RunRepository.cs) has no timeout and [window close](src/Blackjack.Desktop/Views/Workbench.Setup.cs) waits for completion. Allow cancellation before publication, show a distinct saving state once committed, and bound lock waits with a clear recovery message.

## Additional risks from code review

- [Library and workspace saves](src/Blackjack.Desktop/Views/Setup/SetupViewModel.cs) are separate. Exercise an interrupted replacement between writes and verify that a player still resolves after restarting.
- Test an unwritable data directory and a damaged [SQLite catalog](src/Blackjack.Application/Storage/RunRepository.cs). Verify that users can recover intact archives and resume running jobs.

## Evidence

| Check | Observed result |
|---|---|
| Fresh x64 MSVC Release | All 10 native CTest cases passed. Five collector repeats per mode gave identical aggregates. The native DLL imported only KERNEL32.dll directly. |
| .NET 10 Release | Solution built. One AVA2003 warning in [setup diagnostics](src/Blackjack.Desktop/Views/Workbench.SetupDiagnostics.cs). Analysis, Runner and Storage passed, including forced disk spill, save and reopen. |
| Engine replay | Runner checked 832,266 rounds across 98 rule profiles. Reference checked 13 worked hands and 217,149 rounds across 300 random games. |
| Extended statistical validation | `Validation 1000000 all` exited 0 with seed 20261223. The six-deck S17 baseline differed from the reference by 1.40 standard errors. Held-out fits and bankroll diagnostics completed. The latter used 87,117,692 rounds from two million shoes and 40,000 paths per row. Risk remains an approximation. |
| Independent optimizer checks | Of 2,000 small problems, 1,482 were proven optimal, 427 had bounded answers and 91 had no legal ramp. No feasible risk limit was missed. Five bounded answers fell short of the optimum by up to 2.099%. |
| Published desktop | Both `--verify-setup` and `--verify-results` exited 0. The checks exercised theme persistence, running, partial save, discard, queue, restart, player switching, wager limits, repricing, undo and stale replies. |
| Windows package | The first publish encountered a locked Avalonia DLL. The [packaging script](packaging/Package-Windows.ps1) succeeded in an isolated source copy under x64 PowerShell. The published desktop DLL matched the walkthrough build. The 53,641,166-byte installer matched its SHA-256 sidecar, `39A6566272DD0E2585822AD662811B9102F94BC2FDBFA0D8AD19A77476974412`. |

## Before shipping

Repeat the failures above as regression tests and run the [validation suites](Validation.md) from the final release commit. Install on clean Windows 10 and 11 x64 systems without development runtimes. Launch normally, save a custom setup and result, reinstall, reopen both, uninstall and verify retained data. Complete the [keyboard, accessibility, locale, display scaling and live resizing checks](UI-Checklist.md#8-help-inspection-and-finishing-checks). Those checks remain unverified. The installer is unsigned.
