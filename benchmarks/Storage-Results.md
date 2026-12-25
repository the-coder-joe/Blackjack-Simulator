# Aggregate archive storage benchmark

Partitioned binary columns with Zstd reduced the synthetic Standard aggregate payloads to roughly **7–11% of raw size** at levels 1 and 3. SQLite storing the same Zstd-3 column blocks added **22,282 bytes** on the coarse fixture and **28,309 bytes** on the fine fixture. It is a candidate for keeping searchable metadata and immutable aggregate blocks in one transactional repository.

## Workload and measurement

- Two six-deck cut settings, 52 and 78 cards remaining, crossed with four players and 12 synthetic batches per cut. The coarse fixture uses 13-card depth steps and narrower count support. The fine fixture uses two-card steps and wider count support. Candidate count ranges, omissions, observations and returns come from a fixed synthetic generator. The workload includes negative count keys, absent versus observed zero count, watched and idle buckets, one- and two-spot moments, and integer counters above 2³². Synthetic player and cut totals are generated independently and do not model shared shoes.
- The coarse fixture occupied **9,908 of 13,584** generator-defined candidate buckets (72.9%). The fine fixture occupied **132,461 of 207,360** (63.9%). Candidate totals reflect the activity assigned by the generator at each count and depth plus its idle buckets. These fractions describe this fixture's construction.
- Binary rows and columns use identical values and widths. Each logical 88-byte Standard ABI row gets a four-byte synthetic batch ID. Production batch IDs are 64-bit. Each cut/player pair has one independently encoded block, with a 24-byte directory entry containing its identity, offset and sizes. Both layouts read one block for the same selective query. The binary benchmark supplies layout and codec externally.
- SQLite rows use a `WITHOUT ROWID` table keyed by cut, player and row sequence, and write all rows in one transaction. The SQLite BLOB variant uses one columnar Zstd-3 block per cut/player, keyed by that pair. All write timings include creating, serializing, compressing where applicable, and closing the archive. Binary writes use ordinary close and SQLite uses journal and sync off. These are non-durable timings.
- Full read timings include open, read, decompress where applicable, and materialize the logical rows. Slice timings read all fields and batches for player index 1 at cut 78, covering 1,462 coarse rows or 19,878 fine rows. The cache has been warmed by preceding operations. Each timed result was checked against the generator outside the timer on every iteration, with exact stored values including double bit patterns. Every cut/player lookup was additionally verified.
- Measurements are medians of five trials after two warmups per case, from one Release run on Windows x64 with an Intel Core i9-13900H and .NET 10.0.15. Zstd used the native 1.5.5 library, LZ4 used K4os 1.2.12 in fast block mode, and Brotli used .NET at quality 4. Size results repeated exactly across three runs. Timings varied with the process and filesystem cache state.

## Coarse fixture

| Layout and codec | Bytes | Write ms | Full read ms | Slice ms |
|---|---:|---:|---:|---:|
| Rows, raw | 911,736 | 1.463 | 10.642 | 0.233 |
| Rows, Zstd-1 | 108,289 | 2.243 | 12.138 | 0.314 |
| Rows, Zstd-3 | 118,430 | 2.923 | 11.074 | 0.311 |
| Rows, Zstd-9 | 108,392 | 15.613 | 12.757 | 0.322 |
| Rows, LZ4-fast | 239,043 | 2.263 | 12.437 | 0.306 |
| Rows, Brotli-4 | 130,412 | 9.005 | 14.923 | 0.515 |
| Columns, raw | 911,736 | 1.649 | 7.973 | 0.308 |
| Columns, Zstd-1 | 95,432 | 2.642 | 15.382 | 0.361 |
| Columns, Zstd-3 | 88,310 | 2.653 | 13.480 | 0.283 |
| Columns, Zstd-9 | 80,871 | 12.408 | 12.881 | 0.266 |
| Columns, LZ4-fast | 164,861 | 2.708 | 14.074 | 0.413 |
| Columns, Brotli-4 | 90,095 | 6.638 | 12.678 | 0.394 |
| SQLite rows | 446,464 | 39.992 | 18.461 | 3.466 |
| SQLite column BLOBs, Zstd-3 | 110,592 | 2.567 | 1.616 | 0.595 |

## Fine fixture

| Layout and codec | Bytes | Write ms | Full read ms | Slice ms |
|---|---:|---:|---:|---:|
| Rows, raw | 12,186,612 | 11.402 | 20.998 | 1.900 |
| Rows, Zstd-1 | 1,105,030 | 20.993 | 23.129 | 2.034 |
| Rows, Zstd-3 | 1,216,807 | 24.900 | 25.045 | 2.338 |
| Rows, Zstd-9 | 1,023,935 | 104.160 | 27.292 | 2.228 |
| Rows, LZ4-fast | 2,814,499 | 18.804 | 25.352 | 2.115 |
| Rows, Brotli-4 | 1,296,643 | 64.708 | 34.206 | 3.062 |
| Columns, raw | 12,186,612 | 12.036 | 25.283 | 2.976 |
| Columns, Zstd-1 | 792,923 | 19.110 | 25.119 | 1.808 |
| Columns, Zstd-3 | 811,371 | 20.320 | 24.458 | 1.915 |
| Columns, Zstd-9 | 732,422 | 87.777 | 27.968 | 1.518 |
| Columns, LZ4-fast | 1,969,849 | 13.196 | 18.407 | 1.461 |
| Columns, Brotli-4 | 879,897 | 54.543 | 28.419 | 3.155 |
| SQLite rows | 5,238,784 | 347.949 | 189.978 | 29.772 |
| SQLite column BLOBs, Zstd-3 | 839,680 | 21.580 | 13.752 | 2.437 |

## Repository implications

- Start the archive prototype with independently compressed Standard column blocks keyed by run/cut and player. Retain statistical groups and their lineage within those blocks. Use Zstd level 1 as the first default and compare level 3 on real samples. Level 1 was 8.1% larger than level 3 on coarse, and 2.3% smaller on fine. Level 9 saved an additional 8–10% versus level 3 with approximately 4–5 times the write time.
- Keep SQLite column BLOBs as a candidate when application lookups fetch a whole player/cut slice. They preserved the grouping and were roughly **4–6 times smaller** than indexed SQLite rows. The SQLite row case provides SQL predicates within a partition, which were outside this access test. The full-read times also reflect different file I/O paths and should be rerun in the production repository.
- Use these numbers to choose which formats to prototype. Production archive sizing still needs simulator-generated occupancy and value distributions, replay metadata, atomic publication with durable settings, group-level and count/depth queries, and measurements for Extended and Distribution collection. The benchmark has no Parquet or HDF5 measurements.

## Reproduce

From the repository root with .NET 10. The DLL paths below were available on the benchmark machine. Point the environment variables to equivalent libraries on another machine. Omit either variable to skip that optional codec. SQLite dependencies restore with the project.

```powershell
$env:BLACKJACK_ZSTD_DLL = 'C:\Program Files\Git\mingw64\bin\libzstd.dll'
$env:BLACKJACK_LZ4_DLL = 'C:\Program Files\Altium\AD26\System\K4os.Compression.LZ4.dll'
dotnet run --project benchmarks/storage -c Release
```

The driver deletes its temporary archives after a run.
