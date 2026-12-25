# Counting system design

Level 1 supports user-defined parameters. Scripts, history-dependent tags and arbitrary algorithms are deferred. See [COUNT-01 through COUNT-17](Blackjack-Requirements.md#count) and the [desktop plan](UI-Plan.md).

## Editor and saved definition

The first editor follows the [Game setup plan](completed/Game-Setup-Plan.md#counting-system-editor). A counting system also owns its deviations and insurance count. Sections below that it leaves out remain later work.

Open **Count & play → Counting system**. Start with a preset or a blank definition. Editing creates a draft. Saving creates a new version. Keep the prior selection active until validation succeeds.

| Editor section | Saved fields | Live feedback |
|---|---|---|
| Identity | ID, version, name, schema version | Show preset origin and changes |
| Card tags | 13 ranks × 4 suits, signed exact decimal values | Sum all 52 tags, show balanced status and expected final count if all cards are exposed |
| Start | Initial running count by supported deck count and coordinate offset | Show the effective initial count and shifted RC thresholds |
| Mode | Running count or true count, named conversion convention including unbalanced variants | Preview raw and rounded signals |
| Depth | Seen, dealt or discarded basis, estimation increment, estimation rounding, minimum positive divisor | Preview the estimated remaining decks |
| Conversion | Divisor unit, piecewise segment bounds and division, multiplication or explicit lookup rules, final count rounding | Show both sides of each boundary, including negative counts |
| Side counts | Optional named additive tag grids, including an ace tracker, and supported betting adjustments | Display side values separately from the primary RC |

Show a rank row by default. Allow filling all suits, overriding red and black, then editing individual suits. Mark mixed values explicitly. Store only the resolved 52 values per grid, ordered A through K and clubs, diamonds, hearts, spades. Preserve decimal inputs exactly in serialization. A system with sum S and D decks finishes at IRC + D × S if every card is exposed and IRC includes the offset.

Provide a preview with deck count, scripted cards, visibility and depth controls. For Hi-Lo starting at zero, exposing 2, 6, 7, K, A must show 1, 2, 2, 1, 0. Hiding K leaves the count at 2 until reveal. Use the native conversion path for the preview. Show which value the betting, insurance and play decisions use. Save strategy thresholds separately and validate their convention against the selected system.

The `CountTags` text accepts exact decimals or fractions in the ten base tags and in `start=`. Use `cards=` for face overrides. For example, `-1,1,1,1,1,1,0,0,0,-1;cards=7R:1` gives red sevens a tag of 1. Running and raw coverage can store half-count buckets with `Steps=2`.

## Compile once before starting workers

1. Freeze the definition, strategy and game configuration. Resolve offsets exactly once. Reject missing deck settings, invalid divisors, overlapping or missing segments and incomplete lookup coverage. Store the versioned inputs with the result.
2. Convert exact tags and effective IRC to integers using a common denominator reduced to the smallest exact scale. For example, +1.5 and −0.5 become +3 and −1 at scale 2. Scale each side count independently. Keep fractional decision thresholds exact even if the tags are integral.
3. Check accumulator bounds using IRC plus D times the sum of all negative or all positive tags respectively. Check intermediate products separately. Choose signed tag and accumulator widths once at setup. Widen when needed and reject unsupported precision explicitly. Never silently round or wrap.
4. Expand the 52 tags to a direct table indexed by the packed card byte. Use a separate no-side-count loop when side counts are disabled. Validate card codes when building shoes and loading fixtures.
5. For each possible depth (0 through 416 at most), precompute the estimated remaining decks, applicable segment and exact conversion coefficients or lookup row. Keep depth rounding separate from final count rounding. Use the configured minimum divisor at the end of the shoe.
6. For monotone conversions, optionally precompute the **integer RC boundary** for each used deviation at each depth. For example, floored TC ≥ 3 with exactly 2.5 decks left requires RC ≥ 8 for integer Hi-Lo. With scale 2 the stored threshold is 15. Include comparison direction, rounding and ties. Use direct conversion for unsupported cases, including nonmonotone tables. Benchmark table size against cache cost before expanding every combination.

For [strategy deviations](Playing-Strategy.md), compile a separate boundary for each distinct effective final rounding mode, including per-entry overrides. Keep the counting system's own mode for the pre-bet bucket.

## While dealing

Reset observer state at shuffle. On each first exposure to an observer, add the signed tag and update enabled side counts. Track seen, dealt and discarded quantities independently. Never add a tag solely because a card was drawn or moved. Only convert at a pre-bet, insurance or playing decision that needs it. Preserve the original pre-bet bucket. Never change the primary RC to apply a side adjustment.

Compare compiled behavior with an independent exact reference at every depth, around each threshold, at negative ties, with hidden cards and with extreme legal tags. Verify that editing a saved system leaves earlier runs unchanged.

## Conversion settings

The `CountTags` text also sets the depth basis, estimate rounding, minimum remaining cards, divisor unit and segments that divide or multiply the running count. Lookup tables remain available only inside the engine. The grammar is in [blackjack.h](src/Blackjack.Native/include/blackjack.h).

An unbalanced count gains S per deck, so its running count drifts upward as cards come out. With D decks there are two ways to true-count it. Both start the running count at −S × D and divide by decks remaining.

| Method | Setting | Meaning of zero |
|---|---|---|
| From the pivot | `start=-S*D` | The pivot, where the remaining cards are richer by S per deck |
| Drift removed | add `shift=S` | A neutral remaining shoe, as with a balanced count |

The second method equals starting at zero and subtracting S for each deck gone before dividing. The two always differ by S, so strategy thresholds must match the method. The saved specification keeps the start, shift and depth settings. TKO is the usual name for a true-counted Knock-Out system. No reliable source was found for its published start and thresholds, so no TKO preset is shipped.

## Side count adjustments

This covers COUNT-05 and PLAY-13. A player keeps up to three counts of the same exposed cards: the primary count for playing decisions, an optional **betting count** and an optional **insurance count**. An omitted count is the primary count. Set them with `bet=` and `insurance=` in the `CountTags` text, using the grammar in [blackjack.h](src/Blackjack.Native/include/blackjack.h).

An ace side count needs no separate adjustment step. With A aces among N seen cards, the surplus is A − N/13. That equals a count tagging aces +12/13 and every other card −1/13. Adding w times the surplus to the primary running count is therefore the same as a single count whose tags are the primary tags plus w times those side tags. Exact fractional tags hold this without rounding.

For example, Hi-Opt I ignores aces. With `bet=A:-1`, seeing one ace too many lowers the betting count by one, while playing decisions still use the unadjusted count.

- Entry, exit and second-spot tests, and saved pre-bet buckets, use the betting count. Repricing then maps wagers to the signal the player bet on. Changing `bet=` needs a new run.
- Insurance entries and the insurance threshold use the insurance count. Other strategy entries use the primary count.
- All three share the mode, depth basis, estimation, rounding and starting count.

CountTextChecks verifies a missing and a surplus ace by hand, that an insurance count changes only the insurance decision, and that weights match hand-expanded tags on seeded shoes. In five alternating pairs of the default benchmark, median throughput before and after was 2.20 and 2.21 million rounds per second with one worker, and 11.1 and 11.7 million with eight. Individual runs varied by more than 10%, so this shows no clear change. Results were identical.

## Card layout experiment

[count_tags.cpp](benchmarks/count_tags.cpp) compares one-byte cards and a 256-entry signed tag table with two-byte tagged cards and packed 16-bit words. Run the command in the file header in an x64 MSVC developer prompt. Each timed trial processes 50,000 six-deck shoes with 234 exposures per shoe, fixed six-card groups and a delayed reveal. Rotate test order and compare checksums. The exposure-only trial reuses a shuffled shoe. The shuffle trial reshuffles every shoe.

Use the one-byte lookup as the baseline. Repeat with actual rounds, multiple workers, wider tags and side counts before specializing the implementation. The microbenchmark excludes playing strategy, true-count conversion and settlement.
