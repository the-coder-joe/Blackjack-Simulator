# Results implementation plan

[Selected design A](mockups/hierarchy.html#results) · [UI scope](UI-Plan.md) · [Requirements](Blackjack-Requirements.md)

Results displays saved runs and lets users reprice wagers. The table below records the original design. See the [UI checklist](UI-Checklist.md) for remaining work, including workspace controls.

## What goes on the page

| Area | First working version | After the first demonstration |
|---|---|---|
| Header | Workspace name, Results and Game setup, Open result, Save, game and player identity, actual sample size and source. | Expanded provenance. |
| Hourly summary | Large expected win, hourly SD, modeled ruin, edge and comparative score. Edit bankroll and original hands/hour. | Spread, metric choices, definitions, uncertainty, detailed statistics and separately labeled fitted results. |
| Profit over time | Expected cumulative profit, zero line, shaded central 90% range, legend and 5th, expected and 95th endpoint values. Select 10, 50, 100 or 500 hours. | Remember horizon per study, inspect a point by keyboard or pointer and open the corresponding calculator. |
| Wagers | Proportional bars, signed pre-bet counts, editable money and signed hourly contributions. Keep +3 easy to reach. | X/Y wagers and exposure, depth bands, locks, fill, detailed table and betting settings. |
| Status and actions | Pending, invalid, missing or unavailable explanations, Undo and retry where appropriate. | Pin, Compare, export and restore preferences. |

Follow A's proportions, type hierarchy and jade palette. Remove the design chooser and example commentary. Keep the game identity above the figures and the full-width ramp below. Start with the existing 1210 × 830 window and test its 1010 × 680 minimum. At compact widths keep the selected cell in view, scroll the ramp horizontally and condense the summary before stacking the plot. Never shrink labels into illegibility.

## Work that can begin in parallel

These are Results implementation and verification tasks.

| Work | Starting point and output | Acceptance |
|---|---|---|
| **O1 · Display state and saved data** | Adapt [SavedRunAnalysis](src/Blackjack.Application/Analysis/SavedRunAnalysis.cs) into one immutable Results display. Add a desktop view model with commands, draft text, last accepted display and revision. Use a recording test implementation plus the current materialized saved-run path. | Load an existing supported archive. Reversed replies, cleared fields and a player switch cannot mix old and new values. No run starts. |
| **O2 · Layout and summary** | Build a Results user control and styles inside Blackjack.Desktop. Bind to a fixture matching O1. Include empty, loading, ready, updating and error presentations. | A first-time viewer can identify the game, player, sample, hourly win, variability and ruin risk without opening anything. Keyboard focus and units remain visible. |
| **O3 · Projection** | Add a small projection operation beside [Calculators](src/Blackjack.Application/Analysis/Calculators.cs) and a dedicated Avalonia plot control. Reuse the terminal interval calculation. Keep data generation independent of pixel size. | For each horizon the final point matches the calculator at 90% coverage. Hovering or the arrow keys show the values at any plotted point, and the plot's accessible name reads them out. Pointer movement and resize request no new data. |
| **O4 · Editable ramp** | Implement editing against application state. Start with one active spot at one depth. Bind the bars, fields and contributions to the same keyed cells. | Edit +3, commit, undo and restore with Escape. Repricing keeps the selected run, focus and scroll. The contribution total reconciles with the summary. |
| **O5 · Tests and measurement** | Extend [analysis checks](tests/Analysis/PricingChecks.cs) and prepare a dedicated Results walkthrough. Record evaluation, archive-read and submission counts. | Repeat the same actions against fixture and real saved data. Verify startup without a result, stale responses, missing coverage and zero work on resize. |

Use a small saved-run example with known expected figures. Use the synthetic HTML only for visual comparison; never ship its numbers as a fallback.

## Shared data and editing rules

- **Identity** includes scenario and revision, player and seats, resolved rules, count and strategy, run IDs, actual size, coverage, precision and completion status. The header always describes the accepted figures.
- **Analysis inputs** include a copied ramp, bankroll, original hands/hour, effective wager constraints and calculator settings. Keep chart horizon separate from the calculator's stopping deadline. Freeze values before background work.
- **Display** includes summary values with units and unavailable reasons, chart points, endpoint figures, ramp cells and available actions. Each cell carries count bounds, depth, spot, bet, lock and contribution scope. Keep raw text and validation errors outside this snapshot.
- **Refresh** the local editor immediately. Advance the revision even for invalid text. Coalesce superseded work. Accept a response only for the current scenario, player, selection and revision. Swap the complete display together. Keep previous figures labeled during invalid edits or failures and disable pinning or exporting the unresolved draft.

| Change | Work required |
|---|---|
| Valid wager | Reprice the same compatible sample once and refresh dependent figures. Keep custom wagers separate from optimization. |
| Bankroll only | Recalculate risk and dependent metrics from the accepted price. Preserve the fixed-wager profit series. |
| Pace | Update time-scaled measures, contributions and projection using the same observations. |
| Projection horizon | Rebuild the series from accepted returns. No pricing, archive read or change to calculator inputs. |
| Window size, scrolling or navigation | Redraw or restore local state only. |
| New game or player | Check compatibility and player coverage before accepting results. Keep explicit pools and pins intact. |

### Two numerical details to test early

1. **Contribution is a share of the whole hour.** Multiply the count's net profit by the requested original hands/hour and divide by total original hands across the sample. Using the count's own hand total would overstate its contribution. Sum before rounding. When a depth band is selected, label all-depth contributions explicitly until band-specific profit is available. Never attribute a joint result to one spot.
2. **The shaded area is an outcome range.** Use the same opportunity pace and joint variance as the production calculator. At time zero all three lines start at zero. At four times the horizon, expected profit quadruples and band half-width doubles. Request 90% explicitly because the calculator defaults to 95%. Share the terminal math without running all inverse calculators for every plotted point. Distinguish this from sampling error and from a path guaranteed to remain inside the band.

## Boundary with Game setup

See the [Game setup plan](completed/Game-Setup-Plan.md). Results must use application data and must not depend on controls owned by another page. Changing a wager reprices the selected compatible sample; it does not submit a simulation.

Results uses the limits saved with the run in the local workspace, or the current setup's limits when a matching result is opened from Game setup. It adjusts example bets to those bounds and validates each edited initial bet per spot. Table limits are outside the simulation configuration, so they don't affect which samples match. A standalone archive opened in another workspace has no table limit metadata.

## Verification

Verify the Results behavior against the chosen design, known reference values and the latency targets in [UI scope](UI-Plan.md#responsiveness-and-live-resizing). Record which functionality has actually been tested.
