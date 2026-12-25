# C# application architecture

How the C# code is organized, as of 2026-12-24. [Application workflows](Application-Plan.md) · [Data contracts](Data-Contracts.md) · [Game setup build plan](Game-Setup-Build-Plan.md)

**Decision (2026-12-24):** keep one application project. An earlier version of this document proposed seven projects joined by service interfaces. One desktop app with one storage system and one simulator does not need them. Split a project out only when a second program or implementation needs it.

## Projects

| Project | References | Owns |
|---|---|---|
| Blackjack.Application | Contracts, Analysis (unused, can be removed) | All rules, runs, storage and calculations. No Avalonia types |
| Blackjack.Desktop | Application, Contracts | Views, view models, typed text and startup |
| Blackjack.Contracts, Blackjack.Analysis | Contracts has none. Analysis uses Contracts | The synthetic `--prototype` benchmark only. Production analysis is in `Blackjack.Application/Analysis` |

If the unused Analysis reference is removed, give Desktop a direct one so the prototype still builds.

## Inside the application project

| Area | Owns | Must not |
|---|---|---|
| `Setup` | Saved items, editing, resolving a setup into a frozen `SimulationConfig`, starting a run, the queue | Hold window state |
| `NativePlan`, `SimulationRunner` | Native calls, workers, batch order, stopping | Know about setups or files |
| `Storage` | Archives, the search catalog, publishing, recovery | Calculate results |
| `Analysis` | Pricing, calculators, projections, optimization | Start a simulation |
| `Workspace` | The saved setup, queue and pins, matching, comparisons | Copy simulation data |

Use concrete classes and pass dependencies through constructors. Add an interface when there is a second implementation. The page never repeats an application rule.

## Rules that hold everywhere

- **Running and analyzing are separate.** Only an explicit Run or queue action starts a simulation. Changing a bet never does.
- **Runs are frozen at the start.** Later edits to a setup or saved item cannot reach a run, a queued scenario or a saved result.
- **Late answers are ignored.** A view model applies a reply only if it still matches the current setup or selection.
- **Work stays off the UI thread**, including file access and native calls.
- **A result's identity is its run ID.** Matching may offer another result but never replaces a pinned one.

## Agreed changes

Not built yet. The build plan says [when each is done](Game-Setup-Build-Plan.md#application-changes).

### New cards for every run

Each new run gets its own range of random streams. The range must not overlap any saved, queued or active run, whatever their seeds, because combining and comparing check streams.

- A queued scenario reserves its range when it is added.
- **Repeat exactly** reuses a saved run's seed, first stream, batch size and amount. The seed alone no longer reproduces a run.
- Results already saved from stream 0 stay usable on their own. Those that share streams still cannot be combined or compared with error estimates.

### Compact result for Outlook

Outlook loads every shoe-depth row and then ignores depth. Add an operation that reads one player's archive in batches and keeps totals by statistical group and count. Outlook reprices from those totals.

- Prices, frequencies and error estimates must equal the full calculation.
- Bets that vary by depth, and calculations that need the full distribution, still use the archive.
- Discard the totals when another result or player opens.

| Measured on 2026-12-24, one player | Now |
|---|---|
| 100 million rounds, Standard, each wager change | 500 to 760 ms. The [target](UI-Plan.md#responsiveness-and-live-resizing) is 50 ms |
| 1 billion rounds, Standard, each wager change | 625 to 710 ms |
| 500 million rounds, all recording options | Does not open. Reading from disk works but takes 4 to 5 s |
| Rows in the 100 million result | 1,337,885, or 13,706 without depth |

These used 16 workers and a warm process. The speed of the compact version is not yet known.

### One record per queued scenario

Replace `Queue` and `QueueMetadata` with one list. Each entry holds the name, frozen inputs, seed, first stream and amount. Remove `SummaryMetrics`, `ChartMetric` and `ActivePlayer` in the same workspace format change. Workspaces saved by the current setup view model must still open.

The application runs the queue: in order, one at a time, continuing after a failure and reporting which one failed. The page only shows it.

### Faster match lookup

Every setup change loads the summary of every saved run, which took 161 ms with 200 runs. Filter by the game ID already indexed in the catalog first. This runs in the background, so it is not urgent.

## Failures and recovery

- Invalid input names the field. No matching result is a normal answer, not an error. A failed read names the file.
- Keep the last valid figures on screen, labeled, when a new calculation fails.
- A failed save must never publish half a result or damage the previous file. Write to a temporary file, then replace.
- Report a file that cannot be read and leave it untouched.
- Restoring a workspace never starts a simulation.
