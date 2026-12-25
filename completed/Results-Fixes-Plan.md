# Results page fixes plan

Status: built on 2026-12-25. Adapts the team split in the [Game setup build plan](Game-Setup-Build-Plan.md#who-does-the-work).

| Job | Fixes | Builder | Starts |
|---|---|---|---|
| 1 · Player names | Dropdown says "Player 1" | Sol, medium effort | Right away |
| 2 · Graph hover | "Show as table" | Claude Sonnet, high effort | Right away, alongside job 1 |
| 3 · Editing numbers | Enter needed, no sign of change, page jumps | Claude Opus (lead) | After jobs 1 and 2 are merged |
| Review | Jobs 1 and 2 | Terra | As each job finishes |
| Review | Job 3 | Sol | After job 3 |
| Lead | Merge, final checks, screenshots | Claude Opus | Throughout |

The user approved sharing this work with Claude models on 2026-12-25. Jobs 1 and 2 use separate worktrees. Job 3 waits because it changes the same files as job 1. Astra takes over if a delegated job comes back weak twice.

## Job 1 · Player names

**Cause.** Saved results record a player's position, not their name. `ResultsDetails.cs` builds "Player N" from that position.

**Change.** Save the names beside the result in the local workspace, as `RunBetLimits` already does for table limits.

- Have `SetupResolver` return player names in the same order as `Config.Players`. This is seat order, which can differ from the order in the setup.
- Add an optional `RunPlayerNames` map to `WorkspaceSnapshot`, keyed by run ID. Add optional names to `SetupQueueEntry`, frozen when the scenario is queued.
- Capture names when a run starts, so later renames or edits cannot mislabel it. Save them for every finished run. The immediate save in `RelayRunAsync` currently happens only when limits are set.
- Pass names to Results through `ResultsSample`. Use them in the dropdown and in the heading, which also says "Player N".
- When a result is opened as a match from Game setup, use its saved names, then the current setup's names. Matching requires the same players in the same order.
- Otherwise fall back to "Player N". This covers older results and files from another computer.

**Do not** put names in `SimulationConfig`, `PlayerConfig` or the result file. That would break matching of saved results, and older app versions would reject the file.

**Files.** `SetupResolver.cs`, `SetupQueueEntry.cs`, `SetupRun.cs`, `Workspace.cs`, `SetupViewModel.cs`, `SetupViewModel.Queue.cs`, `RunSection.cs`, `SetupView.cs`, `ResultsViewModel.cs`, `Workbench.Results.cs`, `ResultsDetails.cs`, the heading line in `ResultsView.cs`, and `Workbench` callers of `OpenResultRequested`.

**Done when**
- Names are right for a direct run, a repeated run and a queued run, including when seat order differs from setup order.
- They survive a restart, and renaming a player later does not change an old result.
- Older workspaces and results still open.

## Job 2 · Graph hover

- Delete `ResultsProjectionTable` and its uses. Keep the `projection-table` style, because More figures and Breakdown by count use it.
- On hover, show a vertical line at the nearest of the 81 calculated points, a dot on each of the three values, and a small box:

  > **50 hours**
  > Good luck (95th percentile) $4,980
  > Expected $2,650
  > Bad luck (5th percentile) −$1,130

- Draw the box inside the graph and flip it near the edges. It must not move the page or block the pointer. Hide it when the pointer leaves.
- Let the graph take keyboard focus. Left and Right move between points, Home and End jump to the ends, Escape hides the box. Update the accessible name with the selected values. This replaces the table for keyboard and screen reader users.
- Moving the pointer only redraws. It must not recalculate anything.
- Update the O3 accessible table requirement in `Results-Plan.md`.

**Files.** `ResultsPlot.cs`, the three `table` references in `ResultsView.cs`, `Results-Plan.md`.

**Done when** the box matches the values under the graph at the last point, stays readable at the 90-pixel compact height, and works for losing games, all four time ranges, and light and dark.

## Job 3 · Editing numbers

### Update while typing

- Recalculate about 300 ms after the last keystroke. Enter and leaving the field do it immediately.
- Never rewrite the field being typed in. `Update` currently replaces field text with the accepted value, which would turn "75." into "75" mid-edit.
- Treat one visit to a field as one edit, ending at Enter or on leaving. Undo returns to the bet from before the visit, not to each pause. Escape does the same, even if a pause already updated the figures.
- An empty or unfinished number is not an error while typing. Show errors after Enter or on leaving the field.
- One invalid field must not block the others. Apply valid fields and keep the invalid one marked.
- Limit bets to $1,000,000, bankroll to $1,000,000,000 and pace to 10,000 hands per hour, so no entry can break the figures or stretch the cards.
- Cancel the timer when the player or result changes, or on Undo.

### Show what changed

- Briefly tint each figure whose displayed value changed, then fade over about one second. Include the main figures, the values under the graph, each count's contribution and any open details.
- Beside Undo, in space that is always reserved, show the effect of the last edit: **Hourly win $53.00 → $52.56**. This stays visible next to the bets when the main figures are scrolled away.
- Do not tint when opening a result, switching players or changing the time range.
- Add the tint to `Palette.cs` for light and dark.

### Stop the page jumping

**Cause.** `statusText` sits above the cards and appears on every keystroke with "Showing previous accepted figures. Editing…".

- Remove the routine "Editing…" and "Updating…" messages. If a calculation takes over 250 ms, dim the figures until it finishes.
- Show input errors as a red outline, with the message in the reserved line beside Undo. A floating message would cover the neighboring figures.
- Show loading and result errors in reserved space in the heading. Nothing shown while editing may move the cards.

**Files.** `ResultsView.cs`, `ResultsDetails.cs`, `ResultsViewModel.cs`, `Workbench.Results.cs`, `Palette.cs`, and the Results walkthrough files.

**Done when**
- Typing 75 without Enter updates the figures and shows the change.
- "75.50" can be typed with a pause after the point.
- One Undo restores the original bet.
- A bet below the table minimum is marked and the previous figures stay.
- The cards keep the same position before, during and after a valid or invalid edit.

## Final checks

Builders reason through the work and build it, but do not run the test suites. After everything is merged, the lead runs these once:

1. Runner and Storage tests, for names, queue and workspace saving.
2. `--verify-results` and `--verify-setup`, in light and dark.
3. A hands-on check of typing, Undo, Escape and hover at 1210 × 830 and 1010 × 600.

Add only these automated checks: name order and saving, typing without Enter, one Undo per edit, and unchanged card position. Extend the existing walkthroughs instead of adding a new suite.

## Not included

- Breakdown by count stays a table. Only "Show as table" goes.
- Number fields in Game setup are unchanged.
