# Simulator validation

## Rule and strategy checks

The managed scripted tests compare Hi-Lo to neutral tags, then check hard 16 against ten with surrender, stand and conditional stand. Invalid counts, duplicate overrides and thresholds without a count must fail. Storage tests check omitted default fields, legacy player JSON, distinct specification IDs and multiline strategy preservation.

The short-deck variants use selected total-dependent adjustments from the [single- and double-deck reference charts](https://www.888casino.com/blog/blackjack-strategy-guide/blackjack-charts/) and [double-deck rule discussion](https://www.888casino.com/blog/blackjack-strategy/how-play-double-deck-blackjack-game/). A scripted hard eight against six distinguishes the single-deck decision from the two- and six-deck decisions. The three-deck game uses the shoe chart. These checks do not establish optimal play for every rule set.

## Phase 19 — independent engine validation

### Exact replay

[ReplayOracle](tests/Runner/ReplayOracle.cs) deals, plays, counts and settles a known shoe with rules written separately from the engine. It takes only the count-free strategy chart from the engine. [ReplayChecks](tests/Runner/ReplayChecks.cs) shuffles shoes in C#, plays them through both, and compares every round's opening count, net result, splits, actions and insurance exactly. It runs with the ordinary Runner suite.

All 832,266 rounds matched in 98 rule profiles, 250 shoes each. They cover the 16 combinations of soft 17, double after split, late surrender and resplit aces with 1, 2, 6 and 8 decks. The rest cover restricted doubling, early surrender, extended late surrender, hand limits, mixed tens, hit split aces, insurance choices, 6:5 and all four delayed-dealer loss rules. Replaying with one rule deliberately wrong was detected for each of the four common rules and each delayed-dealer rule. This does not show that the strategy chart is optimal, or test extra seats, participation or custom counts. The first version copied two engine faults instead of catching them: the early surrender choices and an unnecessary dealer draw without a hole card. The [second simulator](#comparison-with-a-second-simulator) found both.

### All 16 rule combinations

```powershell
dotnet build tests/Validation -c Release -m:1
dotnet tests/Validation/bin/Release/net10.0/Validation.dll 200000000 profiles
dotnet tests/Validation/bin/Release/net10.0/Validation.dll 400000000 counts
dotnet tests/Validation/bin/Release/net10.0/Validation.dll 500000000 edges
```

Six decks, 78 cards cut off, one spot, no insurance, at least 200 million rounds each, seed 20261223, first stream 54. Every SE is about 0.008 points. These include the cut-card effect, so they sit slightly above published fresh-shoe figures.

| Dealer on soft 17 | Double after split | Late surrender | Resplit aces | House edge |
|---|---|---|---|---:|
| Stands | Yes | No | No | 0.4231% |
| Stands | Yes | No | Yes | 0.3573% |
| Stands | Yes | Yes | No | 0.3597% |
| Stands | Yes | Yes | Yes | 0.2927% |
| Stands | No | No | No | 0.5739% |
| Stands | No | No | Yes | 0.5067% |
| Stands | No | Yes | No | 0.4977% |
| Stands | No | Yes | Yes | 0.4274% |
| Hits | Yes | No | No | 0.6374% |
| Hits | Yes | No | Yes | 0.5690% |
| Hits | Yes | Yes | No | 0.5548% |
| Hits | Yes | Yes | Yes | 0.4872% |
| Hits | No | No | No | 0.7814% |
| Hits | No | No | Yes | 0.7124% |
| Hits | No | Yes | No | 0.6933% |
| Hits | No | Yes | Yes | 0.6247% |

### Published house edges

These reshuffle after every round to remove the cut-card effect, with at least 500 million rounds each. The reference is the [total-dependent table](https://wizardofodds.com/games/blackjack/appendix/15/) with no surrender and no resplitting aces. It does not state its hand limit; ours is four. Every SE is about 0.005 points and the largest gap is 2.3 SE. The check fails beyond 0.01 points plus four SE.

| Decks | Dealer on soft 17 | Double after split | Simulated | Published | Difference |
|---:|---|---|---:|---:|---:|
| 1 | Hits | No | 0.1984% | 0.1881% | +0.0103 |
| 1 | Hits | Yes | 0.0460% | 0.0438% | +0.0022 |
| 1 | Stands | No | 0.0002% | -0.0026% | +0.0028 |
| 1 | Stands | Yes | -0.1409% | -0.1442% | +0.0033 |
| 2 | Hits | No | 0.5310% | 0.5365% | -0.0055 |
| 2 | Hits | Yes | 0.3958% | 0.3911% | +0.0047 |
| 2 | Stands | No | 0.3282% | 0.3350% | -0.0068 |
| 2 | Stands | Yes | 0.2010% | 0.1923% | +0.0087 |
| 4 | Hits | No | 0.7182% | 0.7067% | +0.0115 |
| 4 | Hits | Yes | 0.5578% | 0.5617% | -0.0039 |
| 4 | Stands | No | 0.4978% | 0.4951% | +0.0027 |
| 4 | Stands | Yes | 0.3518% | 0.3530% | -0.0012 |
| 6 | Hits | No | 0.7544% | 0.7629% | -0.0085 |
| 6 | Hits | Yes | 0.6206% | 0.6184% | +0.0022 |
| 6 | Stands | No | 0.5535% | 0.5480% | +0.0055 |
| 6 | Stands | Yes | 0.4061% | 0.4062% | -0.0001 |
| 8 | Hits | No | 0.7849% | 0.7911% | -0.0062 |
| 8 | Hits | Yes | 0.6501% | 0.6468% | +0.0033 |
| 8 | Stands | No | 0.5817% | 0.5744% | +0.0073 |
| 8 | Stands | Yes | 0.4385% | 0.4329% | +0.0056 |

The table has no surrender or resplit-ace figures. Those are checked as [eight-deck rule effects](https://wizardofodds.com/games/blackjack/rule-variations/) on the player's return, each with an SE of about 0.007 points.

| Rule change | Simulated | Published |
|---|---:|---:|
| Dealer hits soft 17 | -0.206 | -0.22 |
| No double after split | -0.140 | -0.14 |
| Late surrender against ten | +0.073 | +0.07 |
| Resplit aces | +0.079 | +0.08 |

### Hi-Lo results by count

The reference is a published simulation with charts of [frequency](https://www.blackjackincolor.com/truecount1.htm) and [advantage](https://www.blackjackincolor.com/truecount2.htm) by true count. It used six decks, S17, DAS, late surrender, 4.81 decks dealt, half-deck estimates and truncated counts. The published values below were measured from chart pixels: about 0.15 points for frequency and 0.003 for gain. The gain scale was confirmed by the page's own statement that +1 is worth 0.79 points more than zero. Our runs match those settings, with at least 400 million rounds each. "Gain" is the advantage at a count minus the advantage at the count below.

| Count | Published frequency % | Alone | 1 other player | 3 other players | Published gain | Gain, 1 other player |
|---:|---:|---:|---:|---:|---:|---:|
| -4 | 2.8 | 3.152 | 2.908 | 2.817 | 0.456 | 0.598 ± 0.060 |
| -3 | 3.7 | 4.035 | 3.809 | 3.714 | 0.474 | 0.505 ± 0.045 |
| -2 | 7.8 | 8.238 | 7.929 | 7.779 | 0.501 | 0.473 ± 0.036 |
| -1 |  | 11.796 | 11.541 | 11.389 | 0.459 | 0.465 ± 0.027 |
| 0 |  | 41.583 | 41.936 | 42.474 | 0.718 | 0.720 ± 0.019 |
| +1 |  | 10.557 | 10.892 | 10.911 | 0.790 | 0.791 ± 0.020 |
| +2 | 7.7 | 7.096 | 7.459 | 7.509 | 0.593 | 0.556 ± 0.027 |
| +3 | 3.7 | 3.355 | 3.561 | 3.585 | 0.590 | 0.596 ± 0.037 |
| +4 | 2.8 | 2.509 | 2.701 | 2.725 | 0.659 | 0.618 ± 0.046 |
| +5 |  | 1.137 | 1.233 | 1.246 | 0.692 | 0.680 ± 0.062 |
| +6 |  | 0.922 | 1.003 | 1.017 | 0.727 | 0.719 ± 0.077 |

The reference does not state its number of players, how half decks are rounded, or whether aces can be resplit. It used over 100 playing deviations and ours used 22. Treat this as agreement with a closely matched source, not an exact reproduction. The program prints these without a pass limit.

**The unseen hole card matters when playing alone.** Under the [current reveal rule](Round-Execution.md) the hole card stays uncounted if the player has already busted, surrendered or had a natural. After a negative peek an unseen card under an ace or ten tends to be low, so the observed count runs low. In a separate one-player replay of 23 million rounds with exact counts and the same 4.81 decks dealt, always turning the card over raised +3 from 3.46% to 3.81% of rounds and +5 from 1.19% to 1.34%. A dealer who always shows the card would therefore give a solo player more high counts than we report. There is no setting for this yet.

## Phase 21 — bet optimizer and risk

```powershell
dotnet build tests/Validation -c Release -m:1
dotnet tests/Validation/bin/Release/net10.0/Validation.dll 100000000 optimizer
dotnet tests/Validation/bin/Release/net10.0/Validation.dll 300000000 heldout
dotnet tests/Validation/bin/Release/net10.0/Validation.dll 100000000 risk
```

[BetChecks](tests/Validation/BetChecks.cs) holds these checks. They take several minutes and are not part of the routine suites. The full-size games use six decks, 78 cards cut off, S17, DAS, late surrender, Hi-Lo with insurance at +3 and no other playing deviations, seed 20261223. Two-spot games play the second spot from +2.

### Faults found and fixed

- **Bets stuck at the minimum.** The old search moved one count at a time. With nondecreasing bets, a rare high count with unlucky results blocked every raise below it. For $10,000, $10–$120 and 13.5% risk it returned a ramp losing $3.31 an hour. The search now solves the ramp by dynamic programming for a range of charges on squared returns, then improves the best result. It returns $21.75 an hour on the same sample.
- **$0 at unseen counts.** Counts the sample never reached now repeat the nearest fitted bet. They stay at zero beyond a count where the spot sits out.

`MaximumShortfall` reports how much more mean profit any legal chip ramp within the risk limit could earn on the fitted sample. It is zero for a proven answer and null when no limit was established, for example for the desirability index or when the chip grid was too large to use in full.

### Small problems

A separate search listed every legal ramp in 2,000 random problems with chips, two correlated spots, depth bands, locks, exposure and increase limits, both objectives and partial Kelly. All 1,482 answers marked proven were best. All 91 problems with no legal ramp were refused. Of 427 unproven answers, 221 could meet the risk limit: 216 were best, the worst was 2.1% short, and none missed a ramp that met the limit. No legal ramp beat the benchmark. Another 190 generated problems were too large to list and were skipped.

### Full-size problems

100 million rounds. The upper limit comes from a separately written calculation. Hourly figures assume 100 hands.

| Spots | Bankroll | Chip | Spread | Depth bands | Won per hour | At most possible | Shortfall at most |
|---|---:|---:|---:|---:|---:|---:|---:|
| 1 | $10,000 | $5 | 12 | 1 | $21.75 | $21.84 | 0.39% |
| 1 | $10,000 | $5 | 20 | 1 | $26.50 | $26.56 | 0.21% |
| 1 | $30,000 | $5 | 30 | 1 | $79.11 | $79.36 | 0.31% |
| 1 | $10,000 | $5 | 12 | 3 | $21.92 | $21.94 | 0.10% |
| 2 | $10,000 | $5 | 12 | 1 | $23.09 | $23.15 | 0.26% |
| 2 | $10,000 | $5 | 20 | 1 | $25.43 | $25.46 | 0.13% |
| 2 | $30,000 | $5 | 30 | 1 | $88.22 | $88.23 | 0.01% |
| 2 | $10,000 | $5 | 12 | 3 | $23.47 | $23.48 | 0.03% |

With $5,000 and a $10 minimum, or $10,000 and a $25 minimum, the calculation shows that no ramp meets 13.5% risk. The optimizer reports that it missed the limit.

### Ramps priced on another simulation

Each ramp was fitted on its own sample and priced on a separate 300 million rounds. $10,000, $10–$120, 13.5% risk target, six fits per size.

| Spots | Rounds fitted | Won per hour, own sample | Won per hour, other sample | Fitted on the other sample | Highest risk of ruin there |
|---|---:|---:|---:|---:|---:|
| 1 | 1 million | $21.15 | $19.15 | $20.11 | 20.8% |
| 1 | 10 million | $20.30 | $19.99 | $20.11 | 16.1% |
| 1 | 100 million | $21.20 | $20.68 | $20.11 | 15.0% |
| 2 | 1 million | $24.96 | $22.62 | $24.55 | 19.5% |
| 2 | 10 million | $24.09 | $24.05 | $24.55 | 14.3% |
| 2 | 100 million | $23.86 | $24.12 | $24.55 | 13.6% |

A ramp can beat the one fitted on the other sample by exceeding the risk limit there. Small samples mostly understate risk, so prefer at least 100 million rounds before relying on a risk target.

### Simulated bankrolls

40,000 bankrolls per row were played through 2 million real shoes (87 million rounds), in dealt order and drawn with replacement. The formula uses the same pool's mean and variance. Standard errors are at most 0.25 points. "Broke at zero" lets a player bet more than they have left. The stricter rule stops when the next bet is unaffordable.

| Bankroll | Bets | Broke at zero | Cannot cover next bet | Formula | Doubled first | Formula |
|---:|---|---:|---:|---:|---:|---:|
| $1,000 | $10–$120 | 75.28% | 76.50% | 76.17% | 56.57% | 56.76% |
| $3,000 | $10–$120 | 43.69% | 44.28% | 44.19% | 69.52% | 69.35% |
| $5,000 | $10–$120 | 25.02% | 25.54% | 25.64% | 80.05% | 79.59% |
| $10,000 | $10–$120 | 12.98% | 13.31% | 13.19% | 88.54% | 88.35% |
| $10,000, 5% target | $10–$120 | 6.37% | 6.49% | 6.57% | 93.94% | 93.83% |
| $30,000 | $10–$120 | 2.35% | 2.38% | 2.29% | 97.69% | 97.76% |

Over 4,000 rounds the largest gap was the $1,000 bankroll: 45.3% simulated and 46.6% by formula. Variance between whole shoes was 0.994 to 0.997 of the model's, so high counts arriving together barely matter here. The 95% range held 94.5% of 100-round sessions and 95.1% of 40,000-round sessions.

The formulas still assume fixed bets, independent rounds and no money added or removed. This covers one game with one spot. It does not cover resizing bets as the bankroll changes, two-spot ruin or larger spreads. The inverse calculators solve these same formulas and are covered by [CalculatorChecks](tests/Analysis/CalculatorChecks.cs).

## Comparison with a second simulator

The [reference simulator](tests/Reference/README.md) is a separate implementation of the rules. It deals the same shoes as the engine and compares every round, then compares long-run averages with its own shuffles. Its notes record results, the engine faults it found and what it does not cover.

## Phase 11B — count audit and production runner scaling

[count_oracle_test](tests/count_oracle_test.cpp) is part of CTest. It replays 32 six-deck shoes with seed 42 and stream 54. Its own tag arithmetic uses only public reveals. The denominator uses all dealt cards, including unseen cards. It floors negative fractions using integer division and a remainder correction. Across 1,383 rounds and 19 occupied buckets it matched frequencies, total net ticks and squared ticks exactly, including +3. This checks the count and aggregation against a separate calculation using the same engine settlements. A second engine or a published, rule-matched per-count distribution would provide additional independent evidence.

The [runner benchmark](benchmarks/Runner/Program.cs) uses the Phase 11A cut-card baseline. It includes runner setup, simulation, ordered delivery and exact managed aggregation into count buckets. It excludes archive writing, pricing, the desktop and the final digest calculation. Peak working set covers the whole process. SHA-256 covers each occupied count, its rounds, original and split hands and exact moment totals in count order. Compare fingerprints only for identical targets and settings. A final whole batch can take the result above the requested minimum.

Run these commands in PowerShell after building native Release. The sweep checks every run against the same expected digest and reverses worker order on alternating passes. The long runs are separate so ordinary regression checks stay short.

```powershell
dotnet build benchmarks/Runner -c Release -m:1
./benchmarks/Runner/Measure.ps1 -ReferenceHash ef90de145866edcfd825af95769fa53cecd26cb3c9ed8e5a693258528d83eec4 | Export-Csv build/scaling.csv
foreach ($target in 100000000,1000000000,10000000000) {
    dotnet benchmarks/Runner/bin/Release/net10.0/Runner.dll $target 20
}
```

### Windows x64 Release results

Seed 20261223, first stream 54, 64 shoes per batch, 20 workers. These individual sustained observations were taken after the count arithmetic shortcut and before spot storage reuse.

| Dealer rounds | Seconds | Million rounds/s | Peak working set (MiB) | Result digest prefix |
|---:|---:|---:|---:|---|
| 100,001,639 | 5.583 | 17.91 | 45.8 | 373a36c902ef |
| 1,000,002,035 | 64.253 | 15.56 | 44.9 | be08ccfc33a6 |
| 10,000,001,869 | 672.291 | 14.87 | 45.3 | 4df0d4983f74 |

Three sweeps of 10,002,184 rounds per process produced identical per-count fingerprints in all 15 runs. Median throughput was 2.36, 7.19, 12.06, 15.03 and 15.83 million rounds/s with 1, 4, 10, 16 and 20 workers respectively. Twenty workers gave 6.7× the single-worker rate. The last four workers added about 5% throughput. This test excludes active desktop rendering and does not establish the preferred interactive worker count.

### Optimization and regression protocol

The count reducer skips integer, zero and already coprime work where possible. A three-pair comparison showed no clear throughput improvement from that change alone. Inspecting the round loop then identified two repeated allocations for a single active spot. The table now transfers the last round's spot and hand vector capacity to the next round within the shoe. Traced rounds retain their own ledgers. A scripted push tests that changed seats, previous splits, insurance, liability and prior money do not leak into the next round.

For the paired Release comparison, retain a copy of the original runner directory before rebuilding the native DLL and runner. Alternate old/new, new/old, old/new for 100 million rounds at 20 workers, comparing the entire digest after each run. Median rates were 16.755 million rounds/s originally and 20.087 million rounds/s with both changes, a 19.9% increase. All six runs matched digest `373a36c902ef02da50b4ed9649e6836d38691180375b5990d77db39211171ee1`. Rates vary with machine load and sustained clock speed.

After storage reuse the 1,000,002,035-round test took 54.901 s (18.21 million rounds/s, 45.4 MiB peak) and matched the prior billion-round digest exactly. Repeating the three short sweeps on the optimized build yielded median rates of 2.70, 8.38, 13.83, 18.18 and 18.83 million rounds/s at 1, 4, 10, 16 and 20 workers. All 15 fingerprints matched. The ten-billion run above predates storage reuse. At that time, 17 native tests, managed runner and analysis checks passed after rebuilding. These are historical results, not evidence for the current desktop.

## Phase 11A — six-deck regression checks

These historical runs predate the Phase 19 program, which now runs all 16 profiles. Build native Release first. The argument is the minimum number of dealer rounds per cut-card scenario. Use 1000000 for a quick check or reproduce the recorded run below.

```powershell
dotnet build tests/Validation -c Release -m:1
dotnet tests/Validation/bin/Release/net10.0/Validation.dll 100000000
dotnet build tests/Analysis -c Release -m:1
dotnet tests/Analysis/bin/Release/net10.0/Analysis.dll
```

Seed 20261223, first stream 54, one spot, 3:2, US peek, double on any two, up to four hands and no insurance. The baseline stands on soft 17, allows doubling after splitting, disallows surrender and disallows resplitting aces. Each variant changes one rule and retains the engine's fixed six-deck strategy. House edge is the negative mean unit return per initial wager. Group SE uses residuals of batch profit minus pooled player mean times batch rounds. Batches contain 64 shoes with 78 cards cut off. Scenarios reuse streams, so their estimates may be correlated.

| Game | Dealer rounds | House edge | SE in percentage points |
|---|---:|---:|---:|
| Baseline | 100,001,639 | 0.4167% | 0.0116 |
| Hit soft 17 | 100,002,669 | 0.6419% | 0.0116 |
| Disable double after split | 100,001,155 | 0.5641% | 0.0114 |
| Allow late surrender | 100,002,544 | 0.3560% | 0.0114 |
| Allow resplitting aces | 100,000,780 | 0.3487% | 0.0116 |
| Baseline, first round only | 100,000,768 | 0.4215% | 0.0116 |

The first-round check isolates the [cut-card effect](https://wizardofodds.com/games/blackjack/cut-card-effect/) by reshuffling every round. The program always targets at least 100 million rounds for this game, finishes the last 1,024-shoe group and checks that every prebet count is zero. The estimate was 1.32 SE from the [six-deck total-dependent reference of 0.4062%](https://wizardofodds.com/games/blackjack/appendix/15/). A deviation above four SE, about 0.046 percentage points, fails this smoke test. The other scenarios are diagnostics. At that time the H17 and no-DAS variants retained the baseline strategy, so exact agreement with rule-optimized tables is not expected.

The CLI prints all floored Hi-Lo count frequencies and conditional player returns. At TC 0 the baseline observed 26.2502% of rounds with −0.1793% player EV. At +3 it observed 3.3729% with +1.2594% EV. See [Phase 19](#hi-lo-results-by-count) for the outside comparison. The analysis checks separately verify an eight-opportunity ledger with two correlated spots, unequal wager repricing, paired differences, DI, comparative score and modeled ruin. A benchmark stake scaling check verifies standardized SCORE at 13.5% modeled ruin on $10,000.

Use small, targeted checks at the layers where failures can occur. Track each test or fixture against relevant [requirements](Blackjack-Requirements.md) and retain seeds, input versions and reproduction commands with failures. A full second engine and Lean proofs are optional follow-up work. Neither is a gate for implementing the simulator or validating its production path.

## Native build and tests

Use Windows x64, Visual Studio 2022 with **Desktop development with C++** (MSVC v143 and Windows SDK), and CMake 3.21 or newer with `cmake` and `ctest` on PATH. Run these commands in PowerShell from the repository root. The native project needs no .NET SDK.

```powershell
cmake -S . -B build/native -G "Visual Studio 17 2022" -A x64
cmake --build build/native --config Release
ctest --test-dir build/native -C Release --output-on-failure
```

Expect ten passes. The [boundary test](tests/abi_test.cpp) compares DLL output against the C++ collector, including each undersized transfer buffer. The other nine tests use the C++ engine objects built for the DLL. Rebuild after edits before rerunning CTest.

### Managed runner

After the native Release build, use the .NET 10 SDK on Windows x64. The test project copies the DLL from `build/native/Release`.

```powershell
dotnet build tests/Runner -c Release -m:1
dotnet tests/Runner/bin/Release/net10.0/Runner.dll
```

The [test driver](tests/Runner/Program.cs) verifies scripted surrender and split/double settlement, signed 128-bit reconstruction, short-buffer replay, invalid inputs, ordered commits under forced out-of-order completion, minimum-round overshoot, per-scenario failure isolation, early stop and cancellation. The one-worker and four-worker replays compare every returned value except retry counts.

For SIM-03–06, the Release run on an i9-13900H used seed 42, first stream 54 and 2,048 shoes in batches of 16. Both runs completed 89,128 dealer rounds. One worker reached 1.65 million rounds/s and four reached 5.92 million rounds/s. Median time from requesting cancellation at the first commit to returning after draining workers was 0.43 ms and 1.16 ms respectively over five trials. These local measurements include managed batch conversion and omit storage and rendering.

The [scheduler](src/Blackjack.Application/SimulationRunner.cs) defaults to one fewer than the available logical processors, with a minimum of one. Automatic batching currently uses 16 shoes capped by the plan limit. Each scenario reserves a disjoint stream range for its seed. Treat callback data as provisional until the terminal status is Completed or SavedEarly. Discard provisional batches on failure or cancellation. Use [RunAndSaveAsync](src/Blackjack.Application/Storage/RunPublication.cs) to publish the accepted result.

The [managed configuration](src/Blackjack.Application/Simulation.cs) exposes the six-deck American peek profile, Hi-Lo or non-counting players, ordered X/Y seats, rounded-count participation thresholds and per-player collection. Custom strategy grids, delayed dealer rules and detailed event traces remain native-only. The adapter pins pooled transfer buffers during each call and holds the plan through retry and conversion.

### Storage and recovery

After the native Release build, run the [storage checks](tests/Storage/Program.cs) in two processes from the repository root. A fresh directory keeps each run independent. The offline process rejects attempts to load the simulator DLL.

```powershell
$root = "build/store-" + [guid]::NewGuid().ToString("N")
$test = "tests/Storage/bin/Release/net10.0/Storage.dll"
dotnet build tests/Storage -c Release -m:1
dotnet $test save $root build/native/Release/blackjack_native.dll
dotnet $test offline $root
```

The writer runs two cuts, 78 and 77, with no analysis settings. The reader compares every stored key, counter, joint outcome and moment to the original batches. It checks incomplete and duplicate publication, a fresh catalog, recovery after rename, missing files, invalid versions and digests, and legacy binary64 bit preservation. One test corrupts an unrelated frame and opens only the requested player and group, then verifies that opening the whole archive fails.

#### Phase 17 bounded storage

Windows x64 Release, .NET SDK 10.0.400, .NET 10.0.16, VS 2022 MSBuild 17.14.10, BJARCHV2 2.0. The native Release rebuild and 17 CTest cases passed. The solution, Runner, Analysis and Storage built with zero warnings or errors. Runner, Analysis and Storage save/offline passed. The new offline reader also passed against a fresh copy of the pre-change V2 source folder, run ID and expected payload.

The native regression retains the first batch and forces the rest to disk. It compares exact rows, joint outcomes, replay, coverage, profit, variance and grouped errors against the same inputs held in memory. It exercises stop-and-save, discard, injected spill I/O failure, sibling isolation and temporary file cleanup. The offline split-frame fixture uses 192-byte chunks and checks all five families, canonical hashes and duplicate keys across frame boundaries. Analysis also checks interleaved groups against materialized results.

The large-file harness was removed on 2026-12-25. These are its recorded results.

Both runs used seed 42, first stream 54, four workers, 256 shoes per batch, one two-spot player and all optional families. The save process replayed the first and last groups independently against the DLL. The offline process rejected simulator DLL loads, checked that refusing a whole-array read left the catalog verified, read a selected group, and repriced the full player with unequal X/Y wagers. Rounds and opportunities matched. The first archive also imported into a fresh verified catalog in 4.476 s.

| Measurement | 122,880 shoes | 245,760 shoes |
|---|---:|---:|
| Statistical groups | 480 | 960 |
| Dealer rounds and opportunities | 4,386,590 | 8,772,396 |
| Decoded payload bytes | 416,443,282 | 832,913,624 |
| Final archive bytes | 36,056,971 | 66,546,715 |
| Sampled peak spill bytes | 429,677,138 | 870,422,469 |
| Sampled peak save directory bytes | 465,841,205 | 937,084,488 |
| Save process peak working set bytes | 144,031,744 | 145,944,576 |
| Offline process peak working set bytes | 81,170,432 | 83,165,184 |
| Save time in seconds | 15.969 | 31.309 |
| Offline reopen and pricing time in seconds | 9.512 | 15.022 |
| Profit in dollars | 10,302 | 40,504 |
| Variance | 115.80509844903071 | 115.877341319806 |
| Grouped SE of mean profit | 0.004869214193290664 | 0.003544155882962131 |

Disk figures sample file lengths every 100 ms and may miss brief peaks. Working sets include the runtime and test harness. Doubling the decoded data added under 2 MiB of peak working set in each process on this machine. These observations cover the tested batch size and coverage. See [storage limits](Storage.md#working-memory-and-disk) for constraints on individual batches, replay metadata, result arrays and histogram output.

### Native engine checks

| Test | Coverage | Related requirements |
|---|---|---|
| [cards_test](tests/cards_test.cpp) | All 52 packed faces, soft totals, capacity, locations, scripted prefixes, PCG32 reference words, rejected triples, replay and conservation through eight decks | GAME-01–03, GAME-11, GAME-13, SIM-06 |
| [round_test](tests/round_test.cpp) | Ordered exposure and action traces, both dealer sequences, surrender, insurance, split and resplit order, doubles, soft 17, exact spot settlement and all four delayed-natural liability policies | GAME-11–13, RULE-07–16, RULE-19, QA-01 |
| [strategy_test](tests/strategy_test.cpp) | Exact tags, depth conventions, negative ties, conversion segments, side counts, ordered exceptions, pair fallback and legal masks | COUNT-04, COUNT-15, PLAY-03, PLAY-15 |
| [table_test](tests/table_test.cpp) | Cut and fixed-round stops, burns, first exposure per observer, simultaneous entry and exit, cooldowns, X/Y outcome masks, residual search and storage order | GAME-04, GAME-06, GAME-08, GAME-10–13, SEAT-01–08, SEAT-11 |
| [count_oracle_test](tests/count_oracle_test.cpp) | Six-deck Hi-Lo reconstructed independently from public reveals, before every round and decision, and money by count | COUNT-15, PLAY-15, SIM-06, SIM-09, QA-01 |
| [exact_test](tests/exact_test.cpp) | Signed limb arithmetic, carry, extrema, width transitions and rejection beyond 128 bits | SIM-02, SIM-08 |
| [histogram_test](tests/histogram_test.cpp) | Exact signed pairs, page allocation, budget failure, ordered export and reuse against a map | SIM-08–11 |
| [collection_test](tests/collection_test.cpp) | Mixed 64/128-bit columns, insufficient budgets, failed-batch reset, count tails, fractional keys and unavailable counts | SIM-02, SIM-08–11 |
| [aggregation_test](tests/aggregation_test.cpp) | Rebuild occupied rows from ledger events, reconcile all activities and optional families, change the +3 wager, compare repeated batches and separate workers | SIM-08–11, BET-08–09, SEAT-11 |

### Optimized benchmarks

Benchmarks are separate from the default build and test suite. After configuring above, build and run the fixed-seed six-deck shuffle comparison.

```powershell
cmake --build build/native --config Release --target benchmark_shuffle
.\build\native\benchmarks\Release\benchmark_shuffle.exe original
```

The [shuffle benchmark](benchmarks/shuffle.cpp) checks the generators and shuffle variants, then prints median times, ranges and a checksum. Compare timings on the same machine and toolchain. This measures synthetic shoe preparation and draws. Other opt-in targets are `benchmark_count_tags`, `benchmark_strategy` and `benchmark_accumulation`.

For full rounds including production collection, occupied-slot reset and export, run the [collector benchmark](benchmarks/collector.cpp).

```powershell
cmake --build build/native --config Release --target benchmark_collector
.\build\native\benchmarks\Release\benchmark_collector.exe
```

On December 23, 2026, a Windows x64 Release build with MSVC 19.44 on an Intel Core i9-13900H produced these single-worker medians. Each mode warmed up once and repeated five identical 500-shoe batches with seed 42, stream 54, six decks, a cut at 78, Hi-Lo, and a second spot at rounded TC ≥ +3. Coverage used floored raw half-count keys and individual card depths. Each batch contained 21,278 rounds and occupied 4,075 of 56,864 slots. Distribution returned 10,652 joint rows.

| Mode | Dealer rounds/s | Reset µs | Dense bytes | Retained histogram bytes |
|---|---:|---:|---:|---:|
| Standard | 2,178,359 | 20.9 | 3,868,016 | 0 |
| Extended | 1,878,072 | 52.8 | 12,056,432 | 0 |
| Distribution | 1,858,827 | 35.6 | 3,868,016 | 734,400 |

Timings include reset and exclude plan compilation. Memory figures cover [collector storage](Aggregation.md#native-collector). Machine load and compiler settings affect throughput. These measurements do not establish parallel scaling or UI responsiveness.

**Phase 1 verification.** With CMake 4.2.3 and MSVC 19.44.35209 on Windows x64, both the working tree and a fresh source-only copy passed all six Release tests and printed shuffle checksum `4220538812977` in `original` mode. This is a reference for that toolchain, since the benchmark includes standard library distributions.

## Production checks to build

| Method | Scope |
|---|---|
| C++ unit tests | Exercise card and count updates, legality, settlement components, overflow bounds, checked arithmetic, occupied-slot reset and deterministic reductions. Include supported extremes and rejected inputs |
| Scripted shoes | Supply fixed faces and, where applicable, forced actions through diagnostic entry points. Reconcile ordered deals, reveals, decisions, ledgers and batch counters by hand. Cover both dealer hole-card procedures, split and double interactions, simultaneous seat changes, forced shuffle, exposure order, pre-round cuts and residual search |
| Property tests | Generate table, rule and play states satisfying the engine’s preconditions. Check conservation of cards, established count and activity identities, valid legal actions and exact ledger reconciliation. Save seed, configuration and generated sequence on failure. Shrink the case while preserving validity and the failure. Generate malformed configurations separately to check rejection |
| Independent mathematical calculators | Implement small standalone examples for tick payoffs, wager-weighted moments, covariance or an enumerable toy shoe. Use exact arithmetic where possible and a separate derivation or enumeration, so comparisons can expose a production formula or implementation error |
| Statistical checks | Declare the expected quantity, null or reference model, sampling unit, sample size and tolerance or interval before running. Use independent shoes or groups and account for overlap in paired comparisons. Check expected means, variation and interval coverage with suitable repeated samples. Report seed and uncertainty alongside results |
| Deterministic regression | Freeze small expected traces and aggregates by version. Replay fixed batch streams across worker counts, retry insufficient capacity, reopen archives and reproduce shallow runs from the saved shared horizon. Compare exact fields exactly and apply a documented tolerance only to derived numeric results |

## Boundary coverage

Run integrated cases through the production C# adapter and its versioned `LibraryImport` calls. Check sizes, alignment where relevant, field offsets, width metadata, signed value reconstruction from both limbs, capacities and schema validation on each supported target. Compare the same scripted inputs through C++ and C# against independently expected outcomes. Force short buffers, overflows, unsupported versions, failed compile validation and cancellation during calls. Verify ownership, retry identity, deterministic committed rows, absence of duplicate batches and correct plan lifetime. Round-trip narrow and wide moments, legacy precision and sample lineage through storage without calling C++ when reopening saved data. See the [contract register](Data-Contracts.md#simulator-contract-register).

## Results reference sample

A historical six-deck saved result used with 128 shoes, seed 42, first stream 0, 78 cards cut off, 5,575 original hands, $10,000 bankroll and 100 original hands/hour. The two rows come from its exported comparison, with 100-hour endpoints independently calculated from the unrounded hourly figures. Run IDs vary. Only the X wager at +3 changes.

| +3 | Sample profit | Win/hour | SD/hour | 100 h expected | 5th percentile | 95th percentile |
|---|---:|---:|---:|---:|---:|---:|
| $50 | $2,955 | $53.00 | $325.09 | $5,300.45 | −$46.88 | $10,647.77 |
| $75 | $2,930 | $52.56 | $343.82 | $5,255.61 | −$399.79 | $10,911.00 |

The extra $25 loses one net betting unit in this particular sample. The +3 hourly contribution and total hourly win should therefore both change by −$25 × 100 / 5,575 before rounding. Other counts stay fixed. Undo should restore the first row. The 90% range describes outcomes at the selected time. Its half-width at 100 hours is approximately 1.644854 × 10 × hourly SD.

## Analysis and desktop walkthrough

The [saved-run analysis](completed/Analysis-Plan.md) checks use a three-group individual ledger to verify hourly, edge, positive played fraction and comparative score errors. A second fixture checks standardized SCORE uncertainty conditional on fixed benchmark wagers. The tests also cover unequal groups, coarse histograms, unsupported players, zero-variance omissions, separate hand and round dispersion, and exported metrics.

After the [Release build](README.md#build-and-launch), run the analysis checks from the repository root in PowerShell:

```powershell
dotnet build tests/Analysis -c Release -m:1
dotnet tests/Analysis/bin/Release/net10.0/Analysis.dll
```

The earlier Workbench and Results walkthroughs exercised the retired shell; their commands and reported timings do not verify the current UI. Recheck Results using the [plan](Results-Plan.md), a supported saved archive and the reference values above. Verify empty state, opening a result, wager edits and undo, the projection, stale replies, errors and resize behavior. Measure actual frame presentation separately from control updates.

For the current Results walkthrough, provide a compatible `.bjarchive` fixture and a fresh output folder. The historical values above apply only to the matching 128-shoe fixture.

```powershell
$fixture = 'C:\path\to\fixture.bjarchive'
$results = Join-Path 'build' ('results-' + [guid]::NewGuid().ToString('N'))
dotnet src/Blackjack.Desktop/bin/Release/net10.0/Blackjack.Desktop.dll --verify-results $results $fixture
Get-Content (Join-Path $results 'results-walkthrough.txt')
```

A successful log ends in `PASS`; a failed run writes `failure.txt`. The walkthrough tests the current shell against the supplied archive.

## Cards left at the cut

The engine checks the cut between rounds. A draw from an empty shoe during a round fails the batch and therefore the run. The table shows the deepest cut that failed and the first clean cut, stepping by two cards, over 4 million shoes per row. All seats played basic strategy with H17, DAS, resplit aces and no surrender (2026-12-24).

| Seats | 2 decks: failed / clean | 6 decks: failed / clean | Warning below |
|---|---|---|---|
| 1 | 17 / 19 | 19 / 21 | 25 |
| 2 | 20 / 22 | 24 / 26 | 30 |
| 4 | 26 / 28 | 30 / 32 | 40 |
| 7 | 41 / 43 | 41 / 43 | 55 |

The warning uses 20 cards plus 5 per seat. The additional trials below cover more decks, one card-heavy custom strategy and fixed-round shoes. Longer runs and other strategies and rules remain unmeasured.

### Fixed-round shoes (2026-12-24)

With zero burns, H17, DAS, resplit aces, no surrender, four hands and basic strategy, the table gives the largest tested fixed-round count that completed 4 million shoes without exhaustion. The next round failed before 4 million completed shoes in every case. Independent batches used 1,000 shoes and stopped issuing work on the first failing batch; already-running batches may finish. This is evidence, not a guarantee, especially for longer runs or other strategies.

| Decks | 1 seat | 2 seats | 4 seats | 7 seats |
|---|---:|---:|---:|---:|
| 1 | 6 | 4 | 2 | 1 |
| 2 | 14 | 9 | 5 | 3 |
| 4 | 31 | 21 | 12 | 7 |
| 6 | 49 | 32 | 19 | 11 |
| 8 | 67 | 44 | 26 | 16 |

A proposed conservative warning is `fixed rounds > floor((52 * decks - burns - 15) / (5 * seats + 2))`, with a minimum threshold of zero. It stays below every measured clean limit, leaving at least one full round of margin except one deck/seven seats, where it equals the one-round clean result. It accepts one round for each tested zero-burn table; for example, it accepts five rounds with one deck/one seat and three with one deck/two seats. Burns and custom strategies were not measured for this formula. It is a warning, not a safe maximum.

### Further cut trials (2026-12-24)

Same basic-strategy rules and method as above; failed / clean cuts step by two cards, with 4 million completed shoes at each clean cut. Failed batches stop the case early. With one deck and seven seats the first cut tested was 51, the highest legal value; all legal values are below the current warning line of 55.

| Seats | 1 deck | 4 decks | 8 decks |
|---|---|---|---|
| 1 | 15 / 17 | 17 / 19 | 19 / 21 |
| 2 | 20 / 22 | 24 / 26 | 24 / 26 |
| 4 | 26 / 28 | 28 / 30 | 34 / 36 |
| 7 | 35 / 37 | 39 / 41 | 39 / 41 |

The custom chart hits hard totals below 17 and soft totals below 18 and prioritizes splitting all pairs when legal. It uses the same rules and sample size:

| Seats | 2 decks: failed / clean | 6 decks: failed / clean | Current warning below |
|---|---|---|---:|
| 1 | 19 / 21 | 21 / 23 | 25 |
| 2 | 28 / 30 | 26 / 28 | 30 |
| 4 | 38 / 40 | 38 / 40 | 40 |
| 7 | 49 / 51 | 49 / 51 | 55 |

No case failed at the current `20 + 5 * seats` boundary, so retaining it is supported by these samples. The margin is narrow: for two and four seats the custom chart's first clean cut equals the boundary, with a failure just two cards below. Four million clean shoes do not prove that boundary safe, and other charts and rule combinations were not tested.


### Large SetupRun results (2026-12-24)

Using `GameSetup.Default`, automatic `BatchShoes`, the default Results ramp, 18 workers on a 20-logical-processor machine, and a new temporary repository for each run. All runs published. Sizes below are total repository footprints, including catalog files, because the first harness version did not separately report the archive size; they are upper bounds, not exact archive sizes. Times include opening and pricing when successful. On failures they end at the failed whole-run open. Temporary repositories were deleted.

| Recorded players and flags | Target rounds | Groups | Repository bytes | Whole open / pricing | Seconds |
|---|---:|---:|---:|---|---:|
| 2 Standard | 1,000,000,000 | 335 | 23,874,813 | yes / yes | 130.8 |
| 3 Standard | 1,000,000,000 | 333 | 35,470,969 | no / unavailable | 235.5 |
| 1 all four flags | 1,000,000,000 | 333 | 60,952,329 | no / unavailable | 131.2 |
| 4 all four flags | 100,000,000 | 34 | 25,875,042 | no / unavailable | 94.8 |
| 3 Standard | 500,000,000 | 185 | 20,797,407 | yes / yes | 117.1 |
| 3 Standard | 750,000,000 | 250 | 28,120,451 | yes / yes | 155.7 |
| 1 all four flags | 100,000,000 | 70 | 12,335,133 | yes / yes | 22.7 |
| 1 all four flags | 500,000,000 | 167 | 32,211,364 | no / unavailable | 78.5 |
| 4 all four flags | 50,000,000 | 22 | 16,157,525 | yes / yes | 71.0 |
| 4 all four flags | 75,000,000 | 25 | 18,987,619 | yes / yes | 116.1 |

Each failed whole open raised `ArchiveReadLimitException` for the materialization budget. On the three-player billion and four-player 100-million runs, selecting one player opened and priced successfully; the one-player billion and 500-million all-flags runs still failed when selected. Pricing on the complete data was therefore unavailable in those failed cases. Exact archive sizes were measured for the last two midpoint runs only: 18,917,987 bytes for four players/75 million and 32,104,868 bytes for one player/500 million. Other exact archive sizes were not captured.

These are observed brackets, not general round limits: three-player Standard opened at 750 million and failed at one billion; one-player all-flags opened at 100 million and failed at 500 million; four-player all-flags opened at 75 million and failed at 100 million. Data density, flags and automatic group sizes affect the boundary. A pre-run warning could estimate the materialized bytes from a pilot batch's row and histogram counts, recorded-player flags and the expected group count, and compare a conservative estimate with the reader's actual materialization budget. The compressed archive size alone is not that budget. This estimate and its margin were not validated here; streaming groups or selecting a player is preferable where available.

Reproduce with `benchmarks/SetupLimits`, built using `-p:NativeDir=<native release directory>`; modes are `fixed [shoes]`, `cut [shoes]`, `custom [shoes]`, and `large <players> <true-for-all-flags> <rounds>`. The harness now reports both archive bytes and total repository bytes.


### Large selected-player Results loads (2026-12-24/25)

Repeated the two previously failing cases and a larger case sequentially on the same 20-logical-processor machine, with `GameSetup.Default`, automatic `BatchShoes`, seed 20261224, 18 workers, and a fresh repository under `build/large-open-validation` for each case. A temporary adaptation of `benchmarks/SetupLimits` retrieved player IDs from the saved catalog and called `Pricing.CompactSample.LoadAsync` for every player, the streaming path used by Results. Publish time includes simulation and archive publication; each open time covers the compact load, not UI rendering or pricing. Peak working sets are process working sets sampled every 100 ms; open peaks include the baseline process and may miss short spikes. Disk peaks include temporary repository files and may also miss brief spikes. The harness stopped at 40,000,000,000 repository bytes or 31,916,759,040 bytes of process working set (75% of 42,555,678,720 bytes installed); neither limit was reached. Archives and temporary repositories were deleted after measurement.

| Recorded players and flags | Target rounds | Publish seconds | Archive bytes | Publish peak working set bytes | Peak repository bytes | Player open seconds | Player open peak working set bytes |
|---|---:|---:|---:|---:|---:|---|---|
| 3 Standard | 1,000,000 | 4.48 | 10,031,446 | 242,311,168 | 180,563,722 | 0.46 / 0.44 / 0.34 | 92,106,752 / 97,259,520 / 99,749,888 |
| 1 all four flags | 1,000,000 | 6.17 | 12,913,426 | 240,676,864 | 169,032,846 | 0.91 | 105,336,832 |
| 3 Standard | 1,000,000,000 | 266.79 | 35,286,648 | 341,037,056 | 497,602,458 | 0.91 / 0.58 / 0.50 | 101,695,488 / 101,756,928 / 102,166,528 |
| 1 all four flags | 500,000,000 | 120.60 | 32,104,868 | 408,297,472 | 444,307,848 | 3.20 | 155,402,240 |
| 3 all four flags | 1,000,000,000 | 557.36 | 180,379,319 | 1,064,243,200 | 2,674,327,128 | 4.21 / 4.12 / 4.12 | 132,218,880 / 111,058,944 / 109,404,160 |

All selected players opened successfully through the current Results loader. The two million-round cases first verified the procedure. These results do not demonstrate that whole-run or selected-player `OpenAsync` materialization now fits its separate budget, nor do they guarantee other configurations will fit.
