# Blackjack simulator requirements

**Design baseline 1.0** · 161 checklist items · 14 sections · Desktop CVCX V6 reference

Build a card-counting research tool. A user can choose a game, simulate a strategy, change bets and compare expected profit, uncertainty and bankroll risk. This is a specification for an independent implementation. All boxes start open.

QFIT lists [V6.0.442][LOG] on its shared download page. This inventory draws on public documentation across releases, including older tours and online definitions. It has not been checked against an installed copy. The tests below are proposed acceptance criteria. Exact numerical equivalence, coverage of every control and access to third-party data remain unverified.

| Label | Items | How to use it |
|---|---:|---|
| Reference | 104 | Match the documented capability. Sources identify the feature, while implementation choices and tests are ours. |
| Engineering | 44 | Build or validate behavior needed for a reliable, explainable simulator. Some controls go beyond documented desktop options. |
| Verify | 9 | Close an evidence gap before signing off on parity. |
| Companion | 4 | Track online, legacy and combined-product features separately from standalone completion. |

## The central design decision

A **bet ramp** maps counts to initial wagers. The same simulated rounds can answer many betting questions if the amount bet does not change play. The moment a decision changes which cards are consumed, a matching simulation is needed. [QFIT’s V6 notes][V6] explain why this matters for two hands and Wonging, the practice of entering or leaving based on count.

| Example change | Required behavior |
|---|---|
| Change the +3 bet from $50 to $75 | Reprice stored outcomes. Preserve the sample and scale the affected net returns by 1.5 and their squares by 2.25. |
| Move the cut from 78 to 77 cards remaining | Select the matching saved result. Offer to simulate if absent. |
| Switch from one spot to two at +3 | Load matching directly simulated results or rerun. The additional hand consumes cards and shares the dealer outcome. |
| Explore a new entry threshold quickly | Offer an explicitly labeled approximation where supported. Keep it separate from directly simulated results. |
| Change a playing index, count convention or payout | Require compatible data or rerun. Never silently relabel existing results. |

**Worked acceptance case.** Start with six decks, S17, DAS, late surrender, no RSA, 3:2, one spot, Hi-Lo, 78 cards cut off and a fixed 1–12 spread. Save the result. Change a custom bet, compare the two rows, move the cut by a card, then request a second spot at +3. Verify the transitions above, export the comparison and reproduce it after reopening. These values are a test fixture.

## Contents

