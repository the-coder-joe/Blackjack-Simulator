# Game setup build plan

> **Archived plan.** Stages 1 through 6 are implemented. Stage 7 release checks remain on the [UI checklist](../UI-Checklist.md#8-help-inspection-and-finishing-checks). The original planning text follows.

[What the page does](Game-Setup-Plan.md) · [Approved look](Game-Setup-Plan.md#approved-look) · [Responsiveness targets](../UI-Plan.md#responsiveness-and-live-resizing)

This plan covers the remaining work, in order. The user approved the mockup layout on 2026-12-24, so stage 2 is under way. Each stage ends with something the user can open and try. Items marked **Decision** are proposals that have not been confirmed.

## Starting point

| Ready and tested | Not built |
|---|---|
| Setup and saved-item models, chart, resolver, editing operations, single run, matching results, adding to a queue | The Game setup page. The app's Game setup button opens an empty area. |
| [Full mockup](../mockups/game-setup.html) with the Evening table and the older light editors | Felt editors with painting in the full mockup |
| Results opens an archive, including running-count results | Opening a finished run from Game setup |

Gaps in the existing code that the page needs filled:

| Gap | Fix | Stage |
|---|---|---|
| The app never saves a workspace, so a setup would be lost on closing | Save and restore the current setup automatically | 2 |
| A problem names a section and player but not a control | Add an optional field name to `SetupIssue` | 2 |
| Adding a saved player with a second-spot count gives them one seat | Also take the next empty seat, or say that none is free | 3 |
| Saved players cannot be reordered | Add a move operation to `SetupEditing` | 3 |
| Queued scenarios can be added and removed but not run | Let `SetupRun` start from a frozen queue entry | 6 |

### Application changes

Agreed on 2026-12-24 after reviewing the application code. Its structure stays as it is. [Details and measurements](../CSharp-Architecture.md#agreed-changes)

| Change | Status |
|---|---|
| Give every new run its own random streams, and add **Rerun with the same cards** | Done |
| Store each queued scenario as one record and drop unused workspace fields | Done |
| Reprice Results from a compact result | Done |
| Filter match lookup by game | Done |
| Run the queue from the application code | Stage 6 |

## Stage 0 · Protect the work

The first commit holds the project as it stood when this plan was written. Build output is ignored. Work on a branch from then on and commit at the end of each stage.

## Stage 1 · Finish the mockup

1. Replace the light strategy and counting editors in the full mockup with Felt.
2. Add the Paint switch, play buttons and eraser to the strategy chart. Add play, count and direction to painting on Deviations.
3. Make the count strip, soft 17 switch, saving and Back work with the mockup's existing rules.
4. Put card tags, count type and insurance on one Count page. Keep rounding, deck estimate and every starting count, which the look study left out.
5. When counting is set to None, clear count-based entry and second-spot settings, as the code already does. Offer Undo in the message that appears, in place of the current error and button.

**Done when** the existing mockup checks and new painting checks pass at both window sizes, and **the user approves the layout**. Nothing below starts before that.

## Stage 2 · Page shell, Table and Run

The first real use: choose rules, run the default player and see it on the Results page.

| Piece | Work |
|---|---|
| **State** | One view model holds the current setup, library, resolved result and problems. Every change replaces the setup, resolves it again and updates only affected controls. |
| **Shell** | Section list, bottom bar, problem list and focus on the control that fixes a problem. Players shows a plain summary of the default player until stage 3. |
| **Table** | Every field in the plan. Keep typed text visible while it is invalid, and block Run. |
| **Run** | Amount, advanced options, progress, Stop and save, Stop and discard, View saved result, View results. |
| **Application** | The three stage 2 [application changes](#application-changes). |
| **Saving** | Restore the last setup at startup. Save shortly after each change and on closing. Report a file that cannot be read and leave it untouched. |

- **Decision:** the app keeps one current setup. Naming and switching between workspaces comes later.
- **Decision:** one simulation runs at a time. Closing the window during a run asks whether to save or discard it.
- Look up matching results in the background and ignore answers for an older setup.
- Pass the analyzed player's position when opening a result. Otherwise Results can show a different recorded player.

**Done when** a run started from the page opens in Results with the right player, a changed setup during the run does not affect it, the setup survives a restart, and:

- Two runs of one setup deal different cards, can be combined, and give a comparison with an error estimate. **Rerun with the same cards** gives an identical result.
- The compact result matches the full calculation, including error estimates. Changing a wager on a 100-million-round result meets the 50 ms target.
- A one-player, 500-million-round result with every recording option on opens in Results.
- A workspace saved in the earlier format still opens.

## Stage 3 · Players

1. **Evening table.** Seat positions, felt, printed rules, dealer and the line joining two spots. Seats are real buttons over a drawn background, so keyboard and screen readers work.
2. **Seat actions.** Click to add or open. Drag from the tray or between seats. The menu and keyboard offer every drag action.
3. **Player panel.** Counting, strategy, hands and entry, results to record. Beside the table when wide and over it when narrow.
4. **Saved players.** Tray, modified marker, Update, Save as new, Reset, rename, reorder and blocked delete with a replacement.
5. **Library file.** Load at startup and save after each library change. Keep the previous file if saving fails.

**Done when** the plan's acceptance items for seats and saved players pass by mouse and by keyboard at both window sizes with seven seats filled.

## Stage 4 · Strategy chart

1. Build one **chart grid** used by both editors. It handles tabs, arrow keys, drag, Shift-click, selection and painting, and knows nothing about strategies or counts.
2. Create the squares once and update only those that change. Painting must keep up with the pointer.
3. Add the Felt side panel, soft 17 preview and scope, changed marks, resets and eraser.
4. Edit a draft. Save, Save as new and Back use the plan's rules. Leaving with unsaved changes asks first.
5. One drag of the brush is one Undo step. **Decision:** Undo works within the open editor only.

**Done when** the shared-strategy acceptance item passes, painting skips plays a square cannot use, and an edit limited to one soft 17 rule leaves the other unchanged.

## Stage 5 · Counting editor

1. **Count** page: tags under cards, balance, count type, rounding, deck estimate, starting counts and insurance.
2. **Deviations** page on the shared grid: numbers on squares, side panel, count strip and painting.
3. Overlap errors, "no effect" notes and the warning after changing tags or count type. **Decision:** the warning lasts until dismissed or the editor closes, and is not saved.
4. The strip shows the first-choice play at each count. It follows the resolver's rule for several deviations and starts from the player's current strategy.

**Done when** the strip agrees with the simulator for a square that has a basic change and two deviations, including both sides of each threshold, and Knock-Out runs and opens in Results.

## Stage 6 · Queue and remaining limits

1. List, remove and run queued scenarios, using a queue runner in the application code. They run in order, one at a time, and a failure does not stop the rest. Show which one failed.
2. Done early: the fixed-rounds warning is in place and the cut warning held for 1 to 8 decks and a card-heavy strategy. See [Validation](../Validation.md#cards-left-at-the-cut).
3. Large results: **Done.** The previously failing three Standard players at 1 billion rounds and one player recording everything at 500 million both save and open for every player through the Results page's compact loader. Three players recording everything at 1 billion rounds also save and open. See [validation](../Validation.md#large-selected-player-results-loads-2026-12-2425) for timings, resource peaks and scope; no warning was needed for these tested cases.

**Done when** a queued scenario gives the same result as a direct run with the same seed, streams and batch size, and each new warning has recorded evidence.

## Stage 7 · Final checks

Run the full acceptance list, keyboard and screen reader checks, 100% to 200% display scaling and the response targets during a real run. Update the packaged Windows preview, README and [parity audit](../Parity-Audit.md).

## How the desktop code is organized

| File in `src/Blackjack.Desktop/Views/Setup` | Responsibility |
|---|---|
| `SetupViewModel.cs` | Current state, changes, resolving, saving and the active run |
| `SetupView.cs` | Section list, bottom bar and problems |
| `TableSection.cs`, `RunSection.cs`, `PlayersSection.cs` | One section each |
| `SeatTable.cs`, `PlayerPanel.cs` | Evening table and side panel |
| `ChartGrid.cs` | Shared grid, selection and painting |
| `SetupEditor.cs`, `EditorParts.cs` | Shared editor behaviour and side panel parts |
| `StrategyEditor.cs`, `CountEditor.cs` | Editors built on the grid |
| `QueueSection.cs`, `SetupViewModel.Queue.cs` | Run queue |

Rules stay in `Blackjack.Application`. The page never repeats a legality check, reach count or resolver rule. Results keeps its own state, and only a result ID and player position pass between the pages.

## Testing

- **Rules:** extend the Runner checks for every change to the application code.
- **Page:** add a `--verify-setup` walkthrough beside the existing `--verify-results`. It drives the real window, saves one screenshot per main screen and uses a temporary data folder. Keep it to one pass through each main flow, under about 30 s.
- **Speed:** record the response targets with the chart open during a real run, starting in stage 4. Fix a miss before moving on.
- **Review:** compare each stage with the mockup and get one independent code review before the user tries it.

## Who does the work

OpenAI subagents do the delegated work, so that OpenAI usage runs out before Claude usage. The user prefers to work with a Claude model as the lead.

| Who | Work |
|---|---|
| **Luna** | Small, clear jobs: repetitive edits, running checks and collecting results |
| **Terra** | Visual work: Avalonia page layout and controls, visual fixes, screenshots and the `--verify-setup` walkthrough. Also routine code |
| **Sol** | Main coding: application code, view model, saving, Runner checks and work across several parts of the app |
| **Astra** | Takes over when Terra or Sol hands back weak work twice or gets stuck, or when a mistake could corrupt results. Approved by the user; say so when using it |
| **Lead model (Claude)** | Short task briefs, decisions, combining the work, visual and final checks, and user updates |

- Give each subagent a whole piece of a stage, the exact files it owns and the checks it must pass. Name the few files to read so it does not explore the whole project.
- Run pieces in parallel only when they touch different files. Return problems to a subagent unless the fix is a few lines.
- Use one independent review per stage, by a model that did not write the code: Sol reviews Terra's work and Terra reviews Sol's.
- If OpenAI usage runs out, tell the user, then continue with Sonnet.

## Known limits to show clearly

- Results cannot edit wagers for a player with two spots or without a count. The page should say so when that player is chosen for analysis. Extending Results is separate work.
- Early surrender uses a fixed policy, and the built-in chart assumes the dealer checks for blackjack.
- The [first-version exclusions](Game-Setup-Plan.md#not-in-the-first-version) still apply.

## Decisions

Confirmed on 2026-12-24: make the first Git commit, painting is a switch that starts off, setting counting to None clears count-based settings with an Undo, and the full mockup's layout.

Also confirmed on 2026-12-24:

| Decision | Choice |
|---|---|
| Workspaces | One current setup, saved automatically |
| Closing during a run | Ask to save or discard |
| Queue | Run in order, one at a time, and continue after a failure. Show which one failed |
| Running again | Deals new cards, even with the same seed. **Rerun with the same cards** is a separate option |
| Application structure | Keep one application project |
| Run size | 100 million rounds by default, always adjustable |
| Backup | A GitHub repository at some point. Ask before creating or pushing it |

The user knows basic Hi-Lo and wants to explore deviations and other counts. After stage 5, consider a sourced starter list of Hi-Lo deviations and a guided comparison of plain play, insurance, deviations and Knock-Out.
