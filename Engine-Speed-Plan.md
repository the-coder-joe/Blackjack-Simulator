# Engine speed plan

Status: stages 1–3 were built on 2026-12-25 and are in `master`. Stage 4 works on the `compiler-training` branch, but its gain on the default setup is below the 10% limit, so it is not merged.

**Goal.** Make large runs about 5–8× faster on the CPU with identical results, using code that a GPU version can later share. Every stage is useful on its own, so the work can stop after any of them.

## Starting point

Measured on an i9-13900H, default player (six decks, Hi-Lo, insurance by count).

| | Now | Throwaway test engine |
|---|---:|---:|
| 1 thread | 2.3M rounds/s | 18.3M rounds/s |
| 19 threads | about 18M rounds/s | about 160M rounds/s |
| Billion-round run in the app | 69 s | 8–10 s (estimate) |

The test engine's totals matched the current engine exactly. It covers only dealer-peek games with a cut card, players who never leave, and standard recording. Its source is in `build/fast-prototype`, which Git ignores.

## Results so far

Stages 1 and 2, same machine and default player. Rates vary by about 15% between runs.

| | Before | After |
|---|---:|---:|
| 1 thread | 2.4M rounds/s | 17.5M rounds/s |
| 19 threads | 19–23M rounds/s | 138–171M rounds/s |
| Three basic-strategy players, 1 thread | 1.2M rounds/s | 7.4M rounds/s |
| Million-round run, saved | 2.0 s | 2.0 s |
| 100-million-round run, saved | 7.8 s | 2.7 s |
| Billion-round run, saved | 65 s | 7.8 s |

The shared round is `fast_round.hpp`. `fast.cpp` builds its tables, and `Collector` picks the engine. `tests/fast_test.cpp` plays 120 random setups through both engines and compares card order, spot results, the random stream and all totals. Burned cards and separate betting and insurance counts were included because they needed little extra work.

Stage 3, one thread. "Before" is the general engine in the same build.

| Setup | Before | After |
|---|---:|---:|
| Second spot by count | 2.5M rounds/s | 13.2M rounds/s |
| Two players, one entering and leaving by count | 2.2M rounds/s | 11.4M rounds/s |
| Second spot, with all extra recording except histograms | 2.0M rounds/s | 10.4M rounds/s |
| 30 fixed rounds per shoe | 2.7M rounds/s | about 16M rounds/s |

A 300-million-round run with two players, a second spot, entry and exit by count, and that extra recording went from 39.9 s to 5.6 s, including saving. In the same session the default billion-round run went from 68.7 s to 9.0 s.

The loop is compiled twice, once for games where everyone always plays one spot and once for everything else, so the default setup stayed at its stage 2 speed. `tests/fast_test.cpp` now covers 200 random setups with these features. Eight bugs planted on purpose were all caught.

Stage 4, same machine. The engine alone gains more than a whole run, which also combines and saves results.

| | Plain build | Tuned build | Gain |
|---|---:|---:|---:|
| Default player, engine only, 19 threads | 182M rounds/s | 201M rounds/s | 10% |
| Default player, billion-round run, saved | 9.25 s | 9.08 s | 2% |
| Delayed dealing (general engine), 200-million-round run, saved | 12.7 s | 10.5 s | 21% |

Saved-run times are medians of seven alternating runs, which varied by about 10%. The tuned build repeats its recorded setups on the finished DLL and stops if any total differs.

## Rules for the fast engine

These keep the GPU option open. Rules 1–3 also make the CPU version fast.

1. **Plain data only.** The setup compiles into one flat block of numbers and tables with no pointers, so it can be copied to a GPU as is.
2. **No allocation, exceptions, callbacks or standard containers in the loop.** Problems such as an empty shoe come back as a status code.
3. **Fixed limits.** Hands, seats and cards have maximum counts. Setups beyond them use the current engine.
4. **Three separate parts:** where cards come from, how a round is played, and how results are added up. A GPU will replace the first and third and share the second.
5. **Whole numbers only,** so CPU and GPU results can match exactly.
6. **One definition of the game.** Tables are built from the existing rules, strategy and count code, never written by hand again.
7. **The current engine stays** as the fallback and the reference.

## Stages