- [FLOW · Working with a scenario](#flow) (9)
- [GAME · Shoe, dealing and table conditions](#game) (13)
- [RULE · Rules, legal actions and settlement](#rule) (19)
- [COUNT · Counting and deck estimation](#count) (17)
- [PLAY · Playing strategy and deviations](#play) (15)
- [SEAT · Wonging and simultaneous hands](#seat) (11)
- [SIM · Simulation, storage and reuse](#sim) (11)
- [BET · Betting and optimization](#bet) (9)
- [STAT · Performance statistics](#stat) (10)
- [CALC · Twelve calculators](#calc) (12)
- [LIB · Preset library and archives](#lib) (9)
- [REPORT · Comparisons, charts and exports](#report) (12)
- [LINK · Companion and historical capabilities](#link) (4)
- [QA · Validation and remaining parity checks](#qa) (10)
- [Definitions and sign-off](#definitions)
- [Evidence directory](#sources)

<a id="flow"></a>

## FLOW · Working with a scenario

- [ ] **FLOW-01** · Reference [BASE][BASE] [RUN][RUN]  
  Start from a library result or a new simulation.  
  *Check* — Open the same rules from each path. Both reach one analysis workspace with the same controls.

- [ ] **FLOW-02** · Reference [SUM][SUM] [GRID][GRID] [BET][BET]  
  Keep the overall results and count table visible while editing parameters.  
  *Check* — Switch from bankroll to spread and observe both result areas without reopening them.

- [ ] **FLOW-03** · Reference [BASE][BASE] [SUM][SUM]  
  Update dependent outputs automatically after a valid change.  
  *Check* — Adjust one bet. The custom summary, risk and active charts refresh without a Calculate step.

- [ ] **FLOW-04** · Reference [V3][V3]  
  Switch between compatible strategies while holding conditions fixed.  
  *Check* — Compare two strategies at the same rules, penetration, spread, entry, bankroll and risk.

- [ ] **FLOW-05** · Reference [V5][V5] [V6][V6]  
  Restore simulation and analysis preferences between sessions.  
  *Check* — Close and reopen a nondefault scenario. Confirm the selected settings and frozen bets survive.
  Also support [named workspaces](Application-Plan.md#named-workspaces). Save a copy, edit it and reopen the original. Verify its selected runs, wagers and comparison baseline are unchanged.

- [ ] **FLOW-06** · Reference [V6][V6]  
  Recover when a reopened file lacks the last used deck and rule selection.  
  *Check* — Open a single-deck file after a six-deck session. Select a valid result and show the actual rules.

- [ ] **FLOW-07** · Engineering   
  Identify the active data, rule profile, strategy version and sample size on screen.  
  *Check* — A saved result remains distinguishable from a later run with the same display name.

- [ ] **FLOW-08** · Engineering   
  Classify every edit as reprice, select saved data, approximate or rerun.  
  *Check* — An unsimulated condition cannot silently inherit the prior result. State the missing input.

- [ ] **FLOW-09** · Engineering   
  Preserve the last valid scenario during incomplete edits.  
  *Check* — Clear a numeric input, see a field-level error and restore the last valid value without losing other settings.

<a id="game"></a>

## GAME · Shoe, dealing and table conditions

- [ ] **GAME-01** · Reference [BASE][BASE] [ARC][ARC]  
  Support 1, 2, 4, 6 and 8 decks.  
  *Check* — Run each deck count. The initial shoe contains 52 cards per deck.

- [ ] **GAME-02** · Engineering   
  Shuffle a finite shoe and draw without replacement.  
  *Check* — A full test shoe contains exactly one of each rank and suit per deck. No card appears twice within a physical deck.

- [ ] **GAME-03** · Engineering   
  Retain suit, color, rank and blackjack value separately.  
  *Check* — Red and black sevens can count differently. Jacks and tens share a point value but retain identity.

- [ ] **GAME-04** · Reference [VIEW][VIEW] [PEN][PEN]  
  Use a cut card expressed as cards left at the start of a round.  
  *Check* — With 78 cut off, start a round at 79 remaining, finish it, then shuffle. At 78 remaining shuffle first.

- [ ] **GAME-05** · Reference [PEN][PEN]  
  Accept penetration as cards, percent and half-decks, plus quarter-decks for single deck.  
  *Check* — Six decks dealt to 75% displays 234 dealt and 78 cut off. Display rounding for nonintegral cards.

- [ ] **GAME-06** · Reference [V3][V3] [PEN][PEN]  
  Offer single-deck games dealt for a fixed number of rounds.  
  *Check* — At a four-round setting start a new deck before round five, independently of the normal cut setting.

- [ ] **GAME-07** · Reference [BASE][BASE] [V4][V4]  
  Evaluate up to 105 card-by-card penetration points where applicable.  
  *Check* — Load a supported shoe series and step through each stored cut point without redealing.

- [ ] **GAME-08** · Reference [V4][V4] [ARC][ARC]  
  Simulate heads-up and multiplayer conditions and switch among stored variants.  
  *Check* — Keep deck count fixed and compare one active player with a populated table.

- [ ] **GAME-09** · Reference [ARC][ARC]  
  Provide historical multiplayer presets for archive comparisons.  
  *Check* — Use three total players for one and two decks and four for shoe games unless a preset specifies otherwise.

- [ ] **GAME-10** · Engineering   
  Specify occupied seats, focal seat and the play of surrounding players.  
  *Check* — On a scripted shoe, moving the focal seat changes visible cards at its decision in deal order.

- [ ] **GAME-11** · Engineering   
  Track every card location and each player's information separately.  
  *Check* — Moving a face-down card into the discard tray never adds its value to a count unless exposed.

- [ ] **GAME-12** · Engineering   
  Define burn, exposure, hole-card reveal and all-players-finished behavior.  
  *Check* — Trace an unseen burn, a peek and an unrevealed hole card. None may leak a rank to the strategy.

- [ ] **GAME-13** · Engineering   
  Handle impossible depths or shoe exhaustion explicitly.  
  *Check* — Reject unsafe settings or log the specified emergency procedure. Never finish a hand with invented cards.

<a id="rule"></a>

## RULE · Rules, legal actions and settlement

- [ ] **RULE-01** · Reference [V4][V4]  
  Batch all 16 combinations of soft 17, doubling after splits, late surrender and resplitting aces.  
  *Check* — Four binary switches yield 16 distinct profiles. Changing one leaves the other three intact.

- [ ] **RULE-02** · Reference [V4][V4]  
  Support dealer hit or stand on soft 17 (H17 and S17).  
  *Check* — With ace-six the dealer draws under H17 and stands under S17. Hard 17 stands in both.

- [ ] **RULE-03** · Reference [VIEW][VIEW] [V6][V6]  
  Allow configurable double restrictions and a single-deck override within a mixed batch.  
  *Check* — Run one-deck H17 with doubles only on 10 or 11 and six decks with unrestricted two-card doubles.

- [ ] **RULE-04** · Reference [V4][V4]  
  Switch double after split (DAS) independently.  
  *Check* — An eligible split hand can double only when enabled. Verify the alternative action when disabled.

- [ ] **RULE-05** · Reference [V4][V4]  
  Switch resplit aces (RSA) independently of other pairs.  
  *Check* — Deal another ace to split aces. Resplitting depends on RSA and the hand cap.

- [ ] **RULE-06** · Engineering   
  Configure pair eligibility, resplit limit and draws after splitting aces.  
  *Check* — Test mixed ten ranks, the final legal split and a forced stop after one card to each ace.

- [ ] **RULE-07** · Engineering   
  Handle hit, stand, double, split, surrender and insurance in legal order.  
  *Check* — A double adds the stake and draws one card. A split creates two live hands with separate wagers.

- [ ] **RULE-08** · Engineering   
  Revalue multiple aces and distinguish a natural from all other 21s.  
  *Check* — A-A-9 is soft 21. A ten next makes hard 21. A split ace plus ten receives ordinary 21 treatment under standard rules.

- [ ] **RULE-09** · Reference [V4][V4] [V5][V5]  
  Support no surrender, late surrender, early surrender and permitted multi-card surrender.  
  *Check* — With dealer blackjack, distinguish surrender before the check from surrender available only afterward. Test a third-card decision.

- [ ] **RULE-10** · Verify [RULE][RULE] [V5][V5]  
  Verify available surrender restrictions by dealer upcard and after splitting.  
  *Check* — Record which early-versus-ten, early-versus-ace and split-hand combinations standalone V6 actually offers.

- [ ] **RULE-11** · Engineering   
  Support American hole-card dealing with dealer blackjack checks.  
  *Check* — Offer insurance before checking an ace. A dealer natural ends the round before any split or double.

- [ ] **RULE-12** · Reference [V5][V5] [RULE][RULE]  
  Support delayed dealer second card with four liability policies.  
  *Check* — Exercise all-bets-lost, original-bets-only (OBO), original-bets-and-busted (OBBO) and busted-bets-plus-one (BB+1) on the same deal.

- [ ] **RULE-13** · Engineering   
  Keep original, split, doubled and busted stakes separately until final settlement.  
  *Check* — Against dealer blackjack, a surviving doubled $10 hand loses $20 under all-bets-lost and $10 under OBO.

- [ ] **RULE-14** · Reference [V5][V5]  
  Configure blackjack payout separately from wins on ordinary hands.  
  *Check* — A $10 natural nets $15 at 3:2 or $12 at 6:5 against dealer 20. Ordinary 21 nets $10.

- [ ] **RULE-15** · Reference [V5][V5] [V6][V6]  
  Allow insurance decisions including a player-blackjack-only restriction.  
  *Check* — Only an eligible natural can insure when restricted. Check full insurance with a 3:2 natural against either dealer outcome.

- [ ] **RULE-16** · Engineering   
  Settle insurance, surrender, wins, pushes and losses on a net-profit basis.  
  *Check* — A $5 insurance win nets $10. A $10 surrender nets −$5. A push nets zero.

- [ ] **RULE-17** · Reference [V6][V6]  
  Support the 14 standard bonus options as selectable rules.  
  *Check* — For each verified bonus, test one qualifying hand, one near miss and any precedence over an ordinary payout.

- [ ] **RULE-18** · Verify [V6][V6]  
  Inventory bonus names, eligibility, amounts and interactions.  
  *Check* — Transcribe the behavior of all 14 options into independent fixtures before marking bonus coverage complete.

- [ ] **RULE-19** · Engineering   
  Reconcile all actions to one round ledger.  
  *Check* — The sum of net profit from every hand, side insurance and bonus equals the change in balance, including all-bust rounds.

<a id="count"></a>

## COUNT · Counting and deck estimation

- [ ] **COUNT-01** · Reference [METHOD][METHOD] [RUN][RUN]  
  Create custom card tags and use balanced or unbalanced systems.  
  *Check* — Save an original count, run it, and reopen the tag table without losing signs or precision.

- [ ] **COUNT-02** · Reference [ARC][ARC] [LOG][LOG]  
  Allow multilevel, fractional and color-sensitive counting.  
  *Check* — Run Halves, a half-point unbalanced case and Red 7. Verify tag totals on a known shoe.

- [ ] **COUNT-03** · Reference [METHOD][METHOD] [LOG][LOG]  
  Configure the initial running count (IRC) by deck count and support zero-based offsets.  
  *Check* — Reset on every shuffle. Shift a nonzero IRC and all corresponding running-count thresholds consistently.

- [ ] **COUNT-04** · Engineering   
  Apply each exposed tag exactly once, in time order.  
  *Check* — Under Hi-Lo the sequence 2, 6, 7, K, A produces running counts 1, 2, 2, 1, 0.

- [ ] **COUNT-05** · Reference [ARC][ARC]  
  Support an ace side count for the documented strategy variants.  
  *Check* — A missing or surplus ace changes the adjusted betting signal without corrupting the primary count.

- [ ] **COUNT-06** · Reference [V5][V5] [LOG][LOG]  
  Handle true-counted unbalanced systems including TKO and its alternative method.  
  *Check* — Allow both conventions to be selected and preserve their IRC and remaining-deck assumptions in results.

- [ ] **COUNT-07** · Reference [METHOD][METHOD] [TC][TC]  
  Use running count (RC) directly or convert to true count (TC).  
  *Check* — At RC +6 and three decks remaining, ordinary Hi-Lo yields TC +2. An RC-only strategy retains +6.

- [ ] **COUNT-08** · Reference [V3][V3] [METHOD][METHOD]  
  Define divisors, multipliers and lookup tables by custom deck segments.  
  *Check* — Check exact boundaries for a segment, then reproduce division by two with multiplication by 0.5.

- [ ] **COUNT-09** · Reference [METHOD][METHOD] [TC][TC]  
  Support full-, half- and quarter-deck divisors independently of estimation accuracy.  
  *Check* — At RC +8 with two decks left, outputs are +4, +2 and +1 respectively.

- [ ] **COUNT-10** · Reference [V4][V4] [TC][TC]  
  Estimate remaining decks from discards so cards on the table may be excluded.  
  *Check* — With 52 cards in the tray in a six-deck game, tray-based estimation starts from five decks.

- [ ] **COUNT-11** · Engineering [TC][TC]  
  Offer exact-card, quarter-, half- and full-deck estimation with selectable rounding and a minimum divisor.  
  *Check* — Depth rounding is applied before TC conversion. The last segment cannot divide by zero.

- [ ] **COUNT-12** · Engineering [TC][TC]  
  Distinguish cards seen, cards dealt and cards discarded as estimation bases.  
  *Check* — With one hidden card and cards in play, report different numerator and depth effects without revealing that card.

- [ ] **COUNT-13** · Reference [V4][V4] [TC][TC]  
  Support floor and truncation toward zero for positive and negative counts.  
  *Check* — At −1.5 return −2 for floor and −1 for truncation. At +1.5 both return +1.

- [ ] **COUNT-14** · Engineering [TC][TC]  
  Include nearest with ties toward positive infinity and nearest with ties to even.  
  *Check* — At −1.5 produce −1 and −2 respectively. At +2.5 produce +3 and +2.

- [ ] **COUNT-15** · Engineering [TC][TC]  
  Separate pre-bet, insurance and in-hand count snapshots.  
  *Check* — A newly exposed low card can change an action index while the original wager stays fixed.

- [ ] **COUNT-16** · Reference [V4][V4]  
  Retain half-count detail in compatible floored or truncated runs and switch to whole counts instantly.  
  *Check* — Aggregate the raw half-count data and match a direct whole-count classification, including negative counts near zero.

- [ ] **COUNT-17** · Engineering   
  Keep outlying counts and sparse buckets visible.  
  *Check* — Counts outside the displayed range remain in totals. No observations display as unavailable rather than a zero edge.

<a id="play"></a>

## PLAY · Playing strategy and deviations

- [ ] **PLAY-01** · Reference [RUN][RUN] [V5][V5]  
  Create, name, duplicate, edit, save and restore strategies including built-ins.  
  *Check* — Edit a preset, reopen the change, then restore the original without altering prior simulation records.

- [ ] **PLAY-02** · Reference [V6][V6]  
  Support multi-selection and range deletion in strategy and configuration lists.  
  *Check* — Remove selected copies and verify untouched records and restorable defaults.

- [ ] **PLAY-03** · Engineering   
  Provide rule-aware basic strategy independent of count deviations.  
  *Check* — A basic-strategy-only run ignores changes in the count for playing decisions. Identify the rule set used.

- [ ] **PLAY-04** · Engineering   
  Edit hard totals, soft totals and pairs against every dealer upcard.  
  *Check* — Represent hit, stand, double, split, surrender and legal fallback actions. Show the cell used in a trace.

- [ ] **PLAY-05** · Reference [V6][V6]  
  Store different H17 and S17 decisions in the same strategy.  
  *Check* — Switch the rule and see the correct cell applied without editing the strategy.

- [ ] **PLAY-06** · Reference [V3][V3]  
  Group index sets by deck count for unbalanced systems.  
  *Check* — A mixed batch selects the intended single-deck and shoe thresholds automatically.

- [ ] **PLAY-07** · Reference [ARC][ARC] [V4][V4]  
  Select full indices, Illustrious 18, Sweet 16 and Fab 4 where appropriate.  
  *Check* — Verify the ten-split deviations differ between the two abbreviated play sets and surrender rules gate Fab 4.

- [ ] **PLAY-08** · Engineering   
  Edit a deviation's action, threshold, comparison direction and fallback.  
  *Check* — Test below, at and above the index, including reverse and negative thresholds.

- [ ] **PLAY-09** · Reference [V6][V6]  
  Permit selected hit-or-stand decisions to use RC within a TC system.  
  *Check* — At RC +1 and floored TC 0 the marked cell reads +1 while an unmarked cell reads 0.

- [ ] **PLAY-10** · Reference [V6][V6]  
  Separate initial split and resplit deviations.  
  *Check* — The same pair against the same upcard can receive different actions after an earlier split.

- [ ] **PLAY-11** · Reference [V3][V3]  
  Store at least 100 composition-specific exceptions in each of five categories.  
  *Check* — Round-trip 500 entries covering two- and three-card hard hit/stand, surrender, hard double and insurance.

- [ ] **PLAY-12** · Reference [V6][V6]  
  Allow fractional insurance indices by deck count, player total or exact cards.  
  *Check* — A threshold at +2.5 distinguishes +2.49 from +2.50 using the intended signal before whole-count display rounding.

- [ ] **PLAY-13** · Reference [V5][V5]  
  Support the Color of Blackjack insurance adjustment independently of its betting schedule.  
  *Check* — Toggle the adjustment on a qualifying fixture. Only the insurance policy changes directly.

- [ ] **PLAY-14** · Engineering   
  Define priority among exact cards, rule-specific cells, index tests and fallback actions.  
  *Check* — Trace a conflicting example. An illegal preferred action must resolve to a legal decision without drawing an extra card.

- [ ] **PLAY-15** · Engineering   
  Freeze the actual strategy used by each run.  
  *Check* — Editing a saved index changes future simulations while preserving the earlier strategy and its results.

<a id="seat"></a>

## SEAT · Wonging and simultaneous hands

- [ ] **SEAT-01** · Reference [V6][V6]  
  Simulate one hand, two simultaneous hands or a count-triggered switch between them.  
  *Check* — At the threshold, deal both hands against one dealer. Verify the resulting shoe and subsequent counts.

- [ ] **SEAT-02** · Reference [V5][V5]  
  Support play-all, watching before entry, leaving play and abandoning observation.  
  *Check* — Start, stop and abandon at separately configured counts. Reproduce the transitions on a scripted sequence.

- [ ] **SEAT-03** · Reference [V5][V5]  
  Set distinct entry, exit and observation thresholds by shoe depth.  
  *Check* — At the same count a shallow shoe can produce a different decision from a deep one.

- [ ] **SEAT-04** · Reference [V5][V5] [V6][V6]  
  Permit or forbid returning to a shoe and specify a minimum delay.  
  *Check* — Cross the entry threshold early. Wait the configured number of rounds before returning.

- [ ] **SEAT-05** · Reference [V5][V5]  
  Prevent new entry beyond a second cut point.  
  *Check* — Existing play continues while a new entry at the restricted depth is denied.

- [ ] **SEAT-06** · Reference [V5][V5]  
  Offer unrestricted exit or block exit after a push, a win or push, or a loss or push.  
  *Check* — Test each setting with each prior outcome and specify how mixed two-hand results are treated.

- [ ] **SEAT-07** · Reference [V5][V5]  
  Optionally force a shuffle on departure.  
  *Check* — Confirm a new shoe and IRC reset before the next observation.

- [ ] **SEAT-08** · Reference [V5][V5] [BET][BET]  
  Charge a configurable search delay when changing tables.  
  *Check* — Ten rounds spent searching add ten idle opportunities with zero action and zero profit.

- [ ] **SEAT-09** · Reference [V3][V3] [BET][BET]  
  Offer an estimated departure adjustment distinct from the entry threshold.  
  *Check* — Changing the assumed exit point refreshes estimated win rate and SCORE.

- [ ] **SEAT-10** · Reference [V6][V6]  
  Offer a labeled quick estimate for back-counting or constant two-hand play.  
  *Check* — Refuse to stack the two approximations or estimate mid-shoe hand switching. Offer a direct simulation instead.

- [ ] **SEAT-11** · Engineering   
  Track watched, played and idle rounds, original hands and split hands separately.  
  *Check* — Over 100 opportunities with 30 played on two spots, report 30 played rounds and 60 initial hands before splits.

<a id="sim"></a>

## SIM · Simulation, storage and reuse

- [ ] **SIM-01** · Reference [RUN][RUN] [V4][V4]  
  Let users select a batch of decks, rule combinations, table sizes and penetrations without fixing a bet spread.  
  *Check* — Store thousands of scenario results together. Report actual samples for each condition.

- [ ] **SIM-02** · Reference [ARC][ARC] [RUN][RUN]  
  Support workloads of at least two billion rounds per simulation.  
  *Check* — Use counters and totals that survive large batches. Exercise boundary values beyond 32-bit limits.

- [ ] **SIM-03** · Reference [V4][V4] [V6][V6]  
  Offer parallel execution with selectable threads, a hardware recommendation and CPU usage.  
  *Check* — Compare single-worker and multi-worker runs for statistical consistency.

- [ ] **SIM-04** · Reference [V5][V5]  
  Allow low-priority background runs.  
  *Check* — The interface remains usable during simulation.

- [ ] **SIM-05** · Engineering   
  Show progress, throughput, elapsed time and estimated completion. Publish scenarios independently. Offer Stop and save, Cancel and discard, and restart.
  *Check* — Save a validated nonempty sample of complete shoes with actual totals and the original target. Mark an early finish explicitly. Discard or unexpected interruption cannot publish unfinished work. Previously completed scenarios remain available.

- [ ] **SIM-06** · Engineering   
  Record seed, random generator, engine version, settings and worker streams.  
  *Check* — Replay a fixed run exactly with the same settings. Workers must not repeat identical shoes.

- [ ] **SIM-07** · Reference [BOOK][BOOK] [RUN][RUN]  
  Compress completed batches and open them directly in the standard viewer.  
  *Check* — Reopen a batch offline and recover its full precision and coverage.

- [ ] **SIM-08** · Engineering   
  Store observations, sums and squared net returns by pre-bet count, depth and hand configuration.  
  Allow users to select which players' statistics to retain. On identical shoes, verify that recording another player preserves the original player's results and the total number of dealer rounds.
  *Check* — Repricing a fixed-policy run matches a direct wager-by-wager replay, including splits, doubles and insurance.

- [ ] **SIM-09** · Engineering   
  Keep the covariance of simultaneous hands or equivalent joint-round data.  
  *Check* — Two perfectly correlated identical returns have twice the single-hand SD, not √2 times.

- [ ] **SIM-10** · Engineering   
  Validate cache compatibility before reuse.  
  *Check* — A new payout, action index, counting method or entry policy requires matching saved data or simulation.

- [ ] **SIM-11** · Engineering   
  Preserve dependence between rounds for uncertainty calculations.  
  *Check* — Estimate sampling error from independent shoes or batches. Do not treat overlapping penetration samples as independent.

<a id="bet"></a>

## BET · Betting and optimization

- [ ] **BET-01** · Reference [VIEW][VIEW] [BET][BET]  
  Set the spread, base unit, chip step and original hands per hour.  
  *Check* — A $10 to $120 ramp is 1–12. A 1–1 spread is flat. Splits do not increase the pace setting.

- [ ] **BET-02** · Engineering   
  Allow an explicit table maximum and per-spot betting constraints.  
  *Check* — Show combined exposure on two spots and flag bounds incompatible with the requested spread.

- [ ] **BET-03** · Reference [RISK][RISK]  
  Accept bankroll, target risk of ruin, Kelly fraction and a forced minimum wager. Default risk to 13.5%.  
  *Check* — Reset inputs and verify the default. Force a minimum and flag infeasible risk targets.

- [ ] **BET-04** · Reference [VIEW][VIEW]  
  Show exact wagers in units that maximize DI under the selected spread alongside wagers rounded to the chosen chip increment.  
  *Check* — Compare a small spread to an independent optimum. Verify rounded bets obey chip and table limits.

- [ ] **BET-05** · Reference [SIMP][SIMP] [VIEW][VIEW]  
  Offer four wager simplification methods and identify the rational option.  
  *Check* — Run each method on the same ramp and compare wagers and resulting risk.

- [ ] **BET-06** · Reference [SUM][SUM] [GRID][GRID]  
  Display custom and optimal bets and their results side by side.  
  *Check* — Edit a custom bet and verify the optimal column stays unchanged.

- [ ] **BET-07** · Reference [V6][V6]  
  Fill wagers down by double-clicking or pressing Enter twice. Preserve frozen bets across recalculations.  
  *Check* — Compare both shortcuts and change bankroll with a bet frozen.

- [ ] **BET-08** · Reference [V5][V5]  
  Optimize and customize separate ramps by shoe depth, then combine their risk and performance.  
  *Check* — Assign different bets at the same count and test both sides of a depth boundary.

- [ ] **BET-09** · Reference [V4][V4] [VIEW][VIEW]  
  Reweight stored results by count after simulation when bets change.  
  *Check* — Double one bin's bet and verify its mean contribution doubles while its second moment quadruples.

<a id="stat"></a>

## STAT · Performance statistics

- [ ] **STAT-01** · Reference [VIEW][VIEW]  
  Show running or true count frequency, player edge and standard error by count.  
  *Check* — Reconcile frequencies to eligible hands and mark empty bins unavailable.

- [ ] **STAT-02** · Reference [VIEW][VIEW]  
  Report average initial stake and initial bet advantage (IBA).  
  *Check* — Divide net winnings by total initial wagers, excluding extra split and double stakes from the denominator.

- [ ] **STAT-03** · Reference [VIEW][VIEW]  
  Show hourly win in units and money and standard deviation per hand and per hour.  
  *Check* — For independent hands, quadrupling hands per hour quadruples hourly win and doubles hourly deviation.

- [ ] **STAT-04** · Reference [VIEW][VIEW] [RISK][RISK]  
  Compute actual risk of ruin from the selected bankroll and implemented bets.  
  *Check* — Change chip size and verify risk uses the rounded ramp instead of copying the target.

- [ ] **STAT-05** · Reference [VIEW][VIEW] [STD][STD]  
  Report DI, comparative c-SCORE equal to DI squared and standardized SCORE separately.  
  *Check* — Verify DI equals 1,000 times mean divided by SD on a common single-round basis. Compare SCORE under standard conditions.

- [ ] **STAT-06** · Reference [VIEW][VIEW]  
  Report N₀, the number of rounds where expected profit equals one standard deviation.  
  *Check* — For positive mean, verify N₀ equals round variance divided by squared round mean.

- [ ] **STAT-07** · Reference [VIEW][VIEW]  
  Show certainty equivalent (CE) and its ratio to win rate.  
  *Check* — Check both values against a worked example using the selected bankroll and risk preference. Handle zero win rate.

- [ ] **STAT-08** · Reference [LOG][LOG]  
  Report standard errors for win percentage, win rate and SCORE.  
  *Check* — Compare with independent batch estimates and preserve each metric's units.

- [ ] **STAT-09** · Engineering   
  Combine count bins using weighted first and second moments, including zero returns for skipped rounds when reporting per round.  
  *Check* — Compare aggregate variance to a direct replay with unequal bin means and skipped rounds.

- [ ] **STAT-10** · Engineering   
  Load the selected ramp’s win rate and SD into calculators or allow manual inputs.  
  *Check* — Convert between hands and hours at the chosen pace. State the horizon, assumptions and units.

<a id="calc"></a>

## CALC · Twelve calculators

- [ ] **CALC-01** · Reference [CALC][CALC]  
  Estimate unlimited risk of ruin without a profit goal.  
  *Check* — For positive drift, verify more bankroll lowers risk.

- [ ] **CALC-02** · Reference [CALC][CALC]  
  Estimate ruin probability by a hand limit without a goal.  
  *Check* — Verify risk rises toward unlimited risk as the limit increases.

- [ ] **CALC-03** · Reference [CALC][CALC]  
  Estimate ruin probability before both a hand limit and a profit goal.  
  *Check* — Verify a distant goal approaches the time-only result.

- [ ] **CALC-04** · Reference [CALC][CALC]  
  Estimate ruin probability before reaching a profit goal without a time limit.  
  *Check* — For fair unit steps and equal distances to both boundaries, expect 50%.

- [ ] **CALC-05** · Reference [CALC][CALC]  
  Estimate the probability of reaching a goal before ruin by a hand limit.  
  *Check* — Verify success, ruin and unresolved probabilities sum to one.

- [ ] **CALC-06** · Reference [CALC][CALC]  
  Estimate the probability of reaching a goal before ruin without a time limit.  
  *Check* — Verify success complements goal-only ruin risk for eventual absorption.

- [ ] **CALC-07** · Reference [CALC][CALC]  
  Calculate an outcome interval for a chosen probability and duration.  
  *Check* — Increase coverage and verify the interval widens.

- [ ] **CALC-08** · Reference [CALC][CALC]  
  Solve for the profit goal given a target probability and duration.  
  *Check* — Substitute the goal into the matching forward probability calculation.

- [ ] **CALC-09** · Reference [CALC][CALC]  
  Report the probability of an outcome at least as extreme as an observed result in the selected direction.  
  *Check* — Check both tails against a symmetric reference distribution.

- [ ] **CALC-10** · Reference [CALC][CALC]  
  Solve for bankroll given a profit goal, target probability and time limit.  
  *Check* — Check the matching forward model. Explicitly distinguish a success target from a ruin ceiling.

- [ ] **CALC-11** · Reference [CALC][CALC]  
  Solve for bankroll given a profit goal and risk limit without a time limit.  
  *Check* — Check the result using goal-only ruin risk.

- [ ] **CALC-12** · Reference [CALC][CALC]  
  Solve for required hands from a target outcome and probability.  
  *Check* — Check the resulting hand count in the forward model and flag unreachable targets.

<a id="lib"></a>

## LIB · Preset library and archives

- [ ] **LIB-01** · Reference [ARC][ARC] [V5][V5] [LOG][LOG]  
  Ship a browsable library of precomputed results as well as editable strategies.  
  *Check* — A fresh install can open common games without running the simulator first.

- [ ] **LIB-02** · Reference [ARC][ARC]  
  Cover Hi-Lo, Snyder Hi-Lo Lite, Wong Halves, Expert, Basic and Advanced Omega II, Hi-Opt I and II.  
  *Check* — Include full and reduced sets and ace-side-count alternatives where listed in the archive.

- [ ] **LIB-03** · Reference [ARC][ARC]  
  Cover KO Preferred and Full, Red 7, REKO, KISS II and III, Mentor, Revere Point Count, Silver Fox and UBZ II.  
  *Check* — Verify the supported deck subsets and index variants against the archive inventory.

- [ ] **LIB-04** · Reference [ARC][ARC]  
  Cover Uston Advanced +/−, APC and SS, plus Zen 1980 and 1998.  
  *Check* — Keep edition-specific conversion and double restrictions. Verify APC files independently of their ambiguous link text.

- [ ] **LIB-05** · Reference [V5][V5] [LOG][LOG]  
  Include six-deck Color of Blackjack and Blackjack Apprenticeship results.  
  *Check* — Record strategy provenance and actual run size for each preset.

- [ ] **LIB-06** · Verify [LOG][LOG]  
  Check the standalone availability of the Brolley–Schlesinger Hi-Lo and additional Uston sets.  
  *Check* — Review the shared build notes against the V6 installation and record included strategy and data variants separately.

- [ ] **LIB-07** · Reference [V3][V3] [ARC][ARC]  
  Sort archives multiple ways and support explicit file import and automatic import on startup.  
  *Check* — Import a batch by each path. Sort by name, date and strategy in the new application.

- [ ] **LIB-08** · Engineering   
  Version, validate, rename, export, back up and remove archives.  
  *Check* — Reject corrupt or incompatible files without damaging the current library. Resolve duplicate names explicitly.

- [ ] **LIB-09** · Verify [BASE][BASE] [V4][V4] [ARC][ARC]  
  Audit library completeness by scenario and sample count.  
  *Check* — QFIT cites 150,000 and 250,000 in different descriptions. Reconcile actual V6 coverage by manifest before claiming equivalent breadth.

<a id="report"></a>

## REPORT · Comparisons, charts and exports

- [ ] **REPORT-01** · Reference [V3][V3]  
  Compare all compatible built-in results, user runs or both under the current assumptions.  
  *Check* — Produce a ranked SCORE report and identify skipped scenarios.

- [ ] **REPORT-02** · Reference [V3][V3] [CHART][CHART]  
  Plot several strategies over penetration at one-card resolution.  
  *Check* — Support four simultaneous series to cover the larger tour example. Show crossings and missing data.

- [ ] **REPORT-03** · Reference [CALC][CALC]  
  Chart SCORE, player advantage and N₀ across penetration.  
  *Check* — Each selected point matches the corresponding viewer result under identical assumptions.

- [ ] **REPORT-04** · Reference [V4][V4]  
  Compare a single frozen ramp against a separately optimized ramp for every cut point.  
  *Check* — Editing one custom cell redraws both series while keeping that wager fixed across depths.

- [ ] **REPORT-05** · Reference [V3][V3] [BASE][BASE]  
  Provide summary, betting and Chapter 10-style comparison tables.  
  *Check* — Generate an original report grouped by game, penetration and spread with count-level wagers and performance.

- [ ] **REPORT-06** · Reference [V3][V3]  
  Plot observed results and probable outcome ranges on a normal curve.  
  *Check* — Mark the observed value, shaded probability and units consistently with the calculator.

- [ ] **REPORT-07** · Reference [V4][V4] [V6][V6]  
  Provide selectable, positionable analysis widgets and a default layout.  
  *Check* — Change the bankroll and update every dependent widget. Reset placement and open contextual help.

- [ ] **REPORT-08** · Reference [V3][V3]  
  Customize visible summary columns.  
  *Check* — Hide and restore CE, CE divided by win rate and N₀ without changing calculations.

- [ ] **REPORT-09** · Reference [V5][V5]  
  Send tabular data to a spreadsheet application or save a file when unavailable.  
  *Check* — Open the export and reconcile numeric values, labels and units against both summary rows.

- [ ] **REPORT-10** · Reference [V5][V5]  
  Print or capture the viewer and active widgets and export a diagnostic package.  
  *Check* — Check that the report reflects the selected settings. Let the user inspect the package before sharing.

- [ ] **REPORT-11** · Reference [BASE][BASE] [V6][V6]  
  Provide guided setup, field hints, contextual help and a printable manual.  
  *Check* — Explain an unavailable option and link to its rule, example and calculation assumptions.

- [ ] **REPORT-12** · Verify [CHART][CHART] [V3][V3] [V4][V4] [BASE][BASE]  
  Inventory every chart, widget, report and column in the target build.  
  *Check* — Reconcile 23 tour chart types, nine calculator charts, seven comparison metrics and eight historical widgets. Check for overlap and later changes.

<a id="link"></a>

## LINK · Companion and historical capabilities

- [ ] **LINK-01** · Companion [WEB][WEB] [LOG][LOG]  
  Offer optional remote viewing of a published simulation by identifier with sample data.  
  *Check* — Load a selected batch on another device and adjust supported rules, penetration, spread, risk and bankroll.

- [ ] **LINK-02** · Companion [CALC][CALC]  
  Offer online data, chart and calculator views.  
  *Check* — Compare supported cases against desktop output using identical parameters.

- [ ] **LINK-03** · Companion [SCOPE][SCOPE] [V5][V5] [V6][V6]  
  Accept results from an advanced simulation engine, including extra rules, half counts and one through seven hands.  
  *Check* — Validate which outputs can be recomputed for imported data and distinguish them from native one- and two-hand runs.

- [ ] **LINK-04** · Companion [OLD][OLD]  
  Support importing casino conditions from an authorized data source.  
  *Check* — Preview imported rules and flag unknown fields. Verify current availability before promising the historical Trackjack connection.

<a id="qa"></a>

## QA · Validation and remaining parity checks

- [ ] **QA-01** · Engineering   
  Ship deterministic shoe fixtures and a step-by-step audit trace.  
  *Check* — For each decision show visible cards, counts, depth estimate, selected rule, wager and settlement.

- [ ] **QA-02** · Engineering   
  Validate against independently calculated examples and trusted simulations.  
  *Check* — Record matching inputs, samples, uncertainties and tolerances before comparing edge, SD, count frequencies and risk.

- [ ] **QA-03** · Engineering   
  Verify scale and time invariants.  
  *Check* — Doubling every stake doubles EV and SD in dollars and preserves percentage edge. At fixed independent round returns, quadrupling rounds quadruples EV and doubles SD.

- [ ] **QA-04** · Engineering   
  Handle zero or negative edge, zero variance, empty samples and impossible targets.  
  *Check* — Show defined limiting cases or an explanation. Never display a positive growth recommendation solely because an edge was squared.

- [ ] **QA-05** · Engineering   
  Test interactive response separately from simulation speed.  
  *Check* — Target under one second at the 95th percentile for cached single-scenario edits on recorded reference hardware. Benchmark simulation in rounds per second.

- [ ] **QA-06** · Engineering   
  Make every feature accessible by keyboard and keep units readable across locales.  
  *Check* — Test decimal commas, currency formatting, scaling and charts without relying on color alone.

- [ ] **QA-07** · Verify [SIMP][SIMP] [V6][V6] [LOG][LOG]  
  Verify the four simplification modes, updated optimizer, risk conventions and tie-breaking.  
  *Check* — Collect paired ideal and chip ramps for constrained, unconstrained, low-edge and depth-dependent cases.

- [ ] **QA-08** · Verify [V6][V6] [V5][V5] [TC][TC]  
  Check exact option limits and defaults for count conversion, side counts, Wonging, decks, seats and rules.  
  *Check* — Record enabled states, boundary behavior and unavailable combinations from a standalone installation.

- [ ] **QA-09** · Verify [CALC][CALC] [VIEW][VIEW]  
  Verify inverse calculator targets, actual-result tails, time units and rounding.  
  *Check* — Compare positive and negative outcomes, finite deadlines and unreachable goals against reference examples.

- [ ] **QA-10** · Verify [SCOPE][SCOPE] [LOG][LOG]  
  Complete a screen-by-screen standalone V6 audit.  
  *Check* — Map every menu, dialog, report, shortcut, preset and export to a requirement or explicit exclusion. Record build and unresolved differences.

<a id="definitions"></a>

## Definitions and sign-off

- **Round** means one dealer cycle. A player can have zero, one or two initial hands and additional split hands. Record which denominator each metric uses.
- **EV** is expected net profit over a stated unit of play. **SD** measures variability in outcomes. **Standard error** measures uncertainty in a simulation estimate. An interval for future profit answers a different question from a confidence interval for EV.
- **Risk of ruin** depends on the bankroll, wager policy, stopping boundaries and time horizon. State whether bets stay fixed and how insufficient funds are treated. Report the model and numerical limitations. A simulated estimate is never a guarantee.
- **DI** means desirability index. For an arithmetic test with mean $1 and SD $100 per independent round, DI is 10, comparative SCORE is 100 and N₀ is 10,000 rounds. Standardized SCORE uses a separate reference calculation with optimized bets, a $10,000 bankroll, 100 rounds per hour and approximately 13.5% modeled risk. [Viewer definitions][VIEW] · [SCORE background][STD]
- **Release evidence** should include each ID, fixture, expected result, observed result, tolerance, build and pass/fail decision. Require exact deterministic outcomes, documented rounding tolerances for calculations and predeclared statistical tolerances for simulation comparisons.
- **Product boundary.** Standalone coverage includes creating and testing user indices. Automatic index generation, arbitrary team play, programmable shuffles, extensive side-bet modeling and training drills belong to adjacent products in [QFIT’s comparison][SCOPE]. No specific programming language, proprietary file compatibility or reproduction of vendor datasets is assumed.

<a id="sources"></a>

## Evidence directory

The reference keys link to QFIT unless marked otherwise. Release notes span multiple products. Use the CVCX sections for standalone claims and the named comparison for product boundaries.

- **BASE** · [Product overview and calculator inventory][BASE]
- **SCOPE** · [Standalone CVCX and CVData comparison][SCOPE]
- **V6** · [Version 6 changes and restrictions on estimates][V6]
- **LOG** · [Build history and combined release notes][LOG]
- **V5** · [Version 5 changes including Wonging and exports][V5]
- **V4** · [Version 4 viewer, count buckets and simulation matrix][V4]
- **V3** · [Version 3 comparisons, reports and strategy controls][V3]
- **ARC** · [Historical simulation archive and strategy variants][ARC]
- **RUN** · [Creating and storing a simulation batch][RUN]
- **SUM** · [Optimal and custom summary rows][SUM]
- **GRID** · [Count table and chip bets][GRID]
- **PEN** · [Penetration controls][PEN]
- **BET** · [Bet settings and departure estimates][BET]
- **RISK** · [Bankroll, risk, Kelly factor and minimum bet][RISK]
- **SIMP** · [Bet simplification][SIMP]
- **VIEW** · [Online viewer inputs and metric definitions][VIEW]
- **CALC** · [Calculator questions and chart viewer][CALC]
- **CHART** · [Tour of charts and strategy comparisons][CHART]
- **RULE** · [Rule definitions including no-hole-card settlement][RULE]
- **TC** · [Count conversion, depth and timing conventions][TC]
- **METHOD** · [Strategy design and supported count methods][METHOD]
- **BOOK** · [Batch file compression and reuse][BOOK]
- **WEB** · [Remote simulation viewer][WEB]
- **OLD** · [Earlier product description and casino-data link][OLD]
- **STD** · [Independent explanation of standardized SCORE][STD] (Wizard of Odds)

[BASE]: https://www.qfit.com/blackjack-simulation.htm
[SCOPE]: https://www.qfit.com/counting-cards-simulation.htm
[V6]: https://www.qfit.com/blackjacksoftware-cvdatav6.htm
[LOG]: https://www.qfit.com/downloads.htm
[V5]: https://www.qfit.com/blackjacksoftware-cvdatav5.htm
[V4]: https://www.qfit.com/blackjack-simulator-update-cvcx4.htm
[V3]: https://www.qfit.com/blackjack-simulator-update.htm
[ARC]: https://www.qfit.com/cvcxArchivesV3.htm
[RUN]: https://www.qfit.com/tour213.htm
[SUM]: https://www.qfit.com/tour203.htm
[GRID]: https://www.qfit.com/tour204.htm
[PEN]: https://www.qfit.com/tour205.htm
[BET]: https://www.qfit.com/tour206.htm
[RISK]: https://www.qfit.com/tour207.htm
[SIMP]: https://www.qfit.com/tour208.htm
[VIEW]: https://www.qfit.com/cvcxonlineviewer.htm
[CALC]: https://www.qfit.com/cvcxonline.htm
[CHART]: https://www.qfit.com/tour212.htm
[RULE]: https://www.qfit.com/blackjack-rules-details.htm
[TC]: https://www.qfit.com/CalculatingTrueCounts.htm
[METHOD]: https://www.qfit.com/how-to-count-cards.htm
[BOOK]: https://www.qfit.com/book/ModernBlackjackPage100.htm
[WEB]: https://www.qfit.com/c.htm
[OLD]: https://www.qfit.com/cvcx.htm
[STD]: https://wizardofodds.com/games/blackjack/ace-five-count/
