# Playing strategy and rule compilation

Accepted design for [PLAY-01–15](Blackjack-Requirements.md#play). Related definitions live in [game rules](Game-Rules.md), [counting](Counting-System.md) and the [contract register](Data-Contracts.md#simulator-contract-register). Native layouts remain proposals pending interop tests.

## Implementation decisions

The [built-in strategy](src/Blackjack.Native/strategy.cpp) specializes the [four-to-eight-deck chart](https://wizardofodds.com/games/blackjack/strategy/4-decks/) to six decks with American peek. It includes H17/S17 and DAS variants and uses the legal mask for late surrender. Other deck counts, delayed second cards and early surrender require compatible strategy definitions. The preset starts in basic-only mode. Set `basic_only = false` when adding counted deviations. See the [native examples](tests/strategy_test.cpp).

Use direct 32-entry action rows initially. Benchmark shared rows again in the full engine. Optimize zero and one deviation per cell, with an ordered list for any larger number within validated input and memory bounds. Keep the precedence tiers below fixed and let users reorder entries within each tier.

An exact-card exception can include both a suit filter and a count predicate. Start with two or three cards. Longer compositions require a versioned extension. Counted tests can use RC, raw TC or rounded TC. Each rounded TC entry may override the system's final rounding mode without changing depth estimation, other entries or pre-bet bucket classification. Resolve the effective mode before deduplicating boundaries. Include it in the saved strategy and diagnostic trace.

## What a player edits

**Ownership changed.** In the [Game setup plan](completed/Game-Setup-Plan.md#saved-items), a basic strategy holds only count-independent squares. Deviations and insurance belong to the counting system. The resolver combines both into the strategy text sent to C++. Where the text below places index sets inside a strategy, read them as part of the counting system. The order of decisions is unchanged.

A versioned definition contains hard, soft and pair grids against dealer values A through 10, plus insurance and early surrender choices. Each cell has an ordered preference list, for example double then hit. A pair cell may delegate to the underlying hard or soft total when none of its choices is legal. Show that continuation explicitly in the editor. Never assume every failed split should hit.

Keep a common grid with named rule variants, deck groups and independently selectable index sets. Resolve a common cell first, then apply a matching rule variant for the chosen deck group and H17/S17. Reject conflicting variants of equal priority. Preserve source IDs for tracing. Select full or reduced index sets by version, including separate split and resplit tests. Preserve named insurance adjustments independently of bet ramps. Unsupported presets or adjustments must be reported before running.

C# manages copies, range deletion, restore and immutable saved versions. It freezes the effective definition, count convention, rule profile and selected sets for each player. Editing a definition never mutates an existing run. An effective play change needs compatible simulation data or a rerun. Basic-only mode removes all count-dependent decisions, including insurance indices, while keeping the chosen count-independent defaults. The count can still drive wagers and participation.

## One decision

1. The round engine handles forced and terminal outcomes, then supplies the phase, visible hand, upcard, origin, current observer snapshot and legal mask. Insurance and early surrender are separate offers. Late surrender belongs to ordinary play. No strategy can inspect the shoe, reveal a hole card or draw a card.
2. Check matching exact-card overrides first, in explicit order. Compare sorted multisets, preserving duplicate ranks. Suit-sensitive entries match exact faces. A failed predicate continues to the next candidate. Resolve ties by saved order within the same tier. The `Strategy` text reaches these entries with `cards=`, `faces=` and `hand=`, using the grammar in [blackjack.h](src/Blackjack.Native/include/blackjack.h). An exact-card line therefore beats an earlier ordinary line for the same cell.
3. For an applicable two-card pair, try its ordered deviations, then its base preferences. Identify the pair from the cards and pair rule even if the hand cap currently blocks splitting. For equal-value mixed tens use the ten row. Preserve exact ranks for exceptions. If the pair list yields no legal choice, continue to the total grid.
4. Try the hard or soft total's deviations, then its base preferences. Each matching entry tries its own ordered list first. An empty legal intersection continues to the next entry. Once a legal action wins, stop. Reject incomplete reachable decisions at compile time. An unexpected unresolved decision at runtime fails the batch.
5. For offers, use only the phase's exact-card, total and default rules in that order, with explicit accept or decline outcomes. The caller skips unavailable offers. Insurance uses its own snapshot and can compare an unrounded signal. Never change the recorded pre-bet count.
6. The round engine executes the result once. Trace mode records the path, including candidates rejected by legality. Preview in the editor should use the same native decision code.

### Worked conflict

Use a synthetic 8–8 versus 10 fixture, matching pair ranks and no surrender. The pair offers split only. The hard 16 cell says stand at floored TC ≥ 0, else hit. At the hand cap with running count −1 and two decks remaining, splitting is blocked and floor(−0.5) is −1. The total grid chooses hit. At RC 0 it chooses stand. With room to split, both cases split. A matching unconditional exact-card override to stand would win before all three outcomes. These are test choices, not a recommended index set.

## What C++ compiles

- Encode ordinary actions as hit 1, stand 2, double 4, split 8, surrender 16. For each preference list build a 32-byte row. Entry m is the first action whose bit is set in m, or zero to continue. For double then hit, mask 7 returns 4 and mask 3 returns 1. Mask zero never issues an action.
- Resolve grid offsets and origin filters once. Give common cells a direct row, with optional references to deviations and exceptions. Reuse identical rows where memory pressure matters. Keep source IDs and explanations outside the decision tables. Basic cells need no count read. Do not build a Cartesian product of every hand, count, depth and mask.
- Group exceptions by phase, upcard, hand length and total. Only build a composition key if that group exists. Index matching entries by sorted ranks or faces and merge matches in saved priority order. Keep rare exceptions separate from the dense grids.
- Deduplicate count boundaries by signal, comparison, threshold and conversion policy. A monotone signal permits a lower or upper integer boundary per depth. For example, floored TC ≥ 0 at positive depth is RC ≥ 0. Preserve signed scales and strict inequalities. Always-true and always-false boundaries need no RC read. Use the original exact comparison for nonmonotone tables or side adjustments that cannot reduce to one RC boundary.
- The native plan owns compiled data. Each batch owns mutable state. Per-decision callbacks to C# would defeat this arrangement.

## Application → simulator

A proposed strategy block in bj_config_v1 per resolved strategy and observer binding follows. All arrays are borrowed for bj_compile_v1 only. The indices refer to this block except observer_index, which references the resolved observer table. See the shared plan lifetime and errors in Data-Contracts.md.

~~~c
typedef struct {
    int64_t numerator;
    uint64_t denominator;
    uint32_t source_id, phase, grid, row, upcard, origin;
    uint32_t signal, comparison, adjustment_id, rounding_override;
    uint32_t composition_kind, card_count;
    uint32_t action_count;
    uint8_t cards[3], actions[5];
} bj_play_entry_v1;

typedef struct {
    uint32_t size_bytes, version, strategy_id, observer_index;
    const bj_play_entry_v1 *entries;
    uint32_t entry_count;
} bj_strategy_v1;
~~~

| Field | Proposed encoding |
|---|---|
| source_id, strategy_id | Stable nonzero IDs within the frozen spec. Source IDs identify ordered entries within one strategy. C# retains the mapping to editor cells and versions |
| phase | 0 ordinary, 1 insurance, 2 early surrender. Offers use 32 accept and 64 decline outside the ordinary legal mask |
| grid, row, upcard | 0 hard or 1 soft with total, 2 pair with low value 1–10, 3 offer default with row zero. Upcard 1–10, ace low. Expand wildcards in C# |
| origin | 0 any, 1 original, 2 split descendant. Thus a pair test can distinguish splits from resplits |
| signal, comparison | 0 unconditional, 1 RC, 2 raw TC, 3 rounded TC. Comparison 0 unconditional, 1 ≥, 2 >, 3 ≤, 4 <. Threshold is a reduced signed rational in **user count units**, denominator positive. Unconditional uses 0/1. Apply scaling once in compilation |
| rounding_override | 0 inherit, 1 floor, 2 truncate toward zero, 3 nearest with ties toward positive infinity, 4 nearest with ties to even. Require 0 unless signal is rounded TC. At TC −1.5 a test ≥ −1 fails with floor and passes with truncation |
| adjustment_id | 0 none, otherwise a resolved supported insurance adjustment. Keep independent from the wager policy |
| composition_kind, cards | 0 none, 1 ranks 1–13, 2 faces encoded as 4 × (rank − 1) + suit with clubs through spades numbered 0–3. Length zero for none or 2–3 for exact matches. Sorted, zero-pad unused slots. This encoding is independent of the packed shoe byte |
| actions | One to five distinct ordinary action codes in preference order, or one offer answer. Zero-pad unused slots. Empty intersection means continue |
| entries | Array order defines priority within a tier. Use a single unconditional base per resolved cell and origin, plus ordered conditional and composition entries. Expand overlapping origin defaults before lowering. Check lengths, IDs, reachability, masks and count compatibility before accepting |

## Simulator → application

Compilation returns the existing plan and version metadata or a bj_issue_v1. Reserve field IDs 200–205 for strategy binding, cell, predicate, composition, actions and coverage respectively. Use the zero-based entry index where present. Identify the affected strategy in a multi-strategy plan via an additional block index in bj_issue_v1. Save the play semantics version with the plan metadata. No production batch fields change.

A diagnostic decision contains strategy ID, phase, origin, legal mask, attempted source IDs in order, tested signal and threshold as exact rationals where applicable, predicate result, rejected action codes, winning source ID and chosen action. Include offer eligibility separately. An action rejected at the hand cap must be distinguishable from a failed index test. Use caller-owned trace buffers and retry on insufficient capacity. The complete event layout belongs with round execution.

## Evidence and next tests

[Kernel experiment](benchmarks/strategy.cpp), MSVC x64 /O2. Twelve rotating timings per variant, median milliseconds for two million synthetic decisions per run. Both workloads have 400 cell keys, a count test in 10% of cells, 21 half-step thresholds and eight distinct preference lists. The second workload makes most cells hit or stand. Legal masks are synthetic, with hit and stand always available. Ranges below show the two run medians.

| Resolver | Mixed | Mostly hit/stand |
|---|---:|---:|
| Exact floored conversion and scan | 11.78–12.35 | 6.38–8.03 |
| Compiled boundary and scan | 11.58–11.87 | 6.31–7.82 |
| Shared fallback rows | 4.37–4.45 | 4.48–5.21 |
| Direct rows per cell and outcome | 3.64–3.75 | 4.02–5.04 |

The test checked all 325 nonempty ordered lists against 32 masks, 7,190,976 raw and floored threshold cases and equality on every timed query. It omits actual blackjack frequencies, rule-mask construction, full exception matching, insurance, trace and interop. Direct rows occupy 25,600 bytes in this test versus 256 shared row bytes plus references. Retest in the full engine before committing to the layout.

Still required through both native and managed paths: the conflict fixture above, DAS on/off, initial versus resplit, H17/S17 and deck-group selection, opposite inequalities and all rounding modes, a raw +2.49 versus +2.50 insurance threshold, basic-only count invariance, malformed inputs, 500 saved exceptions across the five required categories, and replay after editing a strategy.
