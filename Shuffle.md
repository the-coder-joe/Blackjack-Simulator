# Random numbers and shuffling

The [native implementation](src/Blackjack.Native/cards.cpp) uses one-byte cards, PCG32 XSH-RR and partial Fisher–Yates with three bounded draws per accepted 32-bit word. Version 1 starts each deck with faces 0–51 in rank-major order, clubs through spades. If preparation stops mid-triple, retain the unused indices for the next draw. Only a physical tail of fewer than three cards uses single draws.

## Deal order and the cut

Copy a canonical deck template into the active shoe. With n unprepared cards, select j uniformly in [0,n), swap slots j and n−1, then decrement n. Read prepared cards from high indices to low. Keep separate counters for cards prepared and cards actually dealt. Only dealt cards affect penetration and only exposed cards affect a player's running count.

For six decks with 78 cut off, prepare 234 cards before play. Never start a new round at 78 remaining. If a round crosses the cut, extend the prepared sequence from the untouched pool as needed. Never deal directly from the unprepared portion. Stop with an explicit error if the pool is exhausted. A fixed-round game or frequent early exits may favor lazy preparation in small blocks.

## Choosing unbiased indices

Let B = 2^32. For ranges n, n−1 and n−2, set P = n(n−1)(n−2). Multiply the random word by n, take the high 32 bits as the first index and feed the low 32 bits to the next multiplication. Repeat for both remaining ranges. Reject the whole triple when the last low word is below B mod P. Apply swaps in order only after acceptance. Precompute thresholds by pool size. This is the [batched range reduction method](https://doi.org/10.1002/spe.3369), extending [single-range multiply and reject](https://arxiv.org/abs/1805.10941).

The three indices encode floor(xP/B) in mixed radix. The last low word equals xP mod B. Rejection leaves exactly floor(B/P) inputs per tuple under uniform input. Even at eight decks P fits in 32 bits. Use single draws for a short tail. Do not discard the rejection test.

## Replay contract

- Use a run seed and a unique stable logical stream ID per batch in the [batch contract](Data-Contracts.md). For [PCG32](https://www.pcg-random.org/using-pcg-c-basic.html), require stream ID below 2^63 and initialize with the reference sequence procedure. Never derive stream IDs from worker numbers or clock time. Keep one generator alive throughout each batch.
- Record the seed, stream assignment, batch boundaries, engine version, generator variant, shuffle version and template order. Replay a batch from its start. Changing worker count preserves deals when batch boundaries stay fixed. Merge results in batch order for stable floating-point calculations.
- For paired comparisons across cuts, use identical canonical deals. For example, generate to the deepest cut once and reuse the ordered prefix for compatible policies. Separate runs with different random word consumption can drift after one shoe. Record shared sample IDs.
- If random access to an arbitrary shoe becomes essential, benchmark a counter-based generator such as [Philox](https://www.thesalmons.org/john/random123/) keyed by run with disjoint shoe and block counters.

## Local experiment

Run [shuffle.cpp](benchmarks/shuffle.cpp) with x64 MSVC using the command in its header. Add /DDECKS=8 to change deck count. MSVC 19.51, /O2, single worker, nine rotating trials, medians in milliseconds for 40,000 shoes. Includes template copy, 75% penetration, synthetic overrun of 0–6 cards and a positional checksum. No blackjack decisions or settlement. MT std uses the standard uniform distribution. The other columns use batched reduction.

| Decks | MT std full | PCG32 partial triples | xoshiro256++ partial triples |
|---:|---:|---:|---:|
| 1 | 6.86 | 1.73 | 1.82 |
| 2 | 12.75 | 2.97 | 2.89 |
| 4 | 25.12 | 5.71 | 5.56 |
| 6 | 35.84 | 7.94 | 8.27 |
| 8 | 48.21 | 10.54 | 11.03 |

The [xoshiro256++](https://prng.di.unimi.it/) candidate uses the high 32 bits only. Further candidates include using both halves, six choices per 64-bit word and interleaving independent shoes. Compare complete rounds per second before adding complexity.

The benchmark checks two PCG reference outputs, replay checksums, card frequencies and exhaustive 16-bit triple mapping for pool sizes 3–41. Before production, compare each accepted tuple with an independent wide-integer implementation, test actual cut crossings and check statistical distributions and replay across worker counts. Microbenchmarks cannot establish generator quality.

## Follow-up on lazy draws, wider words and interleaving

Run shuffle.exe for this test or shuffle.exe original for the original comparison. The extended benchmark uses MSVC x64 _umul128. Same six-deck setup, 40,000 shoes and nine trials per median. In the early case the player leaves after 78–84 cards and the shoe is abandoned. The eager methods still prepare 234 cards. In the normal case 234–240 cards are consumed. Results below are from the second run in milliseconds.

| Method | Normal | Early |
|---|---:|---:|
| PCG triples, flexible stop | 12.56 | 10.90 |
| PCG single removal | 12.02 | 4.20 |
| PCG direct triple consumption | 6.77 | 2.49 |
| PCG three-card buffer | 9.80 | 3.60 |
| PCG 12-card refill | 13.81 | 4.99 |
| xoshiro upper half | 13.98 | 12.07 |
| xoshiro both halves | 12.31 | 10.33 |
| xoshiro six indices per word | 13.76 | 12.40 |
| PCG two interleaved streams | 13.44 | 11.71 |
| PCG four interleaved streams | 12.73 | 11.47 |

Direct triples fuse removal and checksum for three cards with a known stopping point. Treat this as a throughput experiment. A one-card draw interface can refill a three-card buffer on demand. Keep buffered cards in the logical remaining count until dealt. Handle fewer than three available pool cards with scalar draws in production. These test depths never exhaust the pool.

The original fixed-cut PCG triples case ran in 7.97 ms in the same executable. The flexible loop and original loop return the same normal-play PCG checksum but have different generated-code performance. Keep fixed-cut preparation as a candidate for play-all and the three-card buffer for frequent early abandonment. Compare in the real round loop before choosing either. Interleaving here runs inside one worker. It does not measure scaling across CPU cores.
