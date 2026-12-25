# Application requirements audit

24 December 2026 · `game-setup-page` at `3027c2e` · [Requirements](Blackjack-Requirements.md) · [Desktop scope](UI-Application-Requirements.md)

**46 of 161 requirements are met at the implementation level.** Of the other 115, 61 are partial, 29 have underlying functionality without the required desktop access, 16 are open and 9 need external verification. The 16 open items include all four companion features. Excluding companion features and the nine verification tasks leaves **46 met, 61 partial, 29 backend only and 12 open** across 148 reference and engineering items. Items vary greatly in effort.

The useful path today is to configure a table, assign players, edit basic play, run or reopen a matching sample, then edit a supported single-spot wager in Results. The [worked example](Blackjack-Requirements.md#the-central-design-decision) first breaks at comparing the original and edited ramps side by side. A change to the cut can be matched in Setup. A second spot can be simulated, but its wagers cannot be edited in Results. Export and restoration of the comparison are still missing from that workflow.

## How to read this audit

- **Met** means the requested behavior is implemented at its intended layer, including desktop access for user actions. Internal dealing and statistical invariants do not need a separate UI. This is a source assessment, not release sign-off.
- **Partial** means a usable subset exists or a material part of the requested behavior remains unproven.
- **Backend only** means the main calculation or engine option exists but the app lacks the necessary controls or presentation. Some also need managed transport and tests.
- **Open** means the requested capability is absent or no adequate evidence was found.
- **Verify** covers the nine baseline verification tasks. They need independent examples, inventories or build-specific evidence.

Each ID links to its original acceptance check. Section links point to implementation or test evidence. Only integrated code counts. The separate counting editor and queue worktrees are excluded. [Parity-Audit.md](Parity-Audit.md) is the older backend inventory. Its claims about unplanned setup and missing page tests are obsolete.

## What to finish first

1. **Finish Game Setup** (COUNT-01, PLAY-08, SIM-01, SIM-05). Integrate count and deviation editing, check a changed basic cell with two thresholds against actual decisions, then compare queued and direct results under identical streams. Verify one failed job leaves the next runnable. A queue alone does not supply the full batch selector.
2. **Complete the worked example** (FLOW-04/05/08, BET-02/06/09, REPORT-09). Preserve a baseline, change +3 from $50 to $75 on the same sample, compare, export and reopen. Move the cut from 78 to 77 and require a match or rerun. Enable two-spot wagers with combined exposure and covariance.
3. **Make existing analysis accessible** (BET, STAT, CALC). Start with count frequency, edge, uncertainty and custom versus optimized wagers. Reuse the tested calculations for dedicated calculator inputs and outputs. Keep comparative score distinct from optimized SCORE.
4. **Qualify the release** (SIM-02, QA). Test large saved archives through the current compact path, benchmark real edits and resizing, and close the independent comparison gaps. Treat historical presets, vendor verification and online integrations as separate work.

## Evidence and limits

- Built `tests/Analysis` in Release with `-m:1 --no-restore` and ran its DLL successfully during this review. [Pricing](tests/Analysis/PricingChecks.cs), [calculator and optimizer](tests/Analysis/CalculatorChecks.cs), [projection](tests/Analysis/ProjectionChecks.cs) and [workspace](tests/Analysis/WorkspaceChecks.cs) checks passed. These tests cover fixtures, not all requirements in their sections.
- Reviewed source and existing diagnostics for [Setup](src/Blackjack.Desktop/Views/Workbench.SetupDiagnostics.cs), [Players](src/Blackjack.Desktop/Views/Workbench.PlayersDiagnostics.cs), [strategy](src/Blackjack.Desktop/Views/Workbench.EditorDiagnostics.cs) and [Results](src/Blackjack.Desktop/Views/Workbench.ResultsDiagnostics.cs). No fresh GUI, native, Runner, Storage, reference or long benchmark run in this audit.
- [Recorded reference results](tests/Reference/README.md) report exact agreement on 758,079 standard and 28,774,304 randomized rounds. The implementations share specifications. Earlier archives using early surrender or delayed dealing may replay differently after the fixes. Check engine version before using them as baselines.
- [Validation](Validation.md) documents earlier whole-result memory failures. [Compact loading](src/Blackjack.Application/Analysis/CompactSample.cs) is now used in Results. Old thresholds cannot establish current limits. No installed vendor build or proprietary archive was inspected.
- For release, record fixture, expected and observed values, tolerance, build and outcome by ID as specified in [sign-off](Blackjack-Requirements.md#definitions). Keep the original checklist unchanged until that evidence exists.

## Coverage by area

| Area | Met | Partial | Backend only | Open | Verify | Total |
|---|---:|---:|---:|---:|---:|---:|
| [FLOW](#flow) | 4 | 5 | 0 | 0 | 0 | 9 |
| [GAME](#game) | 8 | 4 | 0 | 1 | 0 | 13 |
| [RULE](#rule) | 14 | 2 | 0 | 1 | 2 | 19 |
| [COUNT](#count) | 3 | 8 | 6 | 0 | 0 | 17 |
| [PLAY](#play) | 5 | 4 | 3 | 3 | 0 | 15 |
| [SEAT](#seat) | 2 | 1 | 6 | 2 | 0 | 11 |
| [SIM](#sim) | 6 | 5 | 0 | 0 | 0 | 11 |
| [BET](#bet) | 1 | 7 | 1 | 0 | 0 | 9 |
| [STAT](#stat) | 2 | 6 | 2 | 0 | 0 | 10 |
| [CALC](#calc) | 0 | 2 | 10 | 0 | 0 | 12 |
| [LIB](#lib) | 0 | 4 | 0 | 3 | 2 | 9 |
| [REPORT](#report) | 0 | 8 | 1 | 2 | 1 | 12 |
| [LINK](#link) | 0 | 0 | 0 | 4 | 0 | 4 |
| [QA](#qa) | 1 | 5 | 0 | 0 | 4 | 10 |
| **Total** | 46 | 61 | 29 | 16 | 9 | 161 |

## FLOW

[Workbench.axaml.cs](src/Blackjack.Desktop/Views/Workbench.axaml.cs) · [Workbench.Results.cs](src/Blackjack.Desktop/Views/Workbench.Results.cs) · [ResultsView.cs](src/Blackjack.Desktop/Views/ResultsView.cs) · [SetupViewModel.cs](src/Blackjack.Desktop/Views/Setup/SetupViewModel.cs) · [Workspace.cs](src/Blackjack.Application/Workspace.cs)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [FLOW-01](Blackjack-Requirements.md#L53) | Start from a library result or a new simulation. | Met | Existing matches, imported archives and newly saved runs all open through SelectResultsRun. The preset catalog is a separate gap under LIB-01. |
| [FLOW-02](Blackjack-Requirements.md#L57) | Keep the overall results and count table visible while editing parameters. | Partial | Summary and count wagers stay together for bankroll and pace edits. Add spread controls and the full statistical count table. |
| [FLOW-03](Blackjack-Requirements.md#L61) | Update dependent outputs automatically after a valid change. | Met | Results reprices a valid one-spot wager and refreshes summary, ruin and projection. The walkthrough checks +3 without a new run. |
| [FLOW-04](Blackjack-Requirements.md#L65) | Switch between compatible strategies while holding conditions fixed. | Partial | Workspace pins exist. Add a desktop strategy switch that preserves all comparison assumptions. |
| [FLOW-05](Blackjack-Requirements.md#L69) | Restore simulation and analysis preferences between sessions. | Partial | Setup and its library autosave. Results initializes fresh inputs on open. Add named copies, saved bets, selected runs and baseline restoration. |
| [FLOW-06](Blackjack-Requirements.md#L74) | Recover when a reopened file lacks the last used deck and rule selection. | Met | Opening an archive selects its recorded player and actual configuration instead of applying the preceding deck choice. |
| [FLOW-07](Blackjack-Requirements.md#L78) | Identify the active data, rule profile, strategy version and sample size on screen. | Partial | Header shows decks, H17/S17, DAS, cut, player, hands, precision, signal and short run ID. Expose full rules and strategy revision. |
| [FLOW-08](Blackjack-Requirements.md#L82) | Classify every edit as reprice, select saved data, approximate or rerun. | Partial | Matching, repeat and reprice paths exist. Explain all edit outcomes and distinguish supported estimates from direct runs. |
| [FLOW-09](Blackjack-Requirements.md#L86) | Preserve the last valid scenario during incomplete edits. | Met | Draft errors block invalid work. Results retains accepted values and restores edits with Escape. Setup diagnostics exercise invalid fields. |

## GAME

[TableSection.cs](src/Blackjack.Desktop/Views/Setup/TableSection.cs) · [SeatTable.cs](src/Blackjack.Desktop/Views/Setup/SeatTable.cs) · [cards.cpp](src/Blackjack.Native/cards.cpp) · [cards_test.cpp](tests/cards_test.cpp) · [table_test.cpp](tests/table_test.cpp)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [GAME-01](Blackjack-Requirements.md#L94) | Support 1, 2, 4, 6 and 8 decks. | Met | Table offers 1, 2, 4, 6 and 8 decks. Shoe construction uses the selected size. |
| [GAME-02](Blackjack-Requirements.md#L98) | Shuffle a finite shoe and draw without replacement. | Met | Finite shoe shuffle and draw logic preserves the physical cards in cards_test. |
| [GAME-03](Blackjack-Requirements.md#L102) | Retain suit, color, rank and blackjack value separately. | Met | Native cards retain rank and suit independently of point value. Custom color tags are a separate COUNT-02 issue. |
| [GAME-04](Blackjack-Requirements.md#L106) | Use a cut card expressed as cards left at the start of a round. | Met | Table takes cards left. Native table logic checks the cut between rounds. |
| [GAME-05](Blackjack-Requirements.md#L110) | Accept penetration as cards, percent and half-decks, plus quarter-decks for single deck. | Partial | Cards left is editable. The percent and deck equivalents describe cards remaining. Add dealt-percent and fractional-deck entry with explicit rounding. |
| [GAME-06](Blackjack-Requirements.md#L114) | Offer single-deck games dealt for a fixed number of rounds. | Met | Fixed rounds is selectable independently of the cut. Validation documents short-shoe limits. |
| [GAME-07](Blackjack-Requirements.md#L118) | Evaluate up to 105 card-by-card penetration points where applicable. | Partial | PenetrationReport uses real saved cuts. Add a viewer for stepping through a 105-point series and test it without redealing. |
| [GAME-08](Blackjack-Requirements.md#L122) | Simulate heads-up and multiplayer conditions and switch among stored variants. | Partial | Seat editing and multiplayer runs work. Add switching among stored table-size variants while holding other assumptions fixed. |
| [GAME-09](Blackjack-Requirements.md#L126) | Provide historical multiplayer presets for archive comparisons. | Open | Supply documented historical three- and four-player defaults by deck group. |
| [GAME-10](Blackjack-Requirements.md#L130) | Specify occupied seats, focal seat and the play of surrounding players. | Met | Seat table, saved player settings and analysis selection determine occupants, order and focal player. |
| [GAME-11](Blackjack-Requirements.md#L134) | Track every card location and each player's information separately. | Met | Native observer histories track public reveals separately. The count oracle checks exposed-card arithmetic. |
| [GAME-12](Blackjack-Requirements.md#L138) | Define burn, exposure, hole-card reveal and all-players-finished behavior. | Partial | Burn count and dealer sequencing exist. Exposed burns and the full reveal policy are outside current setup. |
| [GAME-13](Blackjack-Requirements.md#L142) | Handle impossible depths or shoe exhaustion explicitly. | Met | Setup validates depth and warns about exhaustion. Engine failure stops an unsafe deal. See the cut trials in Validation. |

## RULE

[TableSection.cs](src/Blackjack.Desktop/Views/Setup/TableSection.cs) · [round.cpp](src/Blackjack.Native/round.cpp) · [round_test.cpp](tests/round_test.cpp) · [README.md](tests/Reference/README.md)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [RULE-01](Blackjack-Requirements.md#L150) | Batch all 16 combinations of soft 17, doubling after splits, late surrender and resplitting aces. | Partial | Four switches are independent. Add one batch producing and checking all 16 profiles. |
| [RULE-02](Blackjack-Requirements.md#L154) | Support dealer hit or stand on soft 17 (H17 and S17). | Met | Soft 17 control maps to dealer draw logic. Round fixtures distinguish soft and hard totals. |
| [RULE-03](Blackjack-Requirements.md#L158) | Allow configurable double restrictions and a single-deck override within a mixed batch. | Partial | Hard totals and soft doubling are configurable. Add the deck-specific override inside a mixed submission. |
| [RULE-04](Blackjack-Requirements.md#L162) | Switch double after split (DAS) independently. | Met | Dedicated DAS switch and legal fallback logic. |
| [RULE-05](Blackjack-Requirements.md#L166) | Switch resplit aces (RSA) independently of other pairs. | Met | RSA has a separate toggle and shares the configured hand cap. |
| [RULE-06](Blackjack-Requirements.md#L170) | Configure pair eligibility, resplit limit and draws after splitting aces. | Met | Table exposes unlike tens, maximum hands and hitting split aces. Native split rules enforce them. |
| [RULE-07](Blackjack-Requirements.md#L174) | Handle hit, stand, double, split, surrender and insurance in legal order. | Met | Round phases handle actions, extra stakes and card draws. Round fixtures and reference comparisons exercise ordering. |
| [RULE-08](Blackjack-Requirements.md#L178) | Revalue multiple aces and distinguish a natural from all other 21s. | Met | Hand totals revalue aces. The round code distinguishes split 21 from a natural. |
| [RULE-09](Blackjack-Requirements.md#L182) | Support no surrender, late surrender, early surrender and permitted multi-card surrender. | Met | Table exposes early and late masks, after-split and multi-card choices. Short-deck advice is a separate PLAY-03 gap. |
| [RULE-10](Blackjack-Requirements.md#L186) | Verify available surrender restrictions by dealer upcard and after splitting. | Verify | Check the exact standalone surrender combinations against a specified build. |
| [RULE-11](Blackjack-Requirements.md#L190) | Support American hole-card dealing with dealer blackjack checks. | Met | American peek and pre-check insurance are wired through dealer sequence and round settlement. |
| [RULE-12](Blackjack-Requirements.md#L194) | Support delayed dealer second card with four liability policies. | Met | Delayed dealing exposes all four liability choices. Reference notes document a correction to unnecessary dealer draws. |
| [RULE-13](Blackjack-Requirements.md#L198) | Keep original, split, doubled and busted stakes separately until final settlement. | Met | Native hand and spot ledgers distinguish original, split and doubled exposure through settlement. |
| [RULE-14](Blackjack-Requirements.md#L202) | Configure blackjack payout separately from wins on ordinary hands. | Met | Table offers 3:2, 6:5, even and custom payout ratios. Ordinary 21 settles separately. |
| [RULE-15](Blackjack-Requirements.md#L206) | Allow insurance decisions including a player-blackjack-only restriction. | Met | Insurance offers all, disabled and naturals-only eligibility. Round settlement handles the side stake. |
| [RULE-16](Blackjack-Requirements.md#L210) | Settle insurance, surrender, wins, pushes and losses on a net-profit basis. | Met | Net settlement records wins, losses, pushes, surrender and insurance separately. |
| [RULE-17](Blackjack-Requirements.md#L214) | Support the 14 standard bonus options as selectable rules. | Open | No selectable set of 14 bonus rules. Implement qualifying hands, exclusions and payout precedence. |
| [RULE-18](Blackjack-Requirements.md#L218) | Inventory bonus names, eligibility, amounts and interactions. | Verify | Obtain the bonus inventory and write positive, near-miss and interaction fixtures. |
| [RULE-19](Blackjack-Requirements.md#L222) | Reconcile all actions to one round ledger. | Met | Round events and ledgers reconcile supported settlements, including hands that bust. Bonus coverage stays open separately. |

## COUNT

[SetupEditor.cs](src/Blackjack.Desktop/Views/Setup/SetupEditor.cs) · [SetupModels.cs](src/Blackjack.Application/Setup/SetupModels.cs) · [SetupResolver.cs](src/Blackjack.Application/Setup/SetupResolver.cs) · [strategy.hpp](src/Blackjack.Native/strategy.hpp) · [count_oracle_test.cpp](tests/count_oracle_test.cpp)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [COUNT-01](Blackjack-Requirements.md#L230) | Create custom card tags and use balanced or unbalanced systems. | Partial | Hi-Lo and Knock-Out are selectable. Custom integer tags exist in SetupModels but EditCount is empty on this revision. |
| [COUNT-02](Blackjack-Requirements.md#L234) | Allow multilevel, fractional and color-sensitive counting. | Partial | Native fractional and face tags exceed the managed integer tag editor model. Add Halves and color-specific round trips. |
| [COUNT-03](Blackjack-Requirements.md#L238) | Configure the initial running count (IRC) by deck count and support zero-based offsets. | Partial | Knock-Out has deck-specific starting values. Expose custom IRC and offset editing and test shifted thresholds. |
| [COUNT-04](Blackjack-Requirements.md#L242) | Apply each exposed tag exactly once, in time order. | Met | Count observer updates on public reveals. The independent tag oracle matched 1,383 rounds in the recorded test. |
| [COUNT-05](Blackjack-Requirements.md#L246) | Support an ace side count for the documented strategy variants. | Partial | Native side counts exist. Connect ace surplus or deficit to a distinct betting signal and test independence. |
| [COUNT-06](Blackjack-Requirements.md#L250) | Handle true-counted unbalanced systems including TKO and its alternative method. | Partial | Segment math exists. Add both TKO conventions, persisted assumptions and known-shoe fixtures. |
| [COUNT-07](Blackjack-Requirements.md#L254) | Use running count (RC) directly or convert to true count (TC). | Met | Hi-Lo uses true count and Knock-Out running count. Setup resolves the signal for collection and wagers. |
| [COUNT-08](Blackjack-Requirements.md#L258) | Define divisors, multipliers and lookup tables by custom deck segments. | Backend only | Native count segments support factors and lookup. Expose editable segment tables and persistence. |
| [COUNT-09](Blackjack-Requirements.md#L262) | Support full-, half- and quarter-deck divisors independently of estimation accuracy. | Backend only | Native divisor units are separate from estimation. Add the independent unit selector to setup. |
| [COUNT-10](Blackjack-Requirements.md#L266) | Estimate remaining decks from discards so cards on the table may be excluded. | Backend only | Native discard basis exists. Connect it to saved settings and setup controls. |
| [COUNT-11](Blackjack-Requirements.md#L270) | Offer exact-card, quarter-, half- and full-deck estimation with selectable rounding and a minimum divisor. | Partial | Estimation steps and native minimum exist. Expose step, rounding and minimum together and check the last segment. |
| [COUNT-12](Blackjack-Requirements.md#L274) | Distinguish cards seen, cards dealt and cards discarded as estimation bases. | Backend only | CountDepth distinguishes seen, dealt and discarded. Expose the basis choice in setup. |
| [COUNT-13](Blackjack-Requirements.md#L278) | Support floor and truncation toward zero for positive and negative counts. | Backend only | Strategy resolver supports floor and truncate. Let users select the mode and check negative examples in the editor. |
| [COUNT-14](Blackjack-Requirements.md#L282) | Include nearest with ties toward positive infinity and nearest with ties to even. | Backend only | Both nearest tie policies are encoded. Add the desktop choice and signed boundary examples. |
| [COUNT-15](Blackjack-Requirements.md#L286) | Separate pre-bet, insurance and in-hand count snapshots. | Met | Table captures count signals at distinct betting and decision phases. Later reveals cannot change an earlier wager. |
| [COUNT-16](Blackjack-Requirements.md#L290) | Retain half-count detail in compatible floored or truncated runs and switch to whole counts instantly. | Partial | Raw and rounded signals exist. Add instant regrouping and prove half-to-whole equivalence around zero. |
| [COUNT-17](Blackjack-Requirements.md#L294) | Keep outlying counts and sparse buckets visible. | Partial | Tail counts are retained at ramp ends. Show sparse-bin frequencies and unavailable edges explicitly. |

## PLAY

[StrategyEditor.cs](src/Blackjack.Desktop/Views/Setup/StrategyEditor.cs) · [StrategyPlays.cs](src/Blackjack.Application/Setup/StrategyPlays.cs) · [strategy.cpp](src/Blackjack.Native/strategy.cpp) · [strategy_test.cpp](tests/strategy_test.cpp)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [PLAY-01](Blackjack-Requirements.md#L302) | Create, name, duplicate, edit, save and restore strategies including built-ins. | Met | StrategyEditor supports rename, save as new, shared edits and reset to built-in. Walkthrough covers shared and private changes. |
| [PLAY-02](Blackjack-Requirements.md#L306) | Support multi-selection and range deletion in strategy and configuration lists. | Open | Single-item deletion and square selection exist. Add multi-select and range deletion to saved configuration lists. |
| [PLAY-03](Blackjack-Requirements.md#L310) | Provide rule-aware basic strategy independent of count deviations. | Partial | Basic play can ignore deviations and adapts to rules. Reference notes identify omitted one- and two-deck early-surrender exceptions. |
| [PLAY-04](Blackjack-Requirements.md#L314) | Edit hard totals, soft totals and pairs against every dealer upcard. | Met | ChartGrid edits hard, soft and pair cells with legal fallback chains. Trace presentation is tracked in QA-01. |
| [PLAY-05](Blackjack-Requirements.md#L318) | Store different H17 and S17 decisions in the same strategy. | Met | Separate H17 and S17 edits, preview and scope are covered by editor diagnostics. |
| [PLAY-06](Blackjack-Requirements.md#L322) | Group index sets by deck count for unbalanced systems. | Backend only | Native variants have deck bounds. Add managed grouping and mixed-batch selection tests. |
| [PLAY-07](Blackjack-Requirements.md#L326) | Select full indices, Illustrious 18, Sweet 16 and Fab 4 where appropriate. | Open | Supply verified full and abbreviated index sets and check split-ten and surrender differences. |
| [PLAY-08](Blackjack-Requirements.md#L330) | Edit a deviation's action, threshold, comparison direction and fallback. | Partial | Decision predicates and fallbacks exist. The integrated desktop has no editable deviation grid yet. |
| [PLAY-09](Blackjack-Requirements.md#L334) | Permit selected hit-or-stand decisions to use RC within a TC system. | Backend only | Native running-signal overrides exist. Expose per-cell RC exceptions inside TC strategies. |
| [PLAY-10](Blackjack-Requirements.md#L338) | Separate initial split and resplit deviations. | Backend only | Strategy origin distinguishes split hands. Add independent initial split and resplit controls. |
| [PLAY-11](Blackjack-Requirements.md#L342) | Store at least 100 composition-specific exceptions in each of five categories. | Partial | Native composition predicates exist. Add managed editing and round-trip 500 entries across five categories. |
| [PLAY-12](Blackjack-Requirements.md#L346) | Allow fractional insurance indices by deck count, player total or exact cards. | Partial | Setup uses integer insurance thresholds. Add fractional comparisons by deck, total and composition before rounding. |
| [PLAY-13](Blackjack-Requirements.md#L350) | Support the Color of Blackjack insurance adjustment independently of its betting schedule. | Open | Implement the independent Color of Blackjack insurance adjustment and isolate it from bets. |
| [PLAY-14](Blackjack-Requirements.md#L354) | Define priority among exact cards, rule-specific cells, index tests and fallback actions. | Met | Native priority and legality resolution use fallback actions. Strategy fixtures exercise conflicts. |
| [PLAY-15](Blackjack-Requirements.md#L358) | Freeze the actual strategy used by each run. | Met | Frozen specifications preserve the strategy used by an existing run across later library changes. |

## SEAT

[PlayerPanel.cs](src/Blackjack.Desktop/Views/Setup/PlayerPanel.cs) · [Simulation.cs](src/Blackjack.Application/Simulation.cs) · [table.cpp](src/Blackjack.Native/table.cpp) · [table_test.cpp](tests/table_test.cpp)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [SEAT-01](Blackjack-Requirements.md#L366) | Simulate one hand, two simultaneous hands or a count-triggered switch between them. | Met | PlayerPanel supports one, two and count-triggered second spots. Table execution shares the dealer and shoe. |
| [SEAT-02](Blackjack-Requirements.md#L370) | Support play-all, watching before entry, leaving play and abandoning observation. | Partial | Entry, leave and initial play state are editable. Add separate abandonment of observation. |
| [SEAT-03](Blackjack-Requirements.md#L374) | Set distinct entry, exit and observation thresholds by shoe depth. | Backend only | Native depth bands exist. Add per-depth entry, exit and abandonment controls to PlayerConfig and setup. |
| [SEAT-04](Blackjack-Requirements.md#L378) | Permit or forbid returning to a shoe and specify a minimum delay. | Backend only | Native re-entry and delay policies exist. Expose both and persist the waiting interval. |
| [SEAT-05](Blackjack-Requirements.md#L382) | Prevent new entry beyond a second cut point. | Backend only | Native last-entry boundary exists. Add a second cut that blocks new entrants only. |
| [SEAT-06](Blackjack-Requirements.md#L386) | Offer unrestricted exit or block exit after a push, a win or push, or a loss or push. | Backend only | Native prior-outcome restrictions exist. Expose the choices and explain mixed two-spot outcomes. |
| [SEAT-07](Blackjack-Requirements.md#L390) | Optionally force a shuffle on departure. | Backend only | Native shuffle-on-exit exists. Add a player option and verify the reset through the application. |
| [SEAT-08](Blackjack-Requirements.md#L394) | Charge a configurable search delay when changing tables. | Backend only | Native search rounds exist. Connect the delay to setup and disclose idle time in analysis. |
| [SEAT-09](Blackjack-Requirements.md#L398) | Offer an estimated departure adjustment distinct from the entry threshold. | Open | Add a distinct estimated departure threshold with recalculated win rate and SCORE. |
| [SEAT-10](Blackjack-Requirements.md#L402) | Offer a labeled quick estimate for back-counting or constant two-hand play. | Open | Add labeled estimates, reject invalid combinations and offer direct simulation. |
| [SEAT-11](Blackjack-Requirements.md#L406) | Track watched, played and idle rounds, original hands and split hands separately. | Met | Activity and result rows separate dealer opportunities, original hands and split hands. Idle opportunities enter round moments. |

## SIM

[RunSection.cs](src/Blackjack.Desktop/Views/Setup/RunSection.cs) · [SimulationRunner.cs](src/Blackjack.Application/SimulationRunner.cs) · [RunArchive.cs](src/Blackjack.Application/Storage/RunArchive.cs) · [SetupRunChecks.cs](tests/Runner/SetupRunChecks.cs) · [aggregation_test.cpp](tests/aggregation_test.cpp)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [SIM-01](Blackjack-Requirements.md#L414) | Let users select a batch of decks, rule combinations, table sizes and penetrations without fixing a bet spread. | Partial | RunGroupAsync and frozen queue entries exist. Add desktop batch selection, execution and a large catalog test. |
| [SIM-02](Blackjack-Requirements.md#L418) | Support workloads of at least two billion rounds per simulation. | Partial | Ten billion rounds ran without archiving. CompactSample now streams selected data. Demonstrate two billion through save, reopen and reprice with recorded resource use. |
| [SIM-03](Blackjack-Requirements.md#L422) | Offer parallel execution with selectable threads, a hardware recommendation and CPU usage. | Partial | Workers can be automatic or manual. Add live CPU usage to Run and validate recommendations across machines. |
| [SIM-04](Blackjack-Requirements.md#L426) | Allow low-priority background runs. | Partial | Background runs permit editing. Explicit low OS priority is unconfirmed. |
| [SIM-05](Blackjack-Requirements.md#L430) | Show progress, throughput, elapsed time and estimated completion. Publish scenarios independently. Offer Stop and save, Cancel and discard, and restart. | Partial | Run shows progress, save early, discard and repeat. Add elapsed time, throughput, ETA and independent queued failure recovery. |
| [SIM-06](Blackjack-Requirements.md#L434) | Record seed, random generator, engine version, settings and worker streams. | Met | Saved run identity includes stream configuration. Repeat exactly and replay diagnostics check reproducibility under matching engine behavior. |
| [SIM-07](Blackjack-Requirements.md#L438) | Compress completed batches and open them directly in the standard viewer. | Met | Compressed archives import through Open result. Results loads compact samples. Large-run qualification is separate under SIM-02. |
| [SIM-08](Blackjack-Requirements.md#L442) | Store observations, sums and squared net returns by pre-bet count, depth and hand configuration. | Met | Coverage selects recorded players and optional data. Aggregates preserve count, depth, activity and moments for repricing. |
| [SIM-09](Blackjack-Requirements.md#L447) | Keep the covariance of simultaneous hands or equivalent joint-round data. | Met | Joint products retain shared-dealer covariance. Pricing tests cover joint returns. |
| [SIM-10](Blackjack-Requirements.md#L451) | Validate cache compatibility before reuse. | Met | Setup match resolution and pricing enforce compatible identities and coverage. A changed deal requires matching data. |
| [SIM-11](Blackjack-Requirements.md#L455) | Preserve dependence between rounds for uncertainty calculations. | Met | Grouped estimates use shared samples for paired differences and reject invalid overlap. See PricingChecks and WorkspaceChecks. |

## BET

[ResultsViewModel.cs](src/Blackjack.Desktop/Views/ResultsViewModel.cs) · [Optimization.cs](src/Blackjack.Application/Analysis/Optimization.cs) · [CalculatorChecks.cs](tests/Analysis/CalculatorChecks.cs)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [BET-01](Blackjack-Requirements.md#L463) | Set the spread, base unit, chip step and original hands per hour. | Partial | Results edits hands per hour and money wagers. Expose spread, base unit, flat betting and chip step together. |
| [BET-02](Blackjack-Requirements.md#L467) | Allow an explicit table maximum and per-spot betting constraints. | Backend only | OptimizationSettings enforces bounds. Add per-spot inputs, aggregate exposure and conflicts to Results. |
| [BET-03](Blackjack-Requirements.md#L471) | Accept bankroll, target risk of ruin, Kelly fraction and a forced minimum wager. Default risk to 13.5%. | Partial | Bankroll is editable. Add target risk, Kelly fraction, forced minimum and a visible 13.5% reset. |
| [BET-04](Blackjack-Requirements.md#L475) | Show exact wagers in units that maximize DI under the selected spread alongside wagers rounded to the chosen chip increment. | Partial | Continuous and chip searches exist. Label bounded results, show both ramps and verify larger constrained optima. |
| [BET-05](Blackjack-Requirements.md#L479) | Offer four wager simplification methods and identify the rational option. | Partial | Four ChipMethod choices exist. Surface the rational choice and compare results under identical constraints. |
| [BET-06](Blackjack-Requirements.md#L483) | Display custom and optimal bets and their results side by side. | Partial | Analysis prices both ramps. Add side-by-side columns and keep the optimized result fixed during custom edits. |
| [BET-07](Blackjack-Requirements.md#L487) | Fill wagers down by double-clicking or pressing Enter twice. Preserve frozen bets across recalculations. | Partial | Optimizer honors frozen cells. Add locks and both fill shortcuts to the editor. |
| [BET-08](Blackjack-Requirements.md#L491) | Optimize and customize separate ramps by shoe depth, then combine their risk and performance. | Partial | Depth optimization has fixtures. Compact pricing rejects depth ramps. Add a compatible data path, editor and combined display. |
| [BET-09](Blackjack-Requirements.md#L495) | Reweight stored results by count after simulation when bets change. | Met | Supported wagers reprice the same sample using linear and squared weights without redealing. Two-spot editing remains separate. |

## STAT

[ResultsView.cs](src/Blackjack.Desktop/Views/ResultsView.cs) · [Pricing.cs](src/Blackjack.Application/Analysis/Pricing.cs) · [PricingChecks.cs](tests/Analysis/PricingChecks.cs)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [STAT-01](Blackjack-Requirements.md#L503) | Show running or true count frequency, player edge and standard error by count. | Partial | Count statistics exist in analysis. Results bars show hourly contributions. Add frequencies, edges and sampling errors with empty-bin handling. |
| [STAT-02](Blackjack-Requirements.md#L507) | Report average initial stake and initial bet advantage (IBA). | Partial | Results displays player edge. Add average initial wager alongside it and document the initial-stake denominator. |
| [STAT-03](Blackjack-Requirements.md#L511) | Show hourly win in units and money and standard deviation per hand and per hour. | Partial | Hourly dollar win and SD are visible. Add unit win and individual-hand dispersion. |
| [STAT-04](Blackjack-Requirements.md#L515) | Compute actual risk of ruin from the selected bankroll and implemented bets. | Met | Results computes modeled ruin from the priced custom ramp and bankroll. Keep model assumptions visible when adding chip optimization. |
| [STAT-05](Blackjack-Requirements.md#L519) | Report DI, comparative c-SCORE equal to DI squared and standardized SCORE separately. | Partial | Comparative score is shown. Display DI and optimized standardized SCORE separately with their assumptions. |
| [STAT-06](Blackjack-Requirements.md#L523) | Report N₀, the number of rounds where expected profit equals one standard deviation. | Backend only | CalculatorChecks verifies 10,000 rounds for the worked example. Expose N₀ with units. |
| [STAT-07](Blackjack-Requirements.md#L527) | Show certainty equivalent (CE) and its ratio to win rate. | Backend only | Worked CE and ratio both equal 0.5 in CalculatorChecks. Add display, risk preference and undefined explanations. |
| [STAT-08](Blackjack-Requirements.md#L531) | Report standard errors for win percentage, win rate and SCORE. | Partial | Grouped errors cover win fraction, rate and fixed-ramp SCORE. Expose units and distinguish fixed-fit error from refitting uncertainty. |
| [STAT-09](Blackjack-Requirements.md#L535) | Combine count bins using weighted first and second moments, including zero returns for skipped rounds when reporting per round. | Met | Pricing combines weighted moments and includes skipped opportunities in per-round results. Mixed-wager checks passed. |
| [STAT-10](Blackjack-Requirements.md#L539) | Load the selected ramp’s win rate and SD into calculators or allow manual inputs. | Partial | PriceResult and manual ReturnModel are supported. Add a selected-ramp/manual switch and labeled units. |

## CALC

[Calculators.cs](src/Blackjack.Application/Analysis/Calculators.cs) · [Projection.cs](src/Blackjack.Application/Analysis/Projection.cs) · [ResultsPlot.cs](src/Blackjack.Desktop/Views/ResultsPlot.cs) · [CalculatorChecks.cs](tests/Analysis/CalculatorChecks.cs)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [CALC-01](Blackjack-Requirements.md#L547) | Estimate unlimited risk of ruin without a profit goal. | Partial | Results displays modeled unlimited ruin. Bankroll monotonicity passed. Add standalone inputs and model details. |
| [CALC-02](Blackjack-Requirements.md#L551) | Estimate ruin probability by a hand limit without a goal. | Backend only | One-boundary diffusion is implemented. Add a hand-limit control and verify convergence toward unlimited risk. |
| [CALC-03](Blackjack-Requirements.md#L555) | Estimate ruin probability before both a hand limit and a profit goal. | Backend only | Finite stopping model exists. Add deadline and goal inputs and verify the distant-goal limit. |
| [CALC-04](Blackjack-Requirements.md#L559) | Estimate ruin probability before reaching a profit goal without a time limit. | Backend only | Eventual stopping gives 50% ruin for the symmetric fair fixture. Expose the goal-only calculation. |
| [CALC-05](Blackjack-Requirements.md#L563) | Estimate the probability of reaching a goal before ruin by a hand limit. | Backend only | Finite success, ruin and unresolved probabilities reconcile to one. Show all three for a deadline. |
| [CALC-06](Blackjack-Requirements.md#L567) | Estimate the probability of reaching a goal before ruin without a time limit. | Backend only | Eventual success complements ruin in the test. Expose goal-only success. |
| [CALC-07](Blackjack-Requirements.md#L571) | Calculate an outcome interval for a chosen probability and duration. | Partial | Results plots a 90% interval for preset horizons. Add arbitrary coverage and duration. Wider-interval check passed. |
| [CALC-08](Blackjack-Requirements.md#L575) | Solve for the profit goal given a target probability and duration. | Backend only | Inverse profit target passes forward substitution at 80%. Expose target probability and duration. |
| [CALC-09](Blackjack-Requirements.md#L579) | Report the probability of an outcome at least as extreme as an observed result in the selected direction. | Backend only | Symmetric positive and negative tails match the reference example. Add observation and direction controls. |
| [CALC-10](Blackjack-Requirements.md#L583) | Solve for bankroll given a profit goal, target probability and time limit. | Backend only | Finite bankroll inverse passes separate success and ruin checks. Expose the target type explicitly. |
| [CALC-11](Blackjack-Requirements.md#L587) | Solve for bankroll given a profit goal and risk limit without a time limit. | Backend only | Eventual bankroll inverse reproduces 13.5% ruin. Expose goal and risk inputs. |
| [CALC-12](Blackjack-Requirements.md#L591) | Solve for required hands from a target outcome and probability. | Backend only | Required hands and unreachable cases are tested. Show the first qualifying count and reason when unavailable. |

## LIB

[SetupModels.cs](src/Blackjack.Application/Setup/SetupModels.cs) · [RunRepository.cs](src/Blackjack.Application/Storage/RunRepository.cs) · [Workbench.axaml.cs](src/Blackjack.Desktop/Views/Workbench.axaml.cs)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [LIB-01](Blackjack-Requirements.md#L599) | Ship a browsable library of precomputed results as well as editable strategies. | Open | No verified precomputed result library for a fresh installation. |
| [LIB-02](Blackjack-Requirements.md#L603) | Cover Hi-Lo, Snyder Hi-Lo Lite, Wong Halves, Expert, Basic and Advanced Omega II, Hi-Opt I and II. | Partial | Hi-Lo is a built-in count. Supply the named variants, side-count alternatives, index sets and verified results. |
| [LIB-03](Blackjack-Requirements.md#L607) | Cover KO Preferred and Full, Red 7, REKO, KISS II and III, Mentor, Revere Point Count, Silver Fox and UBZ II. | Partial | Knock-Out is a built-in count. Supply KO variants, remaining systems and coverage by deck and play set. |
| [LIB-04](Blackjack-Requirements.md#L611) | Cover Uston Advanced +/−, APC and SS, plus Zen 1980 and 1998. | Open | Supply verified Uston and Zen edition-specific data with separate conversion and doubling settings. |
| [LIB-05](Blackjack-Requirements.md#L615) | Include six-deck Color of Blackjack and Blackjack Apprenticeship results. | Open | Supply authorized six-deck results, strategy provenance and actual sample sizes. |
| [LIB-06](Blackjack-Requirements.md#L619) | Check the standalone availability of the Brolley–Schlesinger Hi-Lo and additional Uston sets. | Verify | Check standalone availability by build before claiming additional strategy sets. |
| [LIB-07](Blackjack-Requirements.md#L623) | Sort archives multiple ways and support explicit file import and automatic import on startup. | Partial | Explicit file import and backend catalog exist. Add startup import and sortable archive browsing. |
| [LIB-08](Blackjack-Requirements.md#L627) | Version, validate, rename, export, back up and remove archives. | Partial | Versioning, validation and export exist. Complete user-facing rename, backup, removal and duplicate resolution. |
| [LIB-09](Blackjack-Requirements.md#L631) | Audit library completeness by scenario and sample count. | Verify | Reconcile vendor manifest and actual scenario and sample counts. |

## REPORT

[PenetrationReport.cs](src/Blackjack.Application/PenetrationReport.cs) · [Report.cs](src/Blackjack.Application/Report.cs) · [ResultsView.cs](src/Blackjack.Desktop/Views/ResultsView.cs)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [REPORT-01](Blackjack-Requirements.md#L639) | Compare all compatible built-in results, user runs or both under the current assumptions. | Partial | Saved comparisons exist below the UI. Add ranked library-wide results with reasons for exclusions. |
| [REPORT-02](Blackjack-Requirements.md#L643) | Plot several strategies over penetration at one-card resolution. | Partial | PenetrationReport supports individual cuts. Add four strategy series, crossings and missing-point indicators. |
| [REPORT-03](Blackjack-Requirements.md#L647) | Chart SCORE, player advantage and N₀ across penetration. | Backend only | HTML report plots SCORE, edge and N₀. Connect it to the viewer and reconcile each selected point. |
| [REPORT-04](Blackjack-Requirements.md#L651) | Compare a single frozen ramp against a separately optimized ramp for every cut point. | Partial | Report computes frozen and refitted series. Add interactive redraw from a changed custom cell. |
| [REPORT-05](Blackjack-Requirements.md#L655) | Provide summary, betting and Chapter 10-style comparison tables. | Partial | Summary and count contributions exist. Build grouped game, penetration and spread comparison tables. |
| [REPORT-06](Blackjack-Requirements.md#L659) | Plot observed results and probable outcome ranges on a normal curve. | Partial | Projection and interval calculations exist. Add the observed marker and directional shading on a normal curve. |
| [REPORT-07](Blackjack-Requirements.md#L663) | Provide selectable, positionable analysis widgets and a default layout. | Open | No selectable, movable analysis widgets with reset and contextual help. |
| [REPORT-08](Blackjack-Requirements.md#L667) | Customize visible summary columns. | Open | Add metric visibility, ordering and restored column preferences. |
| [REPORT-09](Blackjack-Requirements.md#L671) | Send tabular data to a spreadsheet application or save a file when unavailable. | Partial | Comparison export exists below the UI. Expose file fallback and reconcile spreadsheet labels, units and both rows. |
| [REPORT-10](Blackjack-Requirements.md#L675) | Print or capture the viewer and active widgets and export a diagnostic package. | Partial | Report generation exists. Add capture or print and a previewable diagnostic package. |
| [REPORT-11](Blackjack-Requirements.md#L679) | Provide guided setup, field hints, contextual help and a printable manual. | Partial | Contextual warnings and tooltips exist. Add linked examples, guided setup and printable help. |
| [REPORT-12](Blackjack-Requirements.md#L683) | Inventory every chart, widget, report and column in the target build. | Verify | Inventory actual charts, widgets and columns against the target installation. |

## LINK

[RunArchive.cs](src/Blackjack.Application/Storage/RunArchive.cs)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [LINK-01](Blackjack-Requirements.md#L691) | Offer optional remote viewing of a published simulation by identifier with sample data. | Open | Companion scope. No published simulation service or remote identifier viewer. |
| [LINK-02](Blackjack-Requirements.md#L695) | Offer online data, chart and calculator views. | Open | Companion scope. No online charts and calculator service. |
| [LINK-03](Blackjack-Requirements.md#L699) | Accept results from an advanced simulation engine, including extra rules, half counts and one through seven hands. | Open | Companion scope. Native archive import does not implement the advanced external one-to-seven-hand format. |
| [LINK-04](Blackjack-Requirements.md#L703) | Support importing casino conditions from an authorized data source. | Open | Companion scope. Establish an authorized data source and availability before implementing preview and import. |

## QA

[README.md](tests/Reference/README.md) · [CalculatorChecks.cs](tests/Analysis/CalculatorChecks.cs) · [PricingChecks.cs](tests/Analysis/PricingChecks.cs)

| ID | Requirement | Status | Evidence and remaining work |
|---|---|---|---|
| [QA-01](Blackjack-Requirements.md#L711) | Ship deterministic shoe fixtures and a step-by-step audit trace. | Partial | Scripted shoes and native events exist. Expose a decision-by-decision trace including count, rule, wager and settlement. |
| [QA-02](Blackjack-Requirements.md#L715) | Validate against independently calculated examples and trusted simulations. | Partial | Independent in-repo comparison covers standard and randomized games. Add outside reference results and missing cases listed in its README. |
| [QA-03](Blackjack-Requirements.md#L719) | Verify scale and time invariants. | Partial | Pace scaling and mixed wager checks passed. Document a single all-stakes doubling test covering EV, SD and unchanged edge. |
| [QA-04](Blackjack-Requirements.md#L723) | Handle zero or negative edge, zero variance, empty samples and impossible targets. | Met | Analysis handles unavailable outcomes, impossible targets and zero variance. Calculator and pricing edge-case checks passed. |
| [QA-05](Blackjack-Requirements.md#L727) | Test interactive response separately from simulation speed. | Partial | Throughput benchmarks and desktop diagnostics exist. Record cached-edit p95 on specified hardware separately from rendering. |
| [QA-06](Blackjack-Requirements.md#L731) | Make every feature accessible by keyboard and keep units readable across locales. | Partial | Keyboard walkthroughs and an accessible plot table exist. Complete decimal-comma, currency, scaling and non-color checks across pages. |
| [QA-07](Blackjack-Requirements.md#L735) | Verify the four simplification modes, updated optimizer, risk conventions and tie-breaking. | Verify | Collect paired vendor ramps, risk conventions and tie-breaking evidence for all four methods. |
| [QA-08](Blackjack-Requirements.md#L739) | Check exact option limits and defaults for count conversion, side counts, Wonging, decks, seats and rules. | Verify | Record standalone enabled states, defaults and boundary behavior for each configuration family. |
| [QA-09](Blackjack-Requirements.md#L743) | Verify inverse calculator targets, actual-result tails, time units and rounding. | Verify | Local forward/inverse and tail checks passed. Compare deadlines, units, rounding and unreachable cases to independent reference examples. |
| [QA-10](Blackjack-Requirements.md#L747) | Complete a screen-by-screen standalone V6 audit. | Verify | Map each standalone screen, shortcut and export to an ID or documented exclusion for a named build. |
