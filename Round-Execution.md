# Round execution and settlement

Proposed design for RULE-07–19, GAME-11–13, COUNT-15, SIM-08–09 and QA-01. See [rule settings](Game-Rules.md), [table ownership](Table-Model.md), [participation](Participation.md) and the [contract register](Data-Contracts.md#simulator-contract-register).

## One round, one commit

The [native round controller](src/Blackjack.Native/round.cpp) uses the same phase functions with scripted and shuffled cards. Diagnostics record events at the same decision points. The compact [reference fixture](tests/round_fixture.cpp) remains independent of the [production tests](tests/round_test.cpp).

| Phase | Behavior |
|---|---|
| Open | Check cut, take observer snapshots, resolve seats simultaneously and lock X/Y. A shuffle or empty table returns before posting stakes. Freeze the pre-bet bucket |
| Deal | First pass, dealer upcard, second pass. American games consume a hidden card now. Delayed games leave it in the shoe. Only first exposure per observer changes RC |
| Offers | On an ace, evaluate insurance on eligible original hands before a peek. Then offer permitted early surrender on non-naturals. Each uses current information. Early surrender fixes the main loss at half a unit. Already accepted insurance settles separately |
| Peek | American dealer checks ace or ten privately. Reveal a natural and skip all player actions. A negative peek conveys no hidden rank. In delayed games keep insurance and late surrender provisional |
| Play | Visit active seats in order and finish split descendants before the next seat. Resolve forced stops, form the legal mask, ask strategy, check legality, then execute once. Double commits one extra unit and exactly one card. A split creates one new base stake. Do not count a moved card again |
| Dealer | Reconcile pending naturals first. For a live ordinary comparison expose the American hole card once or draw the delayed second card. Hit below 17 and on soft 17 only under H17. Re-evaluate softness after every draw |
| Settle | Compute net ledger entries per original spot, including non-recorded players whose outcomes affect future participation. Preserve sign per spot. Compute moments only for selected players |
| Commit | Update prior outcomes, observation and discard state and one dealer-round total. Emit one activity contribution per recorded player. Never let a failed or exhausted round publish a partial batch |

**No ordinary comparison left.** The initial profile leaves a negative American hole card unseen when everyone has busted, surrendered or holds a natural. A delayed dealer with an ace or ten still draws a second card if a natural could affect any pending stake or insurance. Skip additional dealer hits. Other reveal and burn policies must be frozen in the table spec. Reject unimplemented combinations. Published reveal behavior changes sample compatibility.

## Ledger and payout order

Use one original unit per initial spot. Label each base stake original or added by a split, plus a separate double component. When splitting, the continuing child inherits its base's origin. A newly created sibling owns a split stake. Both children lose natural eligibility. A bust is a status, not an additional debit. Keep insurance attached to the original spot. No bankroll or currency enters this calculation.

Compile a checked integer scale from the least common multiple of 2 and all reduced supported payout denominators. For example, 3:2 needs scale 2 and 6:5 needs 10. Check representability of worst-case stakes and intermediate products before execution. Use signed integer ticks for settlement. The fixture uses a fixed scale of 10 covering both examples.

1. Full insurance loses half a unit without a dealer natural or nets one unit with it. Keep this independent of the main result.
2. Accepted early surrender loses half. An eligible natural pushes a dealer natural and otherwise nets the configured ratio. Never pay that premium on split 21.
3. For a dealer natural apply the selected liability rule once per unresolved original spot, including provisional late surrender. Do not also charge prior busts.
4. Otherwise settle late surrender at minus half, busts at minus committed stake, wins at plus committed stake, ties at zero and other losses at minus committed stake. Bonuses remain disabled until independently specified.
5. Sum signed components to spot ticks and pass the exact tick totals to [aggregation](Aggregation.md#accumulate-and-reprice). Form products after combining split hands and insurance. For a +2 double with a −1 sibling, the spot contributes +1 and its square is 1. Preserve integer moment sums and scale in the v2 transfer and archive.

### Delayed dealer natural

Let T be all committed main stakes, B all busted main stakes including doubles, and S the number of busted added split bases. In original units, the main **loss magnitude** is:

| Code | Policy | Loss |
|---|---|---:|
| 0 | All bets | T |
| 1 | Original only | 1 |
| 2 | Original plus busted split bases, doubles returned | 1 + S |
| 3 | Busted plus one remaining base, capped by total exposure | min(T, B + 1) |

Code 2 is a proposed literal interpretation of [QFIT's no-hole-card descriptions](https://www.qfit.com/blackjack-rules-details.htm). [Wizard of Odds](https://wizardofodds.com/games/australian-blackjack/) describes OBBO using busted stakes and one base per surviving hand. These differ. Display explicit loss text and store a versioned policy code. Verify standalone behavior before claiming parity. A different interpretation needs its own code or incompatible rules version.

With two doubled hands and one single, one doubled hand busted, T = 5 and B = 2. Code 2 loses one unit if the original busted, two if an added split busted. Code 3 loses three in both cases. The fixture tests both sequences plus an all-busted cap.

## Application ↔ simulator

**Production.** Reuse the immutable plan and batch call. Record round semantics in rules_version. No new per-round production fields. Slot identities are per selected player. Decisions and settlement occur entirely in C++. Repricing remains valid only for linear returns under an unchanged policy.

**Scripted diagnostic proposal.** One round from a fresh shoe after configured burns. Provide a scripted prefix starting before burns. The ordinary plan supplies participation, strategies, rules and initial counts. The later replay adapter can supply prior shoe history and arbitrary event ranges. This small interface is for deterministic tests, not general replay.

~~~c
typedef struct {
    uint32_t player_index, player_slot, hand_slot, phase, action;
} bj_script_action_v1;

typedef struct {
    uint32_t size_bytes, version;
    const uint8_t *faces;
    uint64_t face_count;
    const bj_script_action_v1 *actions;
    uint64_t action_count;
} bj_round_script_v1;

typedef struct {
    uint64_t sequence;
    uint32_t kind, phase, player_index, player_slot, hand_slot, observer_index;
    uint32_t face, legal_mask, action, source_id, stake_origin, component;
    int64_t ticks;
    uint64_t scale;
} bj_round_event_v1;

int32_t bj_trace_round_v1(const bj_plan_v1 *plan, const bj_round_script_v1 *script,
                          bj_round_event_v1 *events, uint64_t capacity,
                          uint64_t *required, bj_issue_v1 *issue);
~~~

- C# owns buffers only through the call. No retained pointers. Validate face codes 0–51 (rank-major, clubs through spades), multiplicity against deck count, array lengths and indices. An empty action array runs the compiled strategy. Otherwise require the exact ordered offers and decisions. Reject an illegal command, mismatch, surplus or shortage. Raw scripts are test inputs and cannot masquerade as saved production results.
- Player/hand indices start at zero, player slots are 1 or 2. Use UINT32_MAX for absent IDs and hidden faces. Phase codes 0 play, 1 insurance and 2 early surrender use [strategy action codes](Playing-Strategy.md). Add 3 opening, 4 deal, 5 peek, 6 dealer, 7 settlement and 8 commit. Sequence starts at zero.
- Event kinds 0 draw, 1 reveal to observer, 2 decision, 3 stake committed, 4 net component, 5 spot total, 6 commit. Draws use a hidden face marker until exposure. Never use debug-only hole information in strategy. Stake origin 0 original, 1 split, 2 insurance. Component 0 base, 1 double, 2 surrender, 3 natural, 4 insurance, 5 liability. Commitments are positive exposure only. Sum only kind 4 signed ticks to reconcile kind 5. Scale is ticks per unit. More detailed strategy-attempt and participation diagnostics remain separate planned records.
- Common statuses apply. A short buffer returns status 1 and required event count for deterministic retry. Discard all partial events on other failures. Issue fields 500–503 identify script shape, card, command and settlement. Include failing zero-based item index when known. Test the same script via native C++ and the managed adapter, compare ordered events, then reconcile spot totals against production aggregation.

## Verification boundary

The [native checks](Validation.md#native-engine-checks) cover scripted and seeded rounds, legal action masks, independent observers, shared dealer outcomes, exact tick settlement and rejection of unsafe stake bounds. The initial profile deals public player cards and supports hidden or exposed burns. Additional reveal profiles, managed trace buffers, aggregation and whole-engine performance measurements remain separate.
