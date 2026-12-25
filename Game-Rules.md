# Game rules and compilation

Design proposal for [RULE-01–19](Blackjack-Requirements.md#rule). See the [simulator contract register](Data-Contracts.md#simulator-contract-register). No native API has shipped yet.

## Configuration and ownership

The editor lets users save named profiles, duplicate and edit them, apply deck-specific overrides, and select axes for a batch. The application expands combinations and overrides, normalizes ratios and resolves defaults before scheduling. S17/H17 × DAS × late surrender × RSA yields 16 profiles. A single-deck double restriction changes only the single-deck profiles. Freeze and compare the actual effective values, including payout rules. Never identify a game by preset name or pass a per-card callback to C++.

C++ validates one effective profile during plan compilation. The plan selects the round sequence, builds eligibility tables, binds strategy fallbacks and prepares settlement constants. Tables and dispatch choices stay private. Simulation batches share the immutable plan. No gameplay state is stored in it.

## Application → simulator

Proposed fixed-width rule block in bj_config_v1. C# and C++ must agree on field offsets, numeric codes and lengths before use. Each mask below is an unsigned bit set. Unused bits must be zero.

~~~c
typedef struct {
    uint32_t id, version;
    int32_t net_num;
    uint32_t net_den;
    uint32_t precedence, combine_mode;
} bj_bonus_v1;

typedef struct {
    uint32_t size_bytes, version;
    uint32_t soft17, dealer_sequence, liability, insurance;
    uint32_t double_hard, double_soft, double_after_split;
    uint32_t pair_mode, max_hands_per_spot, resplit_aces, hit_split_aces;
    uint32_t early_upcards, late_upcards, surrender_after_split, surrender_multi;
    uint32_t natural_num, natural_den;
    const bj_bonus_v1 *bonuses;
    uint32_t bonus_count;
} bj_rules_v1;
~~~

| Fields | Meaning and validation |
|---|---|
| size_bytes, version | Native struct size and schema version 1. Check before reading subsequent fields. Reject unknown versions and enum values |
| soft17, dealer_sequence | 0 stand or 1 hit. Sequence 0 American hole card with peek, 1 delayed second card |
| liability | 0 all bets, 1 original only, 2 original plus busted split bases with doubles returned, 3 busted plus one. Require 0 for peek. See [liability definitions and unresolved terminology](Round-Execution.md#delayed-dealer-natural) |
| insurance | 0 disabled, 1 eligible initial hands, 2 initial naturals only. Offer on dealer ace before checking. Strategy decides whether to buy |
| double_hard, double_soft | Bit t permits a two-card total t from 2 to 20. Use separate masks for hard and soft. Zero disables that category. Hard 10 or 11 only uses 0xC00 and zero |
| double_after_split, resplit_aces, hit_split_aces | Each 0 or 1. One-card-only split aces cannot double. An eligible second ace may still permit a resplit |
| pair_mode, max_hands_per_spot | 0 same rank, 1 equal blackjack value. Cap includes original hand. 1 disables splitting. Check configured capacity before allocating worker state |
| early_upcards, late_upcards | Bit v uses low blackjack value 1–10. Both masks zero disables surrender. Early offers precede the dealer check. Late surrender remains subject to dealer natural. Reject overlapping masks in v1 |
| surrender_after_split, surrender_multi | 0 or 1. Extend late eligibility to split and three-or-more-card hands independently. Early surrender is an initial decision. Reject unsupported timing combinations |
| natural_num, natural_den | Reduced positive net profit ratio for an eligible natural, e.g. 3/2 or 6/5. Ordinary wins pay 1. Check scale and ledger bounds |
| bonuses, bonus_count | Borrowed array during compile. Empty means off. Versioned IDs select known predicates. Reject unknown IDs and unresolved precedence. Keep disabled until the bonus inventory and combination semantics are verified (RULE-17–18) |

These are proposed v1 limits. Confirm surrender variants (RULE-10), bonus definitions and delayed-card edge cases with fixtures before enabling them. Unsupported settings must produce a visible error. New built-in rule types can extend the schema. No runtime user scripts are assumed.

## What runs when

| Rule | Compile once per profile | Evaluate during play |
|---|---|---|
| Dealer soft 17 | Fill draw table indexed by softness and total, including terminal states | Read entry after each dealer draw |
| Peek, insurance, surrender | Select phase order and supported upcards. Select a separate delayed-card path | Inspect actual upcard, natural and reveal state. Skip phases that cannot occur |
| Double and DAS | Build eligibility by total, softness and split origin | Confirm two cards and permitted draw status |
| Splits | Build 13 × 13 pair eligibility table for mixed tens and exact ranks | Check actual ranks, ace ancestry and remaining hands for the originating spot |
| Surrender | Build phase, upcard, split and card-count eligibility | Confirm phase and action state. Keep conditional late surrender pending if dealer natural is unknown |
| Settlement | Resolve liability handler, payout constants and enabled bonus predicates in precedence order | Apply to actual dealer outcome and itemized stakes. No bonus scan when off |

A legal-action bit mask describes what the game permits. The [strategy compiler](Playing-Strategy.md) maps each mask to the first permitted action or a continuation. Do not let a precomputed fallback discard an action that could still be legal at runtime. Treat insurance and early surrender as separate decisions. Resolve terminal states before consulting ordinary play tables.

For example, the same 8–8 hand may be allowed to split early in a round and forbidden after the last split slot is consumed. The pair table can answer whether the ranks match. Only the current spot knows whether capacity remains.

Start with ordinary C++ functions and small tables. Consider two templated round loops for peek and delayed dealing if profiling warrants it. Dispatch outside the round loop. Avoid generating a separate executable path for every combination of flags. Benchmark branch, table and specialized implementations on identical scripted deals, then compare rounds per second and code size on representative runs.

## Simulator → application

- Compile returns a shared plan and version metadata or a structured issue. Proposed rule field IDs are 100 plus the zero-based field ordinal in the v1 declaration, counting fields separately. Freeze IDs at publication. Reason codes 1–6 mean unknown value, invalid mask, inconsistent fields, unsupported feature, invalid ratio and overflow. Include a bonus index when relevant.
- Production batches return the existing totals and normalized spot moments. No per-action rule data crosses the boundary. Changing effective rules or payout requires matching data or a rerun.
- Diagnostic request uses the same plan, ordered scripted faces, and optional scripted actions for tests. Reply includes event sequence, phase, spot and hand IDs, dealer upcard, visible cards, legal action mask, selected action and reason, stake components, dealer outcome and net result per spot in original wager units. Keep hidden ranks out of the decision view. Exact trace buffer layout and action codes remain open.
- Keep original, split, doubled, busted, insurance, surrender and bonus components until settlement. Track split ancestry. Resolve each liability policy on the complete spot ledger. Use checked integer ticks for supported ratios, with scale including half bets, then convert at the aggregation boundary. Do not assume a fixed scale of ten for custom payouts.

## Acceptance before performance tuning

1. Expand the 16 combinations, verify unique effective profiles and change the single-deck override without changing six-deck eligibility.
2. Trace dealer A–6 and hard 17 under both rules. Trace a dealer natural after insurance with no subsequent split or double.
3. On split 8 + 3 versus 6, script a preference for double then hit. DAS enabled permits double, draws one and stops. Disabled selects hit with one unit at risk. Repeat a pair at the hand cap and test mixed ten ranks.
4. Compare original A–K with split A–K. Confirm a net +1.5 or +1.2 for an eligible winning natural and +1 for an ordinary winning 21. Test early versus late surrender against dealer blackjack.
5. Reconcile each delayed liability policy using a shared scripted deal with both busted and surviving doubled stakes. Compare native and C# traces with independently calculated ledgers. Reject unsupported bonus profiles.
6. Replay under different worker assignments, validate bad masks and zero denominators, and compare the compiled path against a simple independent rules evaluator over all reachable decision states.
