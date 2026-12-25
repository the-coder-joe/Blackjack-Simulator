# Theme plan

Dark mode first, then felt colors. Part 1 is built. Part 2 is not started. Each stage ends in its own commit. [Game setup in dark](mockups/dark-game-setup.html) · [Results in dark](mockups/dark-results.html)

## What you will get

A **Theme** button in the top bar, next to Open result file, with two independent choices:

| Choice | Options | Stage |
|---|---|---|
| Appearance | Light, Dark | 1–4 |
| Felt | Green, Blue, Burgundy | 5–6 |

Changes apply immediately and are remembered. Any felt works in light or dark.

## Before starting

This work is on the `color-themes` branch in its own worktree. It sits on a commit marked TEMP, a snapshot of work that was still uncommitted on `game-setup-page`. When that work lands, move only the theme commits onto it with `git rebase --onto game-setup-page <TEMP commit> color-themes`, and rerun the walkthroughs.

## Part 1 · Dark mode

Built on 2026-12-25. Every color is named once in [Palette.cs](src/Blackjack.Desktop/Views/Palette.cs) with its light and dark value. Switching changes the shared brushes in place, so the custom-drawn table, chart and graph follow without extra code. Add `--dark` to a `--verify-setup` or `--verify-results` command to check dark mode.

### Stage 1 · Agree the look

Make a dark version of the Game setup mockup and a Results page mockup. Settle the colors here, where changes are cheap.

- Pages and panels become very dark green-gray. Raised panels are slightly lighter than the page.
- The felt, playing cards and strategy chart keep their colors. The felt gets a visible edge so it does not merge into the dark page.
- The current green, `#006B53`, is too dark to read as text or lines on a dark page. It becomes two colors: a fill for buttons and a lighter green for text, lines and focus rings.
- Warnings and losses stay amber and red, with dark backgrounds and lighter text.
- Outlines stay quiet in dark mode. Selection and focus rings on the felt are a softer gold (`#CEB882`) and slightly thinner than in light mode. Control and seat borders are dimmed to match. Outlines should be easy to spot without glaring.

**Approved** on 2026-12-25, with the bright outlines toned down.

### Stage 2 · Name the colors, with no visible change

- Capture the current screens with the existing `--verify-setup` and `--verify-results` walkthroughs.
- Add one file with colors named by purpose, such as page, panel, line, text, muted text, accent fill, accent text, warning and loss. Keep the felt colors in a separate group for Part 2.
- Point the three style files, `Workbench.axaml` and the C# views at those names. Split "white" by purpose: panel, playing card, or text on a green button.
- Replace the fixed brushes in `SetupStyles.cs` and `ResultsView.cs` with ones that follow the theme. Selected and warning states move from code to styles where that is simpler.
- Merge near-identical pale greens only where the difference is not noticeable.

**Done when** light mode matches the captured screens, apart from any merged pale greens, and no colors are typed directly into the app views. The performance prototype window is excluded.

### Stage 3 · Dark colors and live switching

- Add the approved dark values and remove the forced light setting from `App.axaml` and `Workbench.axaml`.
- Redraw the custom graphics on a change: `ResultsPlot`, the seat table and the strategy squares. `ResultsPlot` also caches colored labels, which must be cleared.
- Check the standard controls the app does not fully restyle: drop-down lists, scroll bars, tooltips, text selection, disabled controls and the "already open" window.
- Check text boxes and lists on the felt separately. They currently share the light page's styles.

**Done when** every screen can switch both ways while open, with no leftover light areas.

### Stage 4 · Picker, saved choice and checks

- Add the Theme button, usable by keyboard and named for screen readers.
- Save the choice in `preferences.json` in the app's data folder, separate from game setups. Load it before the window opens to avoid a white flash. A missing or damaged file falls back to Light without blocking startup.
- Add a `--dark` option to the walkthroughs so each one can run in light and dark.
- Add an automatic contrast check of the named color pairs: at least 4.5:1 for normal text and 3:1 for large text and focus rings. Control borders are left out because the current light ones are already fainter than 3:1.

**Done when** both walkthroughs pass in light and dark, the choice survives a restart, and you have tried it.

## Part 2 · Felt colors

### Stage 5 · Agree the blue and burgundy looks

Mock up both on the seat table and the strategy chart, in light and dark.

The chart is the main risk. Its Stand, Split and unchanged squares are greens chosen for green felt, Hit is a red-brown that could disappear on burgundy, and Surrender is a purple close to blue. The action colors should stay the same on every felt, so adjust the felt shade or square edges first.

Mocked up on 2026-12-25 in the same pages as dark mode, using their Felt button: [Game setup](mockups/dark-game-setup.html) and [Results](mockups/dark-results.html). The colors are in [felt-colors.css](mockups/felt-colors.css). Choices to approve:

- Hit, Stand, Double, Split and Surrender keep the same colors on every felt. Neutral squares (play as its total, and squares without deviations) follow the felt.
- Gains stay green and losses red on every felt. Buttons, selections and the profit graph follow the felt.
- Card backs match the felt. Gold details stay.

**Done when** you approve both, and every action is easy to tell apart on each felt.

### Stage 6 · Build them

- Give each felt its own set of colors, with light and dark accent values. Switching felt swaps that set and leaves Appearance alone.
- Add Felt to the Theme menu and the saved preferences.
- Replace the fixed green felt color expected by `Workbench.EditorDiagnostics.cs`.
- Run the contrast check on all six combinations. Run the full walkthroughs on green, and capture the seat table, chart and Results page for the others.

**Done when** all six combinations pass and adding a fourth felt needs only a new color set and a menu entry.

## Decisions

Confirmed on 2026-12-25:

| Question | Answer |
|---|---|
| Default appearance | Light. Dark is chosen from the Theme button, and the app does not follow Windows. |
| How far a felt color reaches | The felt, top bar, buttons and page tints all change. |
| Order | Dark mode before the other felt colors. |

Still a proposal: gold details stay on every felt.

## Not included

Custom user-made colors, exported HTML reports and the performance prototype window.
