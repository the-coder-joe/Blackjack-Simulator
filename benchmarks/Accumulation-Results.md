# Standard bucket accumulation benchmark

A flat directory with compact rows tied the fastest implementations at 1–10% occupancy on this machine and used about 0.27–0.77 MiB of accumulator payload. At 50–100% occupancy, dense scan gave the fastest complete batches across the two runs. Most of the difference at high occupancy came from emitting sorted rows and clearing state. A real occupancy measurement is needed before choosing a fixed layout for bounded signals.

## Method

[The fixture](accumulation.cpp) uses the 234 depths × 81 count keys × 3 observed activities from [Aggregation.md](../Aggregation.md). Each batch has 240,000 observations. Synthetic inputs guarantee that every sampled bucket receives an update, then distribute the remaining updates uniformly among those buckets and shuffle the update order. The central-band case samples keys −9 through +9 on the signed half-step index, corresponding to displayed counts −4.5 through +4.5. The wide cases sample the full count range. There is one player, one batch in flight and one thread.

Each observation updates 64-bit counters for rounds, original hands and additional split hands, and five signed 64-bit moments in half-unit ticks. The drained rows contain a packed bucket key and those eight fields. A separate scalar dense reference computes every expected row. The fixture compares each sorted row and all eight fields after every warmup and timed trial. Across five workloads and five collectors, all 200 comparisons passed in each run. The same collector is reused for all eight batches of its workload, so subsequent comparisons also exercise state reset.

| Collector | Index and reset |
| --- | --- |
| Dense scan | Direct index into a flat array. Scan by key and clear the whole array. |
| Dense touched | Same flat array and an array of first-touch keys. Sort the keys, emit rows, and clear touched buckets. |
| Directory + rows | Direct 32-bit directory with zero for empty. A first touch appends a compact row. Copy rows, clear touched directory entries, and sort output by key. |
| Paged scan | 64 buckets per allocated page. Sort the active page numbers, scan and clear those pages, and recycle page storage. |
| unordered_map | Standard-library node-based hash map. Copy and sort occupied rows, then reclaim map nodes each batch. |

Windows x64, Intel Core i9-13900H, Visual Studio 2022 17.14.4, MSVC `/O2 /EHsc /std:c++20 /W4`. Seven measured trials per cell followed one unmeasured warmup. Call order rotates each trial. Input generation, the reference, output verification, and output buffer allocation are outside the timers. The update phase includes collector insertions and any allocation triggered by them. Drain includes row export, sorting and collector reset. Each time column is the median of its own seven observations, so update and drain medians can differ from the total median when added.

To reproduce in an x64 Visual Studio Developer Command Prompt from the repository root:

```bat
if not exist benchmarks\bin mkdir benchmarks\bin
cl /nologo /O2 /EHsc /std:c++20 /W4 /Fobenchmarks\bin\accumulation.obj /Febenchmarks\bin\accumulation.exe benchmarks\accumulation.cpp
benchmarks\bin\accumulation.exe
```

## Results

| Occupancy | Collector | Update ms | Drain ms | Total ms | Payload KiB |
| --- | --- | ---: | ---: | ---: | ---: |
| 1%, central | Dense scan | 0.530 | 0.279 | 0.797 | 3,553.9 |
| | Dense touched | 0.555 | 0.019 | 0.574 | 3,556.7 |
| | Directory + rows | 0.562 | 0.019 | 0.581 | 272.1 |
| | Paged scan | 0.675 | 0.079 | 0.750 | 1,268.7 |
| | unordered_map | 1.789 | 0.035 | 1.825 | ≥40.1 |
| 1%, wide | Dense scan | 0.570 | 0.317 | 0.871 | 3,553.9 |
| | Dense touched | 0.574 | 0.019 | 0.593 | 3,556.7 |
| | Directory + rows | 0.540 | 0.020 | 0.560 | 272.1 |
| | Paged scan | 0.718 | 0.134 | 0.851 | 1,901.3 |
| | unordered_map | 1.811 | 0.041 | 1.852 | ≥40.1 |
| 10%, wide | Dense scan | 0.853 | 0.231 | 1.084 | 3,553.9 |
| | Dense touched | 0.853 | 0.246 | 1.099 | 3,585.5 |
| | Directory + rows | 0.719 | 0.249 | 0.975 | 791.1 |
| | Paged scan | 1.039 | 0.239 | 1.284 | 4,271.6 |
| | unordered_map | 2.485 | 0.343 | 2.826 | ≥399.8 |
| 50%, wide | Dense scan | 1.410 | 0.319 | 1.731 | 3,553.9 |
| | Dense touched | 1.410 | 1.348 | 2.756 | 3,713.9 |
| | Directory + rows | 1.213 | 1.484 | 2.692 | 3,102.5 |
| | Paged scan | 1.532 | 0.319 | 1.829 | 4,271.6 |
| | unordered_map | 4.007 | 2.092 | 6.110 | ≥1,999.1 |
| 100%, wide | Dense scan | 1.430 | 0.373 | 1.808 | 3,553.9 |
| | Dense touched | 1.646 | 2.833 | 4.478 | 3,793.9 |
| | Directory + rows | 1.493 | 3.087 | 4.600 | 4,542.6 |
| | Paged scan | 1.518 | 0.366 | 1.882 | 4,271.6 |
| | unordered_map | 5.448 | 4.249 | 9.680 | ≥3,998.1 |

The table gives one complete run. The other run changed absolute times, with the 100% dense scan at 2.378 ms and directory at 5.271 ms. The 10% dense scan and directory differed by only 0.025 ms in that run. Treat small gaps as ties on this evidence.

Payload is vector capacity times element size plus the paged collector's embedded directory. The hash lower bound counts only key-value pairs at peak live size and excludes its bucket array, node links and allocator overhead. All collector figures exclude allocator overhead and transient reallocation peaks, so they are payload estimates. All methods share a 72-byte-per-row reserved export buffer, excluded from the table. The fixture uses a 64-byte private bucket and 72-byte synthetic exported row. The current 88-byte `bj_bucket_v1` has separate key fields and native moment conversions.

With identical occupied row counts at 1%, spreading keys across the full count range raised paged payload from 1.24 to 1.86 MiB because more separate pages were activated. Page size, key order and allocation policy affect that result. At full coverage the directory pays for its index, geometric row capacity growth and sorting 56,862 exported rows. A dense-scan export over the directory or a different sort is outside this comparison.

These inputs omit actual shoe trajectories, multiple workers, out-of-range count keys, idle categories, custom signals, extended moments, ABI conversion and archives. Hash results describe the tested MSVC `std::unordered_map` and its default allocation policy. The timings characterize collecting and draining generated updates, with simulator and managed interop costs outside the measurement.
