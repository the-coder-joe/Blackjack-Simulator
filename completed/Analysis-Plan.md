# Analysis of saved blackjack samples

> **Archived plan.** The saved-run calculations are implemented. See [validation](../Validation.md) for evidence and limits. The original planning text follows.

## Start with the running backend

The production code is in [Blackjack.Application/Analysis](../src/Blackjack.Application/Analysis). The separate Blackjack.Prototype project still serves the synthetic prototype. Extend the existing saved-run path before moving assembly boundaries. No archive conversion or native simulation is needed for these changes.

| Backend input | Calculation | Output |
|---|---|---|
| SavedRun, player ID, BetRamp and original hands per hour | [Pricing](../src/Blackjack.Application/Analysis/Pricing.cs) validates player coverage and reprices each row with its pre-bet count and depth | Money, moments, hand and opportunity counts, count rows and grouped uncertainty |
| Priced opportunities, bankroll, time, profit goal and risk target | [Calculators](../src/Blackjack.Application/Analysis/Calculators.cs) applies the existing fixed-ramp model | Ruin, goal and terminal probabilities, inverse targets, DI, comparative score, N₀ and certainty equivalent |
| Saved moments and OptimizationSettings | [Optimization](../src/Blackjack.Application/Analysis/Optimization.cs) fits the reference ramp and searches constrained chip wagers | Reprice the chosen chips for actual modeled risk. Keep the standardized benchmark separate |
| Frozen workspace pin | [WorkspaceAnalysis](../src/Blackjack.Application/Workspace.cs) resolves the exact sample and player | Reconstruct the same metrics for comparison, CSV and HTML |

## Implementation sequence

1. Add a single saved-run evaluation operation for desktop pricing and calculators. Keep optimization explicit so typing a wager never refits the ramp. Keep existing pricing and pin versions for unchanged calculations. Return an unavailable price before attempting dependent calculations.
2. Extend the existing pass over rows. For wagers a and b accumulate P = Σ(ax + by) and Q = Σ(a²x² + 2abxy + b²y²). For dispersion per original hand also retain the sum of squares **without** the cross term. A split stays inside its original spot. Use exact scaled integers until division, including for legacy binary64 inputs. No new native fields.
3. Show frequency by original hands, edge and grouped edge SE for each count. Empty observed domains have zero frequency when there are eligible hands. Undefined edge, ambiguous buckets and unsupported statistics need an explicit unavailable display. Watched and idle opportunities remain in the overall round model. Report hourly profit both in dollars and in user-selected base units.
4. Calculate uncertainty from the saved statistical groups using [the aggregation design](../Aggregation.md). Omit one group at a time and recompute each ratio with its own remaining denominator. For B replicate values use sqrt((B−1)/B × sum of squared deviations from their average). Require valid lineage, at least two equal-shoe groups and a defined value in every omission. Keep supported point estimates when errors are unavailable.
5. Carry the new results through the desktop, HTML and CSV. Test against individually priced outcomes, the existing optimizer and archived runs. Run the Release build and analysis checks.

## Denominators and interpretation

| Quantity | Calculation for the pooled sample and each omission |
|---|---|
| Win rate in dollars per hour | Profit / original hands × requested original hands per hour |
| Initial wager advantage | Profit / initial stake. Use the same formula inside each count |
| Positive played rounds | Strictly positive net rounds / played rounds, including pushes in the denominator. Reprice joint histograms first. Equal-unit sign counters suffice only when the wager ratio preserves those signs |
| Comparative score | 1,000,000 × mean² / variance per opportunity. Undefined for zero variance |
| Standardized SCORE | Use the optimizer's benchmark and its existing 10,000 dollar, 100 opportunity, 13.5% reference convention. Estimate **conditional** uncertainty holding the fitted benchmark ramp fixed across omissions. Require positive mean and variance in each replicate. This excludes uncertainty from choosing the ramp |

Hourly outcome SD describes modeled variation in future results. Hourly SE describes sampling error in the estimated rate. Per-hand SD describes the marginal original spot, while hourly SD retains the covariance of simultaneous spots. Never scale per-hand SD as though two spots were independent.

## Evidence and limits

Use a three-group fixture with different hands, stakes and opportunities, a watched round, idle time, a split and two simultaneous spots. Independently recompute the omitted ratios. Check a zero-variance omission, insufficient groups, a coarse histogram, unavailable signs, mixed spot sizes, nonpositive SCORE and an invalid coverage request. Verify a pace change scales rate SE linearly and hourly SD by its square root.

Existing constraints still apply. Chip searches may be bounded. The risk model uses stationary independent opportunities and continuous diffusion. A histogram has no time order. Refitting on resampled training data, out-of-sample validation and external parity checks are separate work.
