# Requirements coverage audit

For the desktop and engine assessment at `3027c2e`, see the [application requirements audit](Application-Requirements-Audit.md).

This audit is a historical backend snapshot. The former Workbench UI has been removed. Results currently has no save or workspace UI; other UI pages have not been planned. Historical UI evidence does not establish current UI support.

This is an implementation inventory against [Blackjack-Requirements.md](Blackjack-Requirements.md), not certification of CVCX equivalence. Status describes the code and available fixtures. A supported item still needs its stated acceptance check before release. Partial means some behavior exists with a material gap. Open means no adequate implementation or verification was found. External means evidence or a separate service is needed.

Evidence keys refer to repository files. Native files are under `src/Blackjack.Native`, managed files under `src/Blackjack.Application`, desktop files under `src/Blackjack.Desktop/Views`. Test names refer to `tests`. No vendor installation or proprietary dataset was inspected.

## Scenario and game

| ID | Status | Evidence and remaining work |
|---|---|---|
| FLOW-01 | Partial | Repository and runner support saved runs; the current Results opens an archive. Game setup and simulation submission have no planned UI. |
| FLOW-02 | Partial | Results displays a saved result, projection and count wagers; broader chart coverage remains open. |
| FLOW-03 | Partial | Pricing supports custom wagers; Results repricing is limited to supported saved runs. |
| FLOW-04 | Partial | Backend workspace pins compare compatible runs; current Results has no comparison UI. |
| FLOW-05 | Partial | WorkspaceStore and WorkspaceChecks preserve named copies, ramps and pins in the backend; Results has no save or workspace UI. |
| FLOW-06 | Partial | RunRepository stores saved runs; current Results has no library UI. |
| FLOW-07 | Partial | ArchiveModel stores identity and coverage; check all provenance visible on screen. |
| FLOW-08 | Partial | NativePlan and Pricing enforce compatibility; verify all edit classifications in desktop. |
| FLOW-09 | Open | Game setup and its validation UI are unplanned. |
| GAME-01 | Partial | Managed runner compiles 1–8 decks and checks the single-deck hard-eight decision. Game setup UI is unplanned. |
| GAME-02 | Supported | cards_test and cards.cpp exercise finite shoe conservation and shuffle. |
| GAME-03 | Supported | cards.hpp and cards_test retain face identity. |
| GAME-04 | Supported | TablePlan cut boundary and table_test. |
| GAME-05 | Partial | Cut uses cards; verify all percentage/deck entry conversions and rounding. |
| GAME-06 | Supported | FixedRounds and table_test provide round-limited shoes. |
| GAME-07 | Partial | Stored runs can be selected by depth; broad 105-point series and display need verification. |
| GAME-08 | Supported | TableConfig seats and table_test cover multiple players. |
| GAME-09 | Open | Historical preset inventory and validated defaults are not established. |
| GAME-10 | Supported | TableConfig reservations and table_test cover seat order. |
| GAME-11 | Supported | ObserverHistory and cards/table fixtures track exposures per observer. |
| GAME-12 | Partial | round.cpp and table.cpp implement exposure and burns; verify all unseen-card cases. |
| GAME-13 | Supported | Shoe and table validation reject invalid cases; test exhaustion boundaries. |

## Rules

