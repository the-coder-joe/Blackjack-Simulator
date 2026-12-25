# Multi-scenario simulation

A submission freezes each resolved scenario and its required coverage, then plans execution in C#. Save one immutable result per scenario with its own specification, actual sample sizes and target. The results can be opened together or selected by individual cut. See [GAME-04–07 and SIM-01–11](Blackjack-Requirements.md) and the [simulator contract register](Data-Contracts.md#simulator-contract-register).

## Decide when execution can be shared

Group scenarios only when the native compiler can establish that their resolved game inputs are structurally identical except for a stop of the same kind. Compare deck and shuffle inputs, rules, seats, strategies, observers, participation, burns and exposure behavior. Compare effective values and versions. A stop is eligible when it only decides whether to begin the next round and all other decisions are independent of the chosen stop value. If an input depends on the stop, equality of the shared prefix must also be established for that input. Record the union of requested coverage when supported and project each result to its requested coverage. Use separate plans for divergent rules, play, table or participation and for mixed stop kinds. Give independent plans disjoint streams and lineage IDs.

For a compatible group, run each shoe once through the deepest active stop. At each pre-round boundary, finalize every member whose stop has been reached. Fan out each completed round to the members still active, using their pre-bet count and depth keys. Preserve each member’s counts, joint spot moments and requested optional statistics. Use the ordinary stop order before any participation decision. A forced shuffle or another shared early shoe end closes every remaining member at the same boundary.

With six decks and cuts at 78 and 77 cards remaining, both members start a round at 79 and keep the entire settled round. If a pre-round check sees exactly 78 remaining, the 78-card member closes there and the 77-card member can proceed through the normal participation gate. If the previous round has already reached 77 or fewer, both close at that check. A fixed-round group uses its completed-round count at the same boundary. A member with four fixed rounds closes before round five.

At each member’s stop, settle residual search time from that member’s state at the boundary. Keep residual search in its separate idle activity row. Later dealer rounds in a deeper member may consume the same delay as missed rounds for that member. Accumulating those later rounds in the shallower result would change both its opportunities and its dealer totals. Finalizing a shallower member must leave the live table state available to continue the shoe for deeper members. See [participation time accounting](Participation.md#time-and-results).

## Schedule targets and preserve replay

C# owns targets, progress, worker scheduling and cancellation. Schedule batches in logical order with explicit member inclusion and shoe ranges. A shoe target can clamp a member’s contribution to a leading subset of a batch. A minimum-round target commits complete batches until reaching the target, reports any overage and uses a deterministic batch-order decision. Commit membership and the next execution horizon from logical batch results in order, independent of worker completion order. Any speculative batch that is discarded contributes no rows. Once a member reaches its target, future committed batches no longer collect for it. Keep counters and buffer capacities at 64 bits.

Preserve a shared sample ID for every physical shoe cohort and the covered shoe ordinals and batch IDs for each member. C# uses the overlap for paired uncertainty and rejects overlapping runs when pooling independent samples. Reopening a saved result or switching among stored cuts reads the archived rows directly.

With lazy preparation and one generator per batch, the deepest executed stop affects RNG consumption and can change the next shoe’s order. Save the batch seed and stream, size and order, versioned group inputs, member shoe ranges, and the actual execution horizon schedule that determined how far each shoe was simulated and prepared. Save it even for a result selected only at a shallower cut. Replay the same group from batch start with that schedule, then select the requested member. A new batch can use a shallower horizon once the deeper member has completed its target. Replay follows the original batch schedule. Merge rows in stable batch order. See [shuffle replay](Shuffle.md#replay-contract).

## Independent publication and stopping

Publish each scenario when its own target is committed, even if a sibling needs more shoes. Apply [Stop and save or Cancel and discard](Application-Plan.md#stop-options) per unfinished member. Freeze the last dispatched range for a stopping member and exclude it from future dispatches. Preserve the execution horizon of every already dispatched call, including when the deepest member is discarded. Keep the shared plan and buffers alive for all remaining users.

For Save, apply the normal target and batch-order limits to the retained prefix. For Discard, omit that member's output without removing shared replay metadata from surviving results. Verify that a shallow result can be reopened and replayed after the deepest member was discarded, and that stopping the shallow member leaves the deeper one running.

## Versioned C# and C++ contract

Add a versioned group compile and batch extension to the existing C ABI. C# sends the frozen resolved configuration, requested coverage and a length-delimited array of member IDs and tagged stops. Each batch passes the seed, stream ID, batch ID, whole shoe count and member inclusion ranges, with the execution horizon for replay. Stops use integer cards remaining or completed rounds, member IDs are stable indices within the plan, and shoe ranges are zero-based within the batch. C++ validates lengths, indices, coverage, stop compatibility and replay inputs, then copies compile inputs into an immutable plan. The C# runner keeps the plan alive for all calls and owns the exchange buffers for each synchronous call.

C++ returns status, group version information, batch identity, executed horizon metadata and member-indexed totals and rows in caller-owned buffers. Counts include physical shoes executed at group level and contributed shoes and dealer rounds at member level. Use the versioned coverage and activity schema, including residual search. C# attaches group and sample lineage when persisting confirmed batches. Reject invalid inputs and unsupported versions explicitly. A short buffer returns required capacities only and retries the same batch. Any other failed batch contributes no data.

## Validation through the C# adapter

- Script the 78/77 boundary, a round crossing both cuts, and a four/five fixed-round group. Compare each result to its independent execution against the same scripted shoe order, including round and spot moments.
- End a shoe partway through a search delay. Check the separate residual rows and verify missed rounds at the deeper cut reduce its residual exactly once. Check a shared forced shuffle and a round that never starts.
- Change an entry gate, a second-spot threshold, an action index or a payout. Check separate plan compilation and disjoint streams. Reject an incompatible native group and verify that extra recorded players leave deals and existing results identical.
- Run different shoe and round targets through delayed and out-of-order batch completions. Compare exact retained ranges, actual totals, deterministic overage and paired lineage across worker counts for a fixed dispatch cutoff. During a call, test discard with no saved result and save with a validated nonempty prefix.
- Replay a shallow member whose original group ran deeper with lazy shuffling. Verify activity and moments on later shoes, across a horizon change and after a short-buffer retry. Verify native version and layout checks, counters beyond 2³², and archive reopen without native calls.