| Stage | Result | Expected gain | My time |
|---|---|---|---|
| 1 · Stop repeating batches (done) | No batch is simulated twice | About 1.15× on large runs | 15 minutes |
| 2 · Fast engine, common setups (done) | Default setups use the fast loop | About 8× | 1–2 hours |
| 3 · Fast engine, more setups (done) | Most setups use the fast loop | About 5–7× for those setups | 1–2 hours |
| 4 · Compiler training (built, not merged) | Release builds are tuned from a recorded run | 2% on the default run, 21% on the general engine | 30 minutes |
| 5 · GPU trial | A measured answer on whether a GPU is worth it | Unknown | 1–2 hours |
| 6 · GPU in the app | GPU option with CPU fallback | Set by stage 5 | Several hours |

Times are estimates and include builds and checks.

### Stage 1 · Stop repeating batches

When results do not fit the buffer, `bj_run_batch_v2` discards the finished batch and `NativePlan.Execute` runs it again. This happened to 59 of 399 batches at the billion-round batch size.

- Keep the finished result and copy it out on the second call instead of simulating again.
- **Done when** a forced small buffer returns the same batch without simulating again.

### Stage 2 · Fast engine for common setups

- Add the flat setup block and the fast loop as new files in `src/Blackjack.Native`.
- Cover dealer peek, a cut card, one or more players on one spot each who always play, insurance by count, playing deviations by count, and standard recording.
- Choose the engine once when the setup is compiled. The app and saved results do not change.
- Add one check that runs the same seeds through both engines. It compares card order, each spot's result, where the random stream ends, and all totals, over varied rules, decks and strategies.
- **Done when** that check passes and the default setup is at least 5× faster on 19 threads.

### Stage 3 · Fast engine for more setups

Add these in order, extending the same check each time:

1. Two spots, and playing the second by count
2. Entering and leaving by count
3. Extra recording: higher moments, win/loss signs and action counts
4. Fixed rounds per shoe and early surrender

These stay on the current engine unless someone needs them faster: exact outcome histograms, European-style delayed dealing, side counts, and strategy by exact cards.

- **Done when** each added feature matches exactly without slowing the default setup by more than 5%.

### Stage 4 · Compiler training

- Record a short run covering several setups, then build the release from that recording.
- **Done when** the release workflow does this automatically and every check still passes. Skip it if the gain is under 10%.

### Stage 5 · GPU trial

Needs stage 2. Stage 3 is not required.

**Different cards for the same seed.** Shoes in a batch currently share one random stream, so each waits for the one before. A billion-round run has about 400 batches, while a GPU needs many thousands of shoes at once. Each shoe therefore needs its own random numbers, computed directly from the seed and shoe number.

- Add this as a second shuffle version, first on the CPU. A generator designed for direct access, such as Philox, is the likely choice.
- Saved runs already record generator and shuffle versions. Old runs keep repeating with version 1, and the two versions are never mixed in one result.
- Check the new version against published house edges and the current engine's averages.
- Build a separate CUDA test program that uses the shared round code, with one Hi-Lo player and standard recording. CUDA 12.3 is installed and probably needs updating for the current compiler.
- Give groups of shoes their own subtotals, so thousands of shoes do not all update the same few counts.
- Measure on the RTX 3050 laptop, then on a rented 4090.

**Continue to stage 6 only if** results match the CPU exactly and the speed is at least 3× the finished CPU engine on a card people will actually use. Matching 3× on the laptop would take roughly 500M rounds/s, which the RTX 3050 may not reach. A 4090 has a much better chance.

### Stage 6 · GPU in the app

- Ship the GPU code as an optional separate file. The app must still start on computers without an NVIDIA card.
- Send large blocks of work, keep stop and save responsive, and return to the CPU if the card fails or the setup is not supported.
- Use the second shuffle version on both CPU and GPU, so a saved run repeats on either.
- **Done when** the same seed gives the same saved result on both, and a machine without a supported card behaves as it does today.

## Decisions for later

- **Before stage 5:** whether new CPU runs should also switch to the second shuffle version. It would let any run repeat on either device, but existing seeds would deal different cards in new runs.
- **Before stage 6:** whether NVIDIA-only support is acceptable.

## Limits

- Small runs will not feel much faster. A million rounds takes about 2.0 s, and most of that is saving.
- Until the current engine is retired, a rule change must go into both loops or be sent to the current one.
- The GPU figures are estimates. Nothing has been measured on a GPU.