| ID | Status | Evidence and remaining work |
|---|---|---|
| RULE-01 | Supported | ReplayChecks matches all 16 profiles exactly with 1, 2, 6 and 8 decks. [Validation](Validation.md#phase-19--independent-engine-validation) records house edges. |
| RULE-02 | Supported | CompiledRules::dealer_hits and round_test. |
| RULE-03 | Partial | Rules double masks exist; mixed-deck override workflow needs verification. |
| RULE-04 | Supported | Rules::double_after_split and round_test. |
| RULE-05 | Supported | Rules::resplit_aces and hand cap in round.cpp. |
| RULE-06 | Supported | PairMode, max_hands_per_spot and hit_split_aces in round rules. |
| RULE-07 | Supported | Round actions and round_test fixtures. |
| RULE-08 | Supported | Hand totals and natural handling in cards.cpp and round.cpp. |
| RULE-09 | Supported | ReplayChecks covers early, late, split-hand and multi-card surrender by upcard, with peek and delayed dealers. |
| RULE-10 | External | Standalone V6 restriction inventory requires installation evidence. |
| RULE-11 | Supported | American peek and insurance phases in round.cpp. |
| RULE-12 | Supported | ReplayChecks matches all four liability policies on random shoes. Vendor wording of code 2 remains unverified. |
| RULE-13 | Supported | HandLedger and SpotLedger keep base and double stakes separately. |
| RULE-14 | Supported | Natural payout numerator/denominator in CompiledRules. |
| RULE-15 | Supported | ReplayChecks covers full insurance, naturals only and disabled. |
| RULE-16 | Supported | Round ledger net components in round.cpp. |
| RULE-17 | Open | Rules::bonus_count currently supports only the empty profile. |
| RULE-18 | External | Obtain verified bonus inventory and independent payout fixtures. |
| RULE-19 | Supported | round_test and round events reconcile settlement; inspect all-bust cases. |

## Counting, strategy, participation and analysis

| ID | Status | Evidence and remaining work |
|---|---|---|
| COUNT-01 | Supported | Custom integer tags, net per deck and initial RC. Runner checks an unbalanced system. |
| COUNT-02 | Supported | Runner checks Halves exposure totals, an unbalanced half-point count with a fractional start, and Red 7 with a hidden hole card. |
| COUNT-03 | Supported | CountDefinition initial and offset; strategy_test. |
| COUNT-04 | Supported | CountObserver and observer history; count_oracle_test. |
| COUNT-05 | Supported | An ace surplus adjusts the betting count and leaves the primary count unchanged; CountTextChecks. Weights for named systems are user input. |
| COUNT-06 | Partial | CountTextChecks verifies pivot-based and drift-removed true counts for Knock-Out tags, saved with their start and depth settings. Published TKO values are unverified. |
| COUNT-07 | Supported | CountObserver supports RC and TC; strategy_test. |
| COUNT-08 | Supported | CountSegment supports factors and lookup; strategy_test. Factors are checked through C#. Lookup tables are native-only. |
| COUNT-09 | Supported | divisor_unit_cards supports units; count oracle. |
| COUNT-10 | Supported | CountBasis discarded; count oracle. |
| COUNT-11 | Supported | estimation_cards and minimum_remaining_cards; count oracle. |
| COUNT-12 | Supported | CountDepth separates seen/dealt/discarded; table tests. |
| COUNT-13 | Supported | floor and truncate quantization; strategy_test. |
| COUNT-14 | Supported | nearest_up and nearest_even; strategy_test. |
| COUNT-15 | Supported | Decision and prebet snapshots in table.cpp. |
| COUNT-16 | Supported | Runner matches half-count raw buckets to direct whole-count runs under floor and truncate, including negative counts near zero. PricingChecks verifies whole-count wagers on half-count data. |
| COUNT-17 | Supported | Pricing count buckets retain outside ranges; PricingChecks. |
| PLAY-01 | Partial | Backend strategy definitions exist; named preset management and game setup UI remain unplanned. |
| PLAY-02 | Open | No strategy configuration UI is currently planned. |
| PLAY-03 | Partial | Short-deck chart adjustments and hard-eight scripted check. Full rule-specific chart equivalence is unverified. |
| PLAY-04 | Partial | StrategyEntry supports grids and fallbacks; strategy editing UI is unplanned. |
| PLAY-05 | Supported | StrategyVariant soft17; strategy_test. |
| PLAY-06 | Supported | StrategyVariant deck bounds; strategy_test. |
| PLAY-07 | Open | Full named index sets need verified data. |
| PLAY-08 | Supported | StrategyEntry predicates and action fallbacks; strategy_test. |
| PLAY-09 | Supported | CountSignal running supports RC overrides. |
| PLAY-10 | Supported | StrategyOrigin split distinguishes resplit; strategy_test. |
| PLAY-11 | Supported | CountTextChecks round-trips 500 exact-card entries through the saved JSON specification, 100 in each category, then compiles them and executes one from each. |
| PLAY-12 | Partial | CountTextChecks separates raw 2.49 from 2.50 and checks insurance by total and exact cards. Indices are per player config, not selected by deck count within one definition. |
| PLAY-13 | Partial | A separate insurance count changes only insurance decisions; CountTextChecks. The published Color of Blackjack values are not verified or shipped. |
| PLAY-14 | Supported | CompiledStrategy resolves priorities and legal actions; strategy_test. |
| PLAY-15 | Supported | Frozen run specifications in ArchiveModel and WorkspaceChecks. |
| SEAT-01 | Supported | Participation second gate and TablePlan; table_test. |
| SEAT-02 | Supported | Participation modes and gates; table_test. |
| SEAT-03 | Supported | DepthBand enter/leave/abandon; table_test, and ParticipationChecks through C#. |
| SEAT-04 | Supported | Participation return and wait policy; table_test, and ParticipationChecks through C#. |
| SEAT-05 | Supported | last_entry bounds entry; table_test, and ParticipationChecks through C#. |
| SEAT-06 | Supported | blocked_outcomes policy; table_test, and ParticipationChecks through C#. |
| SEAT-07 | Supported | shuffle_on_exit; table_test, and ParticipationChecks through C#. |
| SEAT-08 | Supported | search_rounds and residual activity; table_test, and ParticipationChecks through C#. |
| SEAT-09 | Supported | QuickEstimates takes separate entry and exit counts and refreshes win rate and comparative score; PricingChecks. It overstates time in play for wide gaps; see Participation.md. |
| SEAT-10 | Supported | QuickEstimates labels back-counting and two-spot estimates, refuses to combine them or switch mid-shoe, and offers a direct configuration; PricingChecks and QuickEstimateChecks. No UI. |
| SEAT-11 | Supported | Activity tracks played/watched/missed and hand counts; table_test. |
| SIM-01 | Partial | RunGroupAsync submits independent scenarios; no simulation submission UI is planned. |
| SIM-02 | Partial | The streaming runner completed 10 billion rounds without saving. [Phase 17](Validation.md#storage-and-recovery) published and repriced a real run above 256 MiB decoded. Whole-result desktop reads, V2 manifest size and replay staging still limit sample size. |
| SIM-03 | Partial | Worker count and progress CPU are visible. Benchmark sweeps cover 1–20 workers. Automatic tuning remains open. |
| SIM-04 | Partial | Background execution exists; OS low-priority mode unverified. |
| SIM-05 | Partial | Runner cancellation and progress exist; verify stop/save and ETA independently. |
| SIM-06 | Supported | SimulationRunner and RunArchive retain seeds and identities; count_oracle_test and Runner replay. |
| SIM-07 | Supported | RunArchive and ZstdFrame; Storage checks. |
| SIM-08 | Supported | histogram.cpp and aggregation.cpp; collection_test and PricingChecks. |
| SIM-09 | Supported | Joint products in aggregation; aggregation_test. |
| SIM-10 | Supported | NativePlan and Pricing check compatibility; WorkspaceChecks. |
| SIM-11 | Supported | Independent groups in aggregation and Pricing; batch uncertainty checks. |
| BET-01 | Partial | OptimizationSettings and Results pace input exist; flat spread UI is unplanned. |
| BET-02 | Supported | OptimizationSettings table and spot bounds; PricingChecks. |
| BET-03 | Partial | Backend calculators support risk, Kelly fraction, monetary and shape limits. Calculator UI is unplanned. |
| BET-04 | Supported | Continuous benchmark and chip search. Small cases are proven and larger profit searches report MaximumShortfall when the full chip grid is used. [Validation](Validation.md#phase-21--bet-optimizer-and-risk). |
| BET-05 | Partial | ChipMethod exposes four methods; verify distinct behavior and vendor equivalence. |
| BET-06 | Partial | Pricing supports custom and optimized wagers; a side-by-side UI is unplanned. |
| BET-07 | Partial | Backend supports locked wagers; no lock or fill UI is currently planned. |
| BET-08 | Partial | Depth bands match a full listing on small problems and are within 0.1% of the limit on two full-size games. [Validation](Validation.md#phase-21--bet-optimizer-and-risk). Results depth-band editing is not yet implemented. |
| BET-09 | Supported | Pricing and PricingChecks reweight first and second moments. |
| STAT-01 | Partial | PricingChecks reconciles original hand frequencies and grouped edge SE. Broader count display remains unplanned. |
| STAT-02 | Supported | Pricing reports average bet and edge; PricingChecks. |
| STAT-03 | Partial | PricingChecks verifies individual hand dispersion and pace scaling. Results displays hourly SD; expanded metric UI is unplanned. |
| STAT-04 | Supported | Ruin uses the selected chip ramp. Simulated bankrolls agree within about 1 point. [Validation](Validation.md#phase-21--bet-optimizer-and-risk). |
| STAT-05 | Partial | Calculators DI and comparative score; standardized score only in optimizer. |
| STAT-06 | Supported | Calculators N0 and CalculatorChecks. |
| STAT-07 | Supported | Calculators CE and ratio; CalculatorChecks. |
| STAT-08 | Partial | PricingChecks independently verifies grouped hourly, positive played fraction, edge, comparative score and fixed-benchmark SCORE SE. Benchmark refitting uncertainty and reference parity remain open. |
| STAT-09 | Supported | Pricing weighted moments and idle opportunities; PricingChecks. |
| STAT-10 | Supported | Calculator uses PriceResult or manual ReturnModel; CalculatorChecks. |
| CALC-01 | Supported | CalculatorChecks. Simulated bankrolls agree within 1 point from $1,000 to $30,000. [Validation](Validation.md#phase-21--bet-optimizer-and-risk). |
| CALC-02 | Supported | CalculatorChecks. Simulated 4,000-round ruin agrees within 1.3 points at $1,000 and 0.3 points from $3,000. [Validation](Validation.md#phase-21--bet-optimizer-and-risk). |
| CALC-03 | Partial | Calculators.Stop and CalculatorChecks cover modeled case; validate finite two-boundary diffusion against reference and limits. |
| CALC-04 | Partial | Calculators.Stop and CalculatorChecks cover modeled case; validate eventual two-boundary diffusion against reference and limits. |
| CALC-05 | Partial | Calculators.Stop and CalculatorChecks cover modeled case; validate finite success probability against reference and limits. |
| CALC-06 | Supported | CalculatorChecks. Doubling before ruin agrees within 0.5 points in simulated bankrolls. [Validation](Validation.md#phase-21--bet-optimizer-and-risk). |
| CALC-07 | Supported | CalculatorChecks. The 95% range held 94.5% to 95.1% of simulated sessions. [Validation](Validation.md#phase-21--bet-optimizer-and-risk). |
| CALC-08 | Partial | Calculators.Evaluate and CalculatorChecks cover modeled case; validate terminal inverse target against reference and limits. |
| CALC-09 | Supported | CalculatorChecks. The simulated chance of finishing ahead agrees within 0.3 points. [Validation](Validation.md#phase-21--bet-optimizer-and-risk). |
| CALC-10 | Partial | Calculators.FindBankroll and CalculatorChecks cover modeled case; validate finite success inverse against reference and limits. |
| CALC-11 | Partial | Calculators.FindBankroll and CalculatorChecks cover modeled case; validate eventual risk inverse against reference and limits. |
| CALC-12 | Partial | Calculators.FindRounds and CalculatorChecks cover modeled case; validate terminal time inverse against reference and limits. |
| LIB-01 | Open | No shipped verified precomputed library established. |
| LIB-02 | Open | Named historical strategy inventory not complete. |
| LIB-03 | Open | Named historical strategy inventory not complete. |
| LIB-04 | Open | Edition-specific strategy inventory unverified. |
| LIB-05 | Open | Licensed preset provenance and results absent. |
| LIB-06 | External | Standalone installation and vendor inventory needed. |
| LIB-07 | Partial | RunRepository supports a catalog; no library UI is planned. |
| LIB-08 | Partial | RunArchive validates and exports; verify rename/backup/removal and duplicate policy. |
| LIB-09 | External | Vendor manifest and sample counts require external evidence. |
| REPORT-01 | Partial | Workspace pins compare selected runs; ranked all-library report missing. |
| REPORT-02 | Partial | PenetrationReport plots actual cuts including adjacent 77 and 78. Multiple independent strategy series remain open. |
| REPORT-03 | Supported | The HTML penetration study charts benchmark SCORE, player advantage and N₀. Availability depends on saved runs. |
| REPORT-04 | Supported | Each compatible cut is repriced with a frozen ramp and an independent chip fit. Infeasible candidates are labeled. |
| REPORT-05 | Partial | Results shows summary and count contributions; Chapter 10 tables remain open. |
| REPORT-06 | Partial | AnalysisReport shades the central 95% model interval. A separate observed-result marker is pending. |
| REPORT-07 | Partial | Backend workspace data supports saved preferences; Results has no workspace UI. |
| REPORT-08 | Open | Customizable summary positions and layout restoration are not present in current Results. |
| REPORT-09 | Partial | Comparison export exists; verify spreadsheet labels and units. |
| REPORT-10 | Partial | Backend report generation exists; report and diagnostics UI is unplanned. |
| REPORT-11 | Open | Field-by-field help has not been designed. |
| REPORT-12 | External | Complete vendor chart/widget inventory requires standalone evidence. |
| LINK-01 | External | Remote published simulation service outside native scope. |
| LINK-02 | External | Online viewer and calculator service not implemented. |
| LINK-03 | Partial | Imported archive model exists; advanced 1–7 hand formats unsupported. |
| LINK-04 | External | Authorized casino data source and integration unavailable. |
| QA-01 | Partial | Trace events and native fixtures exist; user-facing complete trace needs verification. |
| QA-02 | Partial | ReplayChecks and a [second simulator](tests/Reference/README.md) match round for round in the settings they cover. Published house edges and Hi-Lo results by count agree. No outside simulator has been compared directly. |
| QA-03 | Partial | PricingChecks and CalculatorChecks cover arithmetic; confirm complete scale/time suite. |
| QA-04 | Supported | CalculatorChecks and pricing validation handle limiting cases. |
| QA-05 | Partial | Benchmark files exist; production UI p95 on reference hardware outstanding. |
| QA-06 | Open | Keyboard, locale, scaling and accessibility audit outstanding. |
| QA-07 | External | Vendor optimizer conventions and paired ramps need independent evidence. |
| QA-08 | External | Standalone option/default inventory needed. |
| QA-09 | Partial | CalculatorChecks cover inverse/tail cases; vendor comparison outstanding. |
| QA-10 | External | Installed V6 screen-by-screen audit needed. |

## Release gate

Supported denotes implementation evidence, not a passed release check. Run the exact acceptance checks in the requirements document and record fixture, expected/observed values, tolerance, build and outcome. Check independent model assumptions before comparing numerical results. External items need authorized vendor evidence or an explicitly scoped separate integration. No numerical or UI parity claim is established by this audit.

