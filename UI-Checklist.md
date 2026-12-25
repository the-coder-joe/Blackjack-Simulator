# Remaining desktop UI

This checklist began at `dba15e3`. Queue status was refreshed for the 1.0 review. Only Game Setup and Results have established page designs. Other headings group tasks without deciding where they go.

The [requirements audit](Application-Requirements-Audit.md) predates the counting editor merge. The current branch includes tags, running and true count, all four rounding choices, deck estimation, starting counts, insurance and the deviation grid. The basic strategy editor, player seating, direct run, stop and save, discard and repeat are also present. Separate worktrees are excluded.

## 1. Game Setup and run queue

**Design decision** — When a simulation is running and you are setting up the next one, how much of the queue should stay visible?

- [x] Queue a frozen setup, show basic rules, player count and size, remove waiting jobs, run the queue and flag running and failed jobs.
- [ ] Show the seed and additional frozen settings, distinguish saved and stopped jobs, and open a completed result while later jobs continue.
- [x] Add elapsed time, rounds per second, estimated time remaining, CPU use and a low-priority option to existing progress controls.
- [ ] Later, select combinations of decks, rules, player counts and cuts. Preview the number of runs and any single-deck overrides before submitting.
- [ ] Allow penetration entry in cards, percent dealt and fractional decks. Show equivalent cards dealt and left, including rounding.

## 2. Wagers and optimization

**Design decision** — How should the same count show your wager, the recommended wager and a second spot without losing the readable bars you have today?

- [x] Set table minimum and maximum bets in Game setup. Show the saved limits and validate original bets in Results.
- [ ] Edit base unit, spread, chip increment and individual spot limits for optimization. Include flat betting.
- [ ] Set target risk, Kelly fraction and forced minimum. Show defaults, reset and a clear explanation when the constraints conflict.
- [ ] Compare custom, ideal and chip-rounded bets and their resulting performance. Select the rounding method and label bounded optimizer results.
- [ ] Edit both spots, show when the second is active and report combined initial exposure and risk.
- [ ] Lock individual wagers, fill down by double-click or Enter twice and preserve locks during recalculation.
- [ ] Edit separate ramps by shoe depth and see combined results. Requires a pricing path that supports depth bands.

## 3. Results and charts

**Design decision** — Which numbers should you always see, and which should appear only when you inspect a result?

- [x] Switch among recorded players.
- [ ] Inspect full rules, seats, count, strategy revision, sample size, run identity and completion status.
- [x] Add a count breakdown with frequency, hands, edge, standard error, wagers and hourly contribution. Distinguish empty bins from zero edge and show how extreme counts are grouped.
- [ ] Add standardized SCORE, which needs the bet optimizer.
- [x] Add average bet, win in units, per-hand SD, DI, N₀, certainty equivalent and its ratio to win rate. Keep comparative score distinct.
- [x] Show sampling uncertainty beside estimates, separately from the range of future outcomes on the profit chart.
- [ ] Inspect a chart point by pointer or keyboard, remember the horizon and carry the selected values into a calculator.
- [ ] Choose visible summary metrics, arrange optional widgets and restore the default layout.

## 4. Saving, reopening and comparing

**Design decision** — When you reopen a study, what should be immediately visible about the original result and the changes you made?

- [ ] Create, name, save, copy and reopen workspaces with their selected runs, bets, bankroll, pace, preferences and comparison baseline.
- [ ] Pin a result, change a wager and compare both versions side by side. Show differences and whether the samples are shared or independent.
- [ ] Switch strategies, cuts and table sizes while holding other assumptions fixed. Indicate when a saved match exists, a new run is needed or an estimate is being used.
- [ ] Select compatible runs to combine, explain exclusions and identify pooled results.
- [ ] Browse and sort saved runs and presets by name, date and strategy. Show preset source, rules and actual sample size.
- [ ] Extend file import with startup import, duplicate handling, rename, backup, export and removal.

## 5. Calculators

**Design decision** — Should a calculation open beside the result you are exploring, or should you work with several calculations together?

- [ ] Start from the selected ramp or manual win rate and SD. Keep units, pace, assumptions and impossible targets visible.
- [ ] Risk of ruin with no limit, a time limit, a profit goal, or both.
- [ ] Probability of reaching a goal before ruin, with or without a deadline. Show unresolved probability when time expires.
- [ ] Outcome interval, profit target for a chosen probability and probability of an observed result or more extreme outcome. Include the observed marker and shaded tail.
- [ ] Required bankroll for a timed success target or an eventual ruin limit, plus required hands to reach an outcome probability.

These four groups cover all [twelve calculators](Blackjack-Requirements.md#calc). Results already shows modeled unlimited ruin and a fixed 90% projection.

## 6. Reports and exports

**Design decision** — Which comparisons do you want to explore interactively and which do you want to save or share?

- [ ] Rank compatible runs by SCORE and show why other results were skipped.
- [ ] Plot up to four strategies by penetration, step one card at a time and compare fixed versus refitted bets. Show crossings and missing cuts.
- [ ] Provide summary, betting and detailed game-by-penetration comparison tables.
- [ ] Export labeled spreadsheet data, print or capture the current view and preview a diagnostic package before sharing.

## 7. Advanced setup options

**Design decision** — Which advanced controls deserve permanent space in the existing editors?

- [ ] Participation by depth, abandonment, return delays, last entry, exit restrictions, shuffle on departure and table-search time.
- [ ] Clearly labeled estimates for back-counting, departure and constant two-hand play. Explain unsupported combinations and offer direct simulation.
- [ ] Fractional and color-specific tags, side counts, custom divisors and segments, estimation basis and minimum divisor, TKO conventions and half-count grouping.
- [ ] Deck-specific index sets, named deviations, running-count exceptions, resplit decisions, composition exceptions and fractional insurance rules.
- [ ] Multi-select and range deletion in saved configuration lists, with affected-player and replacement information.
- [ ] Exposed burns, historical table presets and verified bonus rules when supported.

## 8. Help, inspection and finishing checks

- [ ] Finish [Game setup acceptance](completed/Game-Setup-Plan.md#acceptance), including shared strategy edits and saved item identity. Record the results in the [audit](Parity-Audit.md).

- [ ] Add a hand-by-hand trace with visible cards, count, depth, chosen rule, wager and settlement.
- [ ] Explain unfamiliar metrics, unavailable options and calculation assumptions in context. Provide guided setup and printable help.
- [ ] Review empty, pending, invalid, unavailable and failed states. Preserve the last valid display and explain recovery.
- [ ] Verify keyboard navigation, screen readers, non-color cues, decimal commas, currency, compact windows and 100–200% scaling.
- [ ] Check live resizing, chart painting and wager feedback during a simulation against the [response targets](UI-Plan.md#responsiveness-and-live-resizing).

## Scope and dependencies

Several items also need engine work, saved-data changes or verified preset data. In particular, advanced participation, bonus rules, estimates and the preset library cannot be completed through UI work alone. Online viewing, companion services and external casino data are outside this desktop list.

[Game Setup plan](completed/Game-Setup-Plan.md) · [Results plan](Results-Plan.md) · [Full requirements](Blackjack-Requirements.md)
