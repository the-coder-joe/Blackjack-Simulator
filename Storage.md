# Simulation storage

## Current repository API

The [repository](src/Blackjack.Application/Storage/RunRepository.cs) stores one independent run per `.bjarchive` and maintains a local `catalog.sqlite3`. The [runner integration](src/Blackjack.Application/Storage/RunPublication.cs) freezes the scenario before dispatch. A discarded or empty run returns no summary. Successful publication returns the run ID and its replay metadata.

```csharp
var repository = new RunRepository(directory);
var saved = await repository.RunAndSaveAsync(scenario, new SimulationRunOptions(), Guid.NewGuid());
if (saved is not null)
{
    var player = saved.Run.Players[0].PlayerId;
    var group = saved.Replay[0].Identity.Group;
    var subset = await repository.OpenAsync(saved.Run.RunId, player, group);
}
```

`FindAsync(new RunQuery(Cut: 78))` searches the catalog. Copy the archive to move a run and call `ImportAsync(path)` in the destination repository. The first regular operation reconciles the catalog with finalized files. `RebuildAsync` indexes metadata and marks results pending payload verification. See the [offline acceptance test](Validation.md#storage-and-recovery).

For a large run, price a single player directly from the repository. This works offline with the original BJARCHV2 format. Existing archives need no conversion.

```csharp
var price = await Pricing.EvaluateAsync(repository, runId, playerId, ramp);
```

### Working memory and disk

The runner shares a 16 MiB estimate for retained results across scenarios. Each scenario that outgrows the available space writes subsequent contributions to its own temporary file beside the destination. Allow disk space for both the temporary data and the compressed archive until publication finishes. The runner rejects an individual batch estimated above 256 MiB and stops staging at 65,536 batches per scenario. The 64 MiB JSON manifest limit can bind earlier, especially with many players or optional families. Choose batch sizes before running. Changing them changes stream assignments and statistical groups.

The writer emits up to 4 MiB of decoded columns per frame. The reader advances the selected player's column families together and validates a batch before returning it. A single player batch must fit 256 MiB decoded. `OpenAsync` also applies that limit to the whole requested selection because it returns an array. A small player/group selection can still open from a much larger archive. Desktop views and pooled samples that request whole arrays retain this restriction.

Repository pricing makes one pass for totals and, when grouped errors are available, a second pass for leave-one-group-out statistics. It retains the current group's contributions as totals and preserves joint X/Y moments. The streamed result allows up to 262,144 distinct priced histogram returns. A larger result fails explicitly. V2 distinguishes exact ticks from normalized legacy binary64 columns.

These limits measure separate parts of the operation. The process also holds native worker leases, queued batches, managed row objects, sorting and codec buffers, replay headers, partition and frame indexes, and catalog metadata. Replay and directory memory grow with the number of batches and partitions within the manifest limit. A catalog search returning many summaries retains their replay arrays. See [measured process peaks](Validation.md#storage-and-recovery).

Save each completed collection as an immutable, portable archive. One archive may contain an individual run or related runs with different cuts or fixed-round stops. The archive contains the frozen simulation inputs, exact collection data, declared coverage, actual totals and replay lineage. Saving, importing, cataloging and opening a result require no wagers, analysis settings, analysis algorithms or native simulation calls. The save path accepts validated collection output from the runner.

SQLite is the local search catalog. Index run ID, effective specification identifiers, recorded players and coverage, actual sample sizes, group IDs, completion time and archive location. The archive is the authority for those fields. Rebuild the result index from finalized archives and reconstruct matches from their frozen specifications and coverage. User settings, pins and other application data have their own persistence and are outside archive reconstruction.

## Archive v2 envelope

All binary integers are little-endian. Read the following fields at their specified offsets. The 64-byte header is followed by contiguous compressed blocks in directory order, then by the manifest at the end of the file. The manifest includes the block directory. There is no native struct padding.

| Offset | Bytes | Field |
|---:|---:|---|
| 0 | 8 | ASCII `BJARCHV2` |
| 8 | 2 | Major version, unsigned, initially 2 |
| 10 | 2 | Minor version, unsigned, initially 0 |
| 12 | 4 | Reserved flags, unsigned, initially 0 |
| 16 | 8 | Manifest byte offset, unsigned |
| 24 | 8 | Manifest byte length, unsigned |
| 32 | 32 | SHA-256 digest of the exact manifest bytes |

The manifest is a UTF-8 JSON object without a byte order mark. Reject duplicate object names. Use canonical decimal strings for signed or unsigned 64-bit and wider integer fields, including offsets and byte lengths. Use JSON unsigned integers for bounded values through 32 bits. Encode GUIDs as lowercase hyphenated strings, SHA-256 digests as lowercase hexadecimal strings, and completion times as UTC ISO 8601 strings. Use named fields and explicit schema versions for persisted records. Encode finite decimal quantities as decimal strings and exact ratios as signed numerator and positive denominator strings. The frozen specification uses structural data with versioned enum codes and named fields, so no local preset, executable type metadata or platform-specific serializer is needed to open it.

| Manifest field | Contents |
|---|---|
| `archiveId`, `manifestVersion` | GUID assigned once to the emitted artifact and manifest schema version, initially 1 |
| `runs` | Run IDs, completion times, completion reason (TargetReached or SavedEarly), complete frozen effective specifications, original definition IDs and versions, each member's tagged stop, resolved run options including original target, engine and rule versions, per-player coverage, precision schema, positive settlement scale for exact data and actual totals |
| `replay` | Versioned generator and shuffle inputs, seeds, ordered dispatch batch identities, streams, actual batch sizes and totals, member inclusion ranges, stable statistical group IDs, shared sample IDs, and the executed horizon schedule needed for replay, including deeper members when replaying a shallow result |
| `schemas` | Schema ID, kind, schema version, ordered column descriptors, precision and moment semantics for each payload schema referenced by the directory |
| `partitions` | Typed address and schema ID for each declared run/player/group/kind, with total row count and block count, both zero for an empty partition |
| `blocks` | Directory entries giving the typed address, zero-based part number, schema ID, row count, file offset, compressed byte length, decoded byte length and SHA-256 digest of the exact stored frame bytes |

Use the persistent IDs and resolved data defined by [Data Contracts](Data-Contracts.md#what-survives-the-call), [Multi-Scenario](Multi-Scenario.md#schedule-targets-and-preserve-replay) and [Shuffle](Shuffle.md#replay-contract). Include enough group-plan inputs to replay the original execution horizon even if the archive contains results for only one member. Record batch-to-group membership and the member's actual shoe ranges without flattening related samples into independent ones.

## Payload and addressing

A partition address is `(runId, playerId, statisticalGroupId, kind)`. A block adds its `partIndex`. Resolve a cut or fixed-round query to a run ID using the member's tagged stop and effective specification. Preserve player IDs across copies and resolve all local native indices before writing. Multiple groups under the same run/player query can be loaded independently. Preserve dispatch batch IDs in the payload so opening a statistical group retains its batch contributions. A batch spanning multiple statistical groups requires separately collected contributions with explicit lineage. The application cannot split a saved aggregate by shoe range after collection.

Each nonempty block is exactly one ordinary Zstd frame with a known decompressed size. Use no external dictionary, concatenated frames or skippable frames. Emit the Zstd frame content size and independently verify the directory's stored byte length and decoded byte length. Within the decoded bytes, concatenate fixed-width columns in schema order. Each column has exactly the block's row count and no alignment gaps. The cell at position i in each column describes the same logical row. The manifest supplies the column descriptors, so each compressed block can be read using the manifest and that block alone. Compression level is a writer setting. Start measurements with level 1 and compare level 3 on collected data. [Storage benchmark](benchmarks/Storage-Results.md).

Schema version 1 uses the following block kinds and column order. A column descriptor supplies its field name, storage type and, for moments, both exponents. Exact widths are set per schema and can differ between moment columns.

| Kind | Columns in order | Row identity within its partition |
|---|---|---|
| `standard` | Base key, rounds `u64`, originalHands `u64`, splitHands `u64`, then moments x, y, x², y², xy | Base key |
| `higherMoments` | Base key, then x³, x²y, xy², y³, x⁴, x³y, x²y², xy³, y⁴ | Base key |
| `equalUnitSigns` | Base key, then negative, zero, positive, all `u64` | Base key |
| `actions` | Base key, then hit, stand, double, split, surrender, insurance, all executed-event `u64` counts | Base key |
| `jointHistogram` | batchId `u64`, hasCount `u8`, countBand `u32`, depthBand `u32`, activity `u8`, xTicks `i64`, yTicks `i64`, frequency `u64` | All fields except frequency |

The base key is batchId `u64`, hasCount `u8`, countKey `i64`, dealtBeforeRound `u32`, activity `u8`. Use the archived quantization and depth mappings to interpret keys. In a grouped depth resolution, `dealtBeforeRound` stores its band's lower bound in cards dealt. Histogram bands use zero-based indices in the archived ordered histogram coverage mappings. `hasCount` is 0 or 1. A missing count uses zero in its count column. Activities use the [collection values](Aggregation.md#what-is-one-observation), with depth zero for missed and residual search rows. Those rows have no observed count. Histogram rows have played activity and positive frequency. Every optional keyed row resolves to its declared base coverage and batch. Use the played subset of base rows for higher moments, signs and actions, and represent zero-valued enabled observations explicitly. Use required partitions with zero rows for declared empty coverage. Omit partitions for disabled families.

Sort rows by their typed key using numeric comparison in field order and split each partition into consecutive chunks with contiguous part numbers starting at zero. Reject duplicate logical keys, including across chunk boundaries. A zero-row partition has no frames. Require one partition declaration for every covered run/player/group/kind combination and directory entries consistent with that declaration. Record enough coverage and batch totals to check the row counts and opportunity totals expected for each batch. Loading a subset validates coverage and keys within that subset.

Write exact moment cells as signed `i64` or signed `i128`. The 16-byte `i128` encoding is the unsigned low 64-bit limb followed by the signed high 64-bit limb in two's complement. The logical cell is `Σ xTicks^a yTicks^b` with implied denominator `s^(a+b)` for positive settlement scale `s`. Keep it in that representation through archive reads and writes. Tags describing version and precision belong to the persisted schema, independent of buffer offsets or accumulator implementation in the [native v2 contract](Data-Contracts.md#proposed-v2-exact-output). The archive may widen a cell when preserving its exact value. Legacy import uses a distinct `normalizedBinary64` precision tag and preserves the original finite IEEE 754 binary64 bit patterns in an eight-byte little-endian column. Such data cannot satisfy exact coverage. Legacy formats need their own supported import readers.

## Read, validation and compatibility

1. Read the fixed header and compare the declared manifest range against the actual file length with checked arithmetic. The manifest ends at EOF. Verify its digest before parsing. Reject a manifest above 64 MiB, over the reader's memory budget or beyond the parser's supported structural limits. Validate IDs and references, schema definitions, supported required features and partition declarations before opening blocks.
2. Verify the directory describes contiguous, nonoverlapping payload ranges between header and manifest. Check counts, offsets and offset-plus-length before converting to allocation or file APIs. Require positive row counts for frames and use checked multiplication to verify `decodedBytes = rowCount × sum(column widths)`. A v2.0 frame may decode to at most 16 MiB, have a window of at most 16 MiB, and occupy at most 20 MiB stored. Enforce the limits before allocation, configure the decoder window bound, and require the frame content size to equal the directory's decoded length.
3. Verify each requested frame digest before decompressing. Read exactly its stored length and require exactly one frame and the declared amount of decoded output. Check base and optional keys, data widths, finite legacy values, activity/count semantics and coverage before making rows available. Full validation also checks per-player opportunities against member dealer totals, optional sign and histogram counts against their covered observations, and replay and group reference consistency. Digests detect corruption and do not establish who produced the file.
4. Keep envelope, manifest, row schema, effective specification, engine and generator versions distinct. Reject unrecognized major or minor versions, reserved flags or unsupported required structures for v2.0. Future readers can explicitly support prior versions. A structurally readable archive can be inspected with an unavailable simulation or analysis engine. Semantic compatibility for matching, combining, replaying or calculating a metric belongs to the corresponding operation. Unsupported data stays unavailable with its reason and archive identity.

The reader can validate only selected payloads for normal opens. A catalog rebuild reads metadata and the directory without decoding every payload. Mark entries pending payload verification until their rows validate. An invalid payload makes the affected result unavailable for uses that require that payload. Full validation is required for new publications, imports and recovery of an interrupted publication. All of these operations run off the UI thread.

## Collection, publication and recovery

Publish each scenario independently using its own immutable archive so it can open before siblings finish. Portable exports may still bundle related runs. For [Stop and save](Application-Plan.md#stop-options), validate the retained whole-shoe prefix as a complete result, preserving actual totals, the original target and shared replay lineage. Never register a discarded, failed or empty result. In Game setup, discard can cancel catalog preparation, the writer lock wait and archive staging. An explicit Stop and save keeps the accepted batch prefix. Once the validated archive enters publication, the UI shows Saving and lets the archive commit. The writer lock times out after five seconds. Retry once the other application releases the lock.

1. The C# runner owns a reusable unmanaged buffer lease for each synchronous native call. On a short buffer, validate all required counts and byte sizes, grow within the budget and retry the identical batch. Accept one validated successful result per batch identity. Convert on background workers into backend-owned typed columns and release the lease when no work reads from its native spans. Bound active leases, idle pool capacity, queued data, compression scratch space and archive assembly. If a single batch cannot fit, report the failure explicitly.
2. Stage beside the final destination on the same volume under a filename ignored by recovery scans. Assemble the manifest after blocks, write the header, validate the complete staged artifact, flush file data to durable storage and close it. Publish by same-volume atomic rename without replacement, using the platform's durable namespace operation where supported. Check cancellation before rename. After rename the immutable archive is a recovery candidate and the registration attempt runs to completion.
3. Register all members in one durable SQLite transaction. Expose completed jobs after both publication and registration succeed. Persist enough publication intent to relink a recovered archive to its job ID. If a crash leaves a complete finalized file without a committed catalog transaction, validate it in full and register it idempotently on startup. Ignore staging files and clean up abandoned ones after checking writer ownership. If a catalog path refers to a missing or invalid file, preserve run identity and mark the sample unavailable until the matching archive is found. Recovery checks the actual filesystem and catalog state even on platforms where directory durability is limited.
4. On import preserve run, player, group and sample IDs. Reimport of the same validated artifact is idempotent. Reuse of an archive ID with different bytes is an integrity error. If a different artifact contains an existing run ID, confirm equality of its frozen metadata, lineage and exact logical payload before deduplicating. Ignore physical block boundaries, archive IDs and compression settings in that run comparison. Reject conflicting data claiming the same run ID without altering the existing entry. Filename and modification time are never sample identity.

## Contract checks

- Round-trip both exact widths and every collection family, including negative mixed moments, counters above 2³², present and absent zero count keys, empty covered partitions and legacy binary64 precision. Verify a save with no analysis settings and a clean-catalog import and player/cut selection with zero native calls. Confirm related runs retain shared sample lineage.
- Force concurrent short-buffer retries and dispatch backpressure. Check overflow in size arithmetic, unmanaged lease exclusivity, retained buffer reuse and explicit failure when one batch exceeds the budget.
- Inject oversized lengths, a changed digest, invalid Zstd window, truncated or concatenated frames, duplicate keys, invalid schema, duplicate identity with conflicting data, cancellation before rename and failure after rename but before catalog commit. Verify bounded reads, consistent statuses and idempotent recovery.
- Measure real v2 payload sizes, durable publication time, selective cold reads and pipeline memory. The [synthetic benchmark](benchmarks/Storage-Results.md) compares layouts and codecs using proposed earlier row values and warmed, non-durable I/O.
