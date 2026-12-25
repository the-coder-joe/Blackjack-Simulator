#pragma once

#include <stdint.h>

#if defined(_WIN32) && defined(BLACKJACK_BUILD_DLL)
#define BLACKJACK_API __declspec(dllexport)
#elif defined(_WIN32)
#define BLACKJACK_API __declspec(dllimport)
#else
#define BLACKJACK_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

BLACKJACK_API uint32_t blackjack_abi_version(void);

typedef struct bj_plan_v2 bj_plan_v2;
typedef struct {
    int32_t player, slot;
} bj_seat_v2;
typedef struct {
    int32_t counting, second_enabled, second_at; // INT32_MIN always plays two spots
    int32_t initial_play, enter_at, leave_at; // INT32_MAX enter never, INT32_MIN leave never
} bj_player_v2;
// Count thresholds here and in options are RC in running mode, otherwise the rounded TC.
//
// count_tags (up to 4096 bytes): ten comma-separated NUMBERs for A,2..9,all tens, then
// optional ";key=value" settings. NUMBER is a signed integer, decimal (up to six places)
// or fraction with an integer denominator from 1 to 1000000.
//   mode=true|running  round=floor|truncate|up|even  estimate=1..52 (cards per estimation step)
//   True-count systems only:
//   basis=seen|dealt|discarded  cards treated as gone when estimating what remains (default dealt)
//   depth=floor|truncate|up|even  rounding of that estimate   min=CARDS smallest remaining estimate
//   unit=1..52 cards in one divisor unit, e.g. 26 to divide by half decks
//   segments=FIRST-LAST[/NUMBER|*NUMBER],... divides or multiplies the RC while that many cards
//   remain. Without an operator it divides by units remaining. Segments must cover min to the shoe.
//   shift=NUMBER is added to the true count before final rounding. For a count that gains S per deck,
//   start=-S*decks makes TC 0 the pivot. Adding shift=S gives the drift-corrected true count instead.
//   start=NUMBER sets the initial RC and conflicts with nonzero initial_running_count.
//   cards=SPEC:NUMBER,... overrides individual face tags. SPEC is A,2..9,T,J,Q,K or X
//   (all ten-value ranks), optionally followed by c,d,h,s, R (red) or B (black).
//   A rank without a suffix covers all suits. No face can be overridden twice.
//   bet=TAGS and insurance=TAGS keep extra counts of the same cards. bet replaces the count used by
//   entry, exit and second-spot settings and by coverage buckets. insurance replaces the count used by
//   insurance limits. Playing decisions keep the primary count. TAGS is ten NUMBERs, or
//   SPEC:WEIGHT,... which adds WEIGHT times the surplus of those cards seen, i.e. the number seen
//   less their full-deck share of all cards seen. bet=A:-1 lowers the betting count by one for each
//   extra ace seen. All counts share the mode, rounding, estimation and starting count.
// strategy: one cell per line. GRID is H, S or P. ROW is the total, or the pair value with ace 1.
//   "= GRID ROW UP ACTIONS"      replaces the basic cell. ACTIONS is a preference list such as DH,
//                                or - on a pair to continue to the hard or soft total.
//   "+ GRID ROW UP ACTION TOKENS" adds a deviation. TOKENS are at least one of, in any order:
//       LIMIT                 [raw|rc]>=NUMBER or <=NUMBER, without spaces. raw is the true count
//                             before final rounding and needs a true-count system. rc is the running
//                             count. No prefix uses the thresholds above, so a rounded TC limit must
//                             be whole. A bare integer means >= when it is the only token.
//       cards=RRR|faces=RSRSRS two or three cards in any order: ranks, where X is any ten-value card
//                             and T only the ten, or rank and suit pairs such as faces=Tc6h.
//       hand=original|split   only hands that were not, or were, made by splitting.
//   "+ I ROW 1 Y|N [TOKENS]"   accepts or declines insurance. ROW is * for any hand, or a hard or soft
//                             total such as H16 or S21. hand= is not allowed, nor is combining these
//                             lines with insurance_enabled.
//   "GRID ROW UP ACTION [N]"   older single overlay, at most one per cell.
// Precedence: matching cards= and faces= entries, then the pair cell, then the total cell, then
// (insurance) the * row. Within each, deviations go in file order before the basic cell. An entry
// whose action is not legal is skipped.
typedef struct {
    const char* count_tags; uint64_t count_length;
    const char* strategy; uint64_t strategy_length;
} bj_profile_v2;
// Optional participation text, whitespace-separated key=value settings on any lines before, between
// or after bands. Null text keeps the bj_player_v2 fields. Otherwise those fields must be play-all.
//   start=play|watch    last=CARDS (latest depth, inclusive, at which to enter)
//   return=yes|no       wait=ROUNDS (watched rounds before coming back)
//   stay=push|push,loss|push,win   do not leave right after these results
//   shuffle=yes|no      leaving forces a shuffle
//   search=ROUNDS       time lost finding another table after going away
//   "band CARDS [enter=GATE] [leave=GATE] [away=GATE] [second=GATE]"
//       starts at that many cards dealt and lasts until the next band. The first starts at 0.
//       GATE is always, never, or a LIMIT as in strategy text with >= or <=. Defaults are enter=always
//       and never for the rest. away stops watching for the rest of the shoe.
typedef struct { const char* text; uint64_t length; } bj_policy_v2;
typedef struct { int32_t initial_running_count, insurance_enabled, insurance_threshold; } bj_player_options_v2;
typedef struct {
    uint32_t size_bytes, version, double_hard, double_soft, early_upcards;
    int32_t surrender_after_split, surrender_multi, dealer_sequence, liability, hit_split_aces;
    const bj_player_options_v2* players; uint64_t player_count;
} bj_options_v2;
typedef struct {
    int32_t player, flags, signal, steps, rounding; // signal 0 none, 1 RC, 2 raw, 3 rounded
    int32_t minimum, maximum, depth_width, histogram_count_width, histogram_depth_factor;
} bj_coverage_v2;
typedef struct {
    uint32_t size_bytes, version;
    int32_t decks, cut, fixed_rounds, burns; // fixed_rounds 0 selects cut
    int32_t h17, das, rsa, insurance, max_hands, pair_mode;
    uint32_t late_upcards, natural_num, natural_den, rng_version, shuffle_version, template_version;
    uint64_t max_shoes, budget_bytes;
    const bj_player_v2* players;
    uint64_t player_count;
    const bj_seat_v2* seats;
    uint64_t seat_count;
    const bj_coverage_v2* coverage;
    uint64_t coverage_count;
} bj_config_v2;
typedef struct {
    int32_t player, columns;
    uint32_t wide_mask, flags;
    uint64_t slots, dense_bytes;
} bj_info_v2;
typedef struct {
    uint32_t size_bytes, version;
    uint64_t seed, stream, batch_id, group_id, shoes;
    const uint8_t* faces; // diagnostic single-shoe prefix, null for seeded batches
    uint64_t face_count;
} bj_batch_v2;
typedef struct {
    int32_t player, activity, has_count, count_key, depth, reserved;
    uint64_t rounds, original_hands, split_hands;
} bj_row_v2;
typedef struct { uint64_t low; int64_t high; } bj_wide_v2;
typedef struct {
    uint64_t negative, zero, positive, hit, stand, doubled, split, surrender, insurance;
} bj_extra_v2;
typedef struct {
    int32_t player, activity, has_count, count_key, depth, reserved;
    int64_t x, y;
    uint64_t frequency;
} bj_joint_v2;
typedef struct {
    uint32_t size_bytes, version;
    bj_row_v2* rows;
    uint64_t row_capacity;
    int64_t* narrow;
    uint64_t narrow_capacity;
    bj_wide_v2* wide;
    uint64_t wide_capacity;
    bj_extra_v2* extras;
    uint64_t extra_capacity;
    bj_joint_v2* joint;
    uint64_t joint_capacity;
} bj_buffers_v2;
typedef struct {
    uint64_t rows, narrow, wide, extras, joint;
    uint64_t batch_id, shoes, dealer_rounds;
    int64_t scale;
} bj_totals_v2;
// Outputs in coverage order. Columns are contiguous in exponent order within each
// width. One extra record per row only for players requesting signs or actions.
// Status 1 writes only required sizes. Error text is UTF-8, nul terminated.
BLACKJACK_API int32_t bj_compile_v2(const bj_config_v2*, bj_plan_v2**, bj_info_v2* info,
    uint64_t info_capacity, char* error, uint64_t error_capacity);
BLACKJACK_API int32_t bj_compile_profiles_v2(const bj_config_v2*, const bj_profile_v2*, uint64_t,
    bj_plan_v2**, bj_info_v2*, uint64_t info_capacity, char* error, uint64_t error_capacity);
BLACKJACK_API int32_t bj_compile_options_v2(const bj_config_v2*, const bj_profile_v2*, uint64_t,
    const bj_options_v2*, bj_plan_v2**, bj_info_v2*, uint64_t, char*, uint64_t);
// As bj_compile_options_v2, with one policy per player, or none.
BLACKJACK_API int32_t bj_compile_policies_v2(const bj_config_v2*, const bj_profile_v2*, uint64_t,
    const bj_options_v2*, const bj_policy_v2*, uint64_t, bj_plan_v2**, bj_info_v2*, uint64_t, char*, uint64_t);
// Built-in basic strategy for a rule set. Writes 1800 bytes: 36 rows (hard 4-20, soft 12-20,
// pairs A-10) by dealer A-10 by up to five action codes in preference order, zero filled.
// Codes: 1 hit, 2 stand, 4 double, 8 split, 16 surrender. An all-zero pair follows its total.
BLACKJACK_API int32_t bj_builtin_chart_v2(int32_t decks, int32_t h17, int32_t das, uint8_t* actions,
    uint64_t capacity, char* error, uint64_t error_capacity);
BLACKJACK_API void bj_release_v2(bj_plan_v2*);
BLACKJACK_API int32_t bj_run_batch_v2(bj_plan_v2*, const bj_batch_v2*, const bj_buffers_v2*,
    bj_totals_v2*, char* error, uint64_t error_capacity);

#ifdef __cplusplus
}
#endif
