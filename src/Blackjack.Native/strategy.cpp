#include "strategy.hpp"

#include <algorithm>
#include <limits>
#include <numeric>
#include <stdexcept>
#include <unordered_map>
#include <unordered_set>
#include <utility>

namespace bj {
namespace {

using Integer = std::int64_t;
using Magnitude = std::uint64_t;
constexpr Integer min_integer = std::numeric_limits<Integer>::min();
constexpr Integer max_integer = std::numeric_limits<Integer>::max();
constexpr int cards_per_deck = Card::face_count;
constexpr int max_decks = Shoe::max_decks;

Magnitude magnitude(Integer value) {
    return value < 0 ? Magnitude(-(value + 1)) + 1 : Magnitude(value);
}

Integer sum(Integer left, Integer right) {
    if ((right > 0 && left > max_integer - right) || (right < 0 && left < min_integer - right)) {
        throw std::overflow_error("count sum exceeds signed 64-bit precision");
    }
    return left + right;
}

Integer product(Integer left, Integer right) {
    const bool negative = (left < 0) != (right < 0);
    const Magnitude a = magnitude(left), b = magnitude(right);
    const Magnitude limit = magnitude(negative ? min_integer : max_integer);
    if (a != 0 && b > limit / a) {
        throw std::overflow_error("count product exceeds signed 64-bit precision");
    }
    if (negative && a * b == magnitude(min_integer)) return min_integer;
    return negative ? -Integer(a * b) : Integer(a * b);
}

Rational reduce(Rational value) {
    if (value.denominator <= 0) throw std::invalid_argument("count denominator must be positive");
    // Integer running counts are already canonical. A balanced count also
    // needs no GCD, regardless of the remaining shoe depth.
    if (value.denominator == 1) return value;
    if (value.numerator == 0) return {0, 1};
    const auto divisor = Integer(std::gcd(magnitude(value.numerator), Magnitude(value.denominator)));
    if (divisor == 1) return value;
    return {value.numerator / divisor, value.denominator / divisor};
}

Integer common_denominator(Integer left, Integer right) {
    return product(left / std::gcd(left, right), right);
}

Rational add(Rational left, Rational right) {
    left = reduce(left);
    right = reduce(right);
    const Integer scale = common_denominator(left.denominator, right.denominator);
    return reduce({sum(product(left.numerator, scale / left.denominator),
                       product(right.numerator, scale / right.denominator)), scale});
}

Rational multiply(Rational left, Rational right) {
    const Rational a = reduce({left.numerator, right.denominator});
    const Rational b = reduce({right.numerator, left.denominator});
    return {product(a.numerator, b.numerator), product(a.denominator, b.denominator)};
}

// Compare successive quotients to avoid overflowing cross products near INT64_MAX.
int compare_positive(Magnitude a, Magnitude b, Magnitude c, Magnitude d) {
    int direction = 1;
    for (;;) {
        const Magnitude left = a / b, right = c / d;
        if (left != right) return left < right ? -direction : direction;
        const Magnitude ar = a % b, cr = c % d;
        if (ar == 0 || cr == 0) return ar == cr ? 0 : (ar == 0 ? -direction : direction);
        a = b;
        b = ar;
        c = d;
        d = cr;
        direction = -direction;
    }
}

int compare(Rational left, Rational right) {
    if (left.denominator <= 0 || right.denominator <= 0) {
        throw std::invalid_argument("count denominator must be positive");
    }
    if (left.numerator < 0 && right.numerator >= 0) return -1;
    if (right.numerator < 0 && left.numerator >= 0) return 1;
    if (left.denominator == right.denominator) {
        return (left.numerator > right.numerator) - (left.numerator < right.numerator);
    }
    const int result = compare_positive(magnitude(left.numerator), Magnitude(left.denominator),
                                        magnitude(right.numerator), Magnitude(right.denominator));
    return left.numerator < 0 ? -result : result;
}

bool rounding_mode(CountRounding mode) {
    return mode == CountRounding::floor || mode == CountRounding::truncate ||
           mode == CountRounding::nearest_up || mode == CountRounding::nearest_even;
}

Integer round_count(Rational value, CountRounding mode) {
    if (value.denominator <= 0 || !rounding_mode(mode)) throw std::invalid_argument("invalid count rounding");
    Integer quotient = value.numerator / value.denominator;
    Integer remainder = value.numerator % value.denominator;
    if (mode == CountRounding::truncate || remainder == 0) return quotient;
    if (remainder < 0) {
        --quotient;
        remainder += value.denominator;
    }
    if (mode == CountRounding::floor) return quotient;

    const Integer complement = value.denominator - remainder;
    const bool round_tie_up = mode == CountRounding::nearest_up || quotient % 2 != 0;
    return quotient + (remainder > complement || (remainder == complement && round_tie_up));
}

int depth_for(CountBasis basis, CountDepth depth) {
    switch (basis) {
    case CountBasis::seen: return depth.seen;
    case CountBasis::dealt: return depth.dealt;
    case CountBasis::discarded: return depth.discarded;
    }
    throw std::invalid_argument("invalid count depth basis");
}

constexpr int bits(Action action) { return static_cast<int>(action); }
constexpr Action no_action = static_cast<Action>(0);
constexpr int ordinary_mask = bits(Action::hit) | bits(Action::stand) | bits(Action::double_down) |
                              bits(Action::split) | bits(Action::surrender);
constexpr int offer_mask = bits(Action::accept) | bits(Action::decline);
constexpr int hit_stand = bits(Action::hit) | bits(Action::stand);

int phase_index(Phase phase) {
    switch (phase) {
    case Phase::play: return 0;
    case Phase::insurance: return 1;
    case Phase::early: return 2;
    }
    throw std::invalid_argument("invalid strategy phase");
}

bool in_range(int value, int first, int last) { return value >= first && value <= last; }

void validate_deck_range(int first, int last) {
    if (!in_range(first, 1, last) || last > max_decks) throw std::invalid_argument("invalid deck range");
}

} // namespace

std::int64_t quantize(Rational value, int steps, CountRounding rounding) {
    if (steps <= 0) throw std::invalid_argument("count steps must be positive");
    return round_count(multiply(reduce(value), {steps, 1}), rounding);
}

void validate_predicate(const CountPredicate& predicate) {
    if (predicate.signal == CountSignal::always) {
        if (predicate.comparison != CountComparison::always || predicate.threshold != Rational{} ||
            predicate.rounding_override != CountRounding::inherit) {
            throw std::invalid_argument("unconditional predicate has count parameters");
        }
        return;
    }
    if (predicate.signal != CountSignal::running && predicate.signal != CountSignal::raw &&
        predicate.signal != CountSignal::rounded) {
        throw std::invalid_argument("invalid predicate signal");
    }
    if (predicate.comparison != CountComparison::at_least && predicate.comparison != CountComparison::greater &&
        predicate.comparison != CountComparison::at_most && predicate.comparison != CountComparison::less) {
        throw std::invalid_argument("invalid count comparison");
    }
    if (predicate.threshold.denominator <= 0 ||
        (predicate.rounding_override != CountRounding::inherit &&
         (predicate.signal != CountSignal::rounded || !rounding_mode(predicate.rounding_override)))) {
        throw std::invalid_argument("invalid count threshold or rounding override");
    }
}

bool matches(const CountPredicate& predicate, const CountSnapshot& snapshot) {
    Rational signal;
    switch (predicate.signal) {
    case CountSignal::always: return true;
    case CountSignal::running: signal = snapshot.running; break;
    case CountSignal::raw: signal = snapshot.raw; break;
    case CountSignal::rounded:
        signal = {predicate.rounding_override == CountRounding::inherit ||
                  predicate.rounding_override == snapshot.rounding
                      ? snapshot.rounded : round_count(snapshot.raw, predicate.rounding_override)};
        break;
    default: throw std::invalid_argument("invalid count signal");
    }
    const int relation = compare(signal, predicate.threshold);
    switch (predicate.comparison) {
    case CountComparison::at_least: return relation >= 0;
    case CountComparison::greater: return relation > 0;
    case CountComparison::at_most: return relation <= 0;
    case CountComparison::less: return relation < 0;
    default: throw std::invalid_argument("invalid count comparison");
    }
}

CountTags with_surplus(CountTags tags, const std::bitset<Card::face_count>& faces, Rational weight) {
    const auto marked = static_cast<std::int64_t>(faces.count());
    weight = reduce(weight);
    for (int face = 0; face < cards_per_deck; ++face) {
        const Rational share = reduce({(faces.test(face) ? cards_per_deck : 0) - marked, cards_per_deck});
        tags[face] = add(tags[face], multiply(weight, share));
    }
    return tags;
}

CountDefinition CountDefinition::hi_lo() {
    CountDefinition definition;
    definition.name = "Hi-Lo";
    definition.initial.fill(Rational{});
    for (int face = 0; face < cards_per_deck; ++face) {
        const int rank = face / 4 + 1;
        if (rank == 1 || rank >= 10) definition.tags[face] = {-1};
        else if (rank <= 6) definition.tags[face] = {1};
    }
    return definition;
}

CompiledCount::Grid CompiledCount::compile_grid(const CountTags& tags, Rational initial, int decks) {
    Grid grid;
    initial = reduce(initial);
    CountTags normalized = tags;
    grid.scale = initial.denominator;
    for (Rational& tag : normalized) {
        tag = reduce(tag);
        grid.scale = common_denominator(grid.scale, tag.denominator);
    }
    grid.initial = product(initial.numerator, grid.scale / initial.denominator);
    Integer negative_tags = 0, positive_tags = 0;
    for (int face = 0; face < cards_per_deck; ++face) {
        const auto& tag = normalized[face];
        const Integer ticks = product(tag.numerator, grid.scale / tag.denominator);
        grid.tags[Card::from_face(face).bits()] = ticks;
        negative_tags = sum(negative_tags, std::min<Integer>(ticks, 0));
        positive_tags = sum(positive_tags, std::max<Integer>(ticks, 0));
    }
    grid.minimum = sum(grid.initial, product(decks, negative_tags));
    grid.maximum = sum(grid.initial, product(decks, positive_tags));
    return grid;
}

CompiledCount CompiledCount::compile(const CountDefinition& definition, int decks) {
    validate_deck_range(decks, decks);
    if (definition.schema_version != 1 || definition.id == 0 || definition.version == 0 ||
        !definition.initial[decks - 1]) {
        throw std::invalid_argument("invalid count identity or missing initial count for deck count");
    }
    if (definition.mode != CountMode::running && definition.mode != CountMode::true_count) {
        throw std::invalid_argument("invalid count conversion mode");
    }
    depth_for(definition.basis, {});
    const int capacity = cards_per_deck * decks;
    const int minimum = definition.minimum_remaining_cards;
    if (!in_range(minimum, 1, capacity) || !in_range(definition.estimation_cards, 1, capacity) ||
        !in_range(definition.divisor_unit_cards, 1, capacity) ||
        !rounding_mode(definition.estimation_rounding) || !rounding_mode(definition.final_rounding)) {
        throw std::invalid_argument("invalid count depth, divisor, or rounding settings");
    }

    CompiledCount result;
    result.id_ = definition.id;
    result.version_ = definition.version;
    result.decks_ = decks;
    result.true_count_ = definition.mode == CountMode::true_count;
    result.basis_ = definition.basis;
    result.rounding_ = definition.final_rounding;
    result.shift_ = reduce(definition.shift);
    if (!result.true_count_ && result.shift_.numerator != 0) throw std::invalid_argument("running-only count has a TC shift");
    result.primary_ = compile_grid(definition.tags, add(*definition.initial[decks - 1], definition.offset), decks);
    std::unordered_set<std::string> side_names;
    for (const auto& side : definition.side_counts) {
        if (side.name.empty() || !side_names.insert(side.name).second) {
            throw std::invalid_argument("empty or duplicate side count name");
        }
        result.sides_.push_back(compile_grid(side.tags, {}, decks));
    }

    std::vector<DepthConversion> remaining_conversions(static_cast<std::size_t>(capacity) + 1);
    std::vector<CountSegment> segments = definition.segments;
    if (!result.true_count_ && !segments.empty()) throw std::invalid_argument("running-only count has TC segments");
    if (result.true_count_ && segments.empty()) {
        CountSegment ordinary;
        ordinary.first_remaining_card = minimum;
        ordinary.last_remaining_card = capacity;
        segments.push_back(std::move(ordinary));
    }
    std::sort(segments.begin(), segments.end(), [](const CountSegment& a, const CountSegment& b) {
        return a.first_remaining_card < b.first_remaining_card;
    });

    int next = minimum;
    for (const auto& segment : segments) {
        if (segment.first_remaining_card != next || !in_range(segment.last_remaining_card, next, capacity)) {
            throw std::invalid_argument("overlapping, missing or invalid count segments");
        }
        const Rational coefficient = reduce(segment.coefficient);
        DepthConversion conversion;
        switch (segment.conversion) {
        case CountConversion::remaining_decks:
            if (coefficient != Rational{1}) throw std::invalid_argument("unexpected remaining-decks coefficient");
            break;
        case CountConversion::multiply: conversion.factor = coefficient; break;
        case CountConversion::divide:
            if (coefficient.numerator <= 0) throw std::invalid_argument("count divisor must be positive");
            conversion.factor = {coefficient.denominator, coefficient.numerator};
            break;
        case CountConversion::lookup: {
            if (coefficient != Rational{1}) throw std::invalid_argument("unexpected lookup coefficient");
            const auto range = Magnitude(result.primary_.maximum) - Magnitude(result.primary_.minimum);
            if (range == UINT64_MAX || segment.lookup.size() != range + 1) {
                throw std::invalid_argument("count lookup does not cover running count range");
            }
            conversion.lookup_index = static_cast<int>(result.lookup_.size());
            auto& lookup = result.lookup_.emplace_back();
            lookup.reserve(segment.lookup.size());
            for (Rational value : segment.lookup) lookup.push_back(reduce(value));
            break;
        }
        default: throw std::invalid_argument("invalid count conversion method");
        }
        if (segment.conversion != CountConversion::lookup && !segment.lookup.empty()) {
            throw std::invalid_argument("unused count lookup data");
        }
        for (int remaining = next; remaining <= segment.last_remaining_card; ++remaining) {
            if (segment.conversion == CountConversion::remaining_decks) {
                conversion.factor = reduce({definition.divisor_unit_cards, remaining});
            }
            remaining_conversions[remaining] = conversion;
        }
        next = segment.last_remaining_card + 1;
    }
    if (result.true_count_ && next <= capacity) throw std::invalid_argument("incomplete count segments");

    result.conversions_.reserve(static_cast<std::size_t>(capacity) + 1);
    for (int depth = 0; depth <= capacity; ++depth) {
        const int estimated = static_cast<int>(round_count({capacity - depth, definition.estimation_cards},
                                                           definition.estimation_rounding));
        const int remaining = std::clamp(estimated * definition.estimation_cards, minimum, capacity);
        auto conversion = remaining_conversions[remaining];
        if (conversion.lookup_index < 0) {
            conversion.factor = multiply(conversion.factor, {1, result.primary_.scale});
            // Match the unreduced numerator product used when taking a snapshot.
            product(result.primary_.minimum, conversion.factor.numerator);
            product(result.primary_.maximum, conversion.factor.numerator);
        }
        result.conversions_.push_back(conversion);
    }
    return result;
}

void CompiledCount::validate_predicate(const CountPredicate& predicate) const {
    bj::validate_predicate(predicate);
    if (!true_count_ && (predicate.signal == CountSignal::raw || predicate.signal == CountSignal::rounded)) {
        throw std::invalid_argument("true-count predicate requires a true-count system");
    }
}

CountObserver::CountObserver(const CompiledCount& count) : count_(&count), sides_(count.sides_.size()) { reset(); }

void CountObserver::reset() {
    running_ = count_->primary_.initial;
    std::fill(sides_.begin(), sides_.end(), 0);
}

void CountObserver::observe(Card card) {
    const auto index = card.bits();
    running_ = sum(running_, count_->primary_.tags[index]);
    for (std::size_t side = 0; side < sides_.size(); ++side) {
        sides_[side] = sum(sides_[side], count_->sides_[side].tags[index]);
    }
}

CountSnapshot CountObserver::snapshot(CountDepth depth) const {
    if (!in_range(depth.dealt, 0, count_->decks_ * cards_per_deck) ||
        !in_range(depth.seen, 0, depth.dealt) || !in_range(depth.discarded, 0, depth.dealt)) {
        throw std::invalid_argument("invalid count depth");
    }
    return count_->snapshot(running_, depth_for(count_->basis_, depth));
}

CountSnapshot CompiledCount::snapshot(Integer ticks, int depth) const {
    const auto& conversion = conversions_[depth];
    const Rational running = reduce({ticks, primary_.scale});
    Rational raw;
    if (conversion.lookup_index < 0) {
        raw = reduce({product(ticks, conversion.factor.numerator), conversion.factor.denominator});
    } else {
        const auto index = Magnitude(ticks) - Magnitude(primary_.minimum);
        raw = lookup_[conversion.lookup_index].at(index);
    }
    if (shift_.numerator != 0) raw = add(raw, shift_);
    return {running, raw, round_count(raw, rounding_), rounding_};
}

Rational CountObserver::side_count(std::size_t index) const {
    return reduce({sides_.at(index), count_->sides_[index].scale});
}

StrategyDefinition StrategyDefinition::six_deck_basic() {
    // Four-to-eight-deck chart, specialized to the six-deck American preset.
    // https://wizardofodds.com/games/blackjack/strategy/4-decks/
    StrategyDefinition definition;
    definition.name = "Six-deck basic strategy";
    definition.first_deck = definition.last_deck = 6;
    definition.american_peek_only = definition.basic_only = true;

    const auto h = Action::hit, s = Action::stand, d = Action::double_down;
    const auto p = Action::split, r = Action::surrender;
    unsigned source_id = 0;
    const auto entry = [&](StrategyGrid grid, int row, int upcard, std::vector<Action> actions) {
        StrategyEntry result;
        result.source_id = ++source_id;
        result.grid = grid;
        result.row = row;
        result.upcard = upcard;
        result.actions = std::move(actions);
        return result;
    };

    for (int upcard = 1; upcard <= 10; ++upcard) {
        for (int total = 4; total <= 20; ++total) {
            const bool stand = total >= 17 || (total == 12 && in_range(upcard, 4, 6)) ||
                               (in_range(total, 13, 16) && in_range(upcard, 2, 6));
            const bool double_down = (total == 9 && in_range(upcard, 3, 6)) ||
                                     (total == 10 && in_range(upcard, 2, 9)) ||
                                     (total == 11 && upcard != 1);
            const bool surrender = (total == 15 && upcard == 10) ||
                                   (total == 16 && (upcard == 1 || upcard >= 9));
            std::vector<Action> actions{stand ? s : h};
            if (double_down) actions.insert(actions.begin(), d);
            if (surrender) actions.insert(actions.begin(), r);
            definition.entries.push_back(entry(StrategyGrid::hard, total, upcard, std::move(actions)));
        }
        for (int total = 12; total <= 20; ++total) {
            const bool stand = total >= 19 || (total == 18 && in_range(upcard, 2, 8));
            const bool double_down = (in_range(total, 13, 14) && in_range(upcard, 5, 6)) ||
                                     (in_range(total, 15, 16) && in_range(upcard, 4, 6)) ||
                                     (in_range(total, 17, 18) && in_range(upcard, 3, 6));
            std::vector<Action> actions{stand ? s : h};
            if (double_down) actions.insert(actions.begin(), d);
            definition.entries.push_back(entry(StrategyGrid::soft, total, upcard, std::move(actions)));
        }
        for (int pair = 1; pair <= 10; ++pair) {
            const bool split = pair == 1 || pair == 8 ||
                               (in_range(pair, 2, 3) && in_range(upcard, 2, 7)) ||
                               (pair == 4 && in_range(upcard, 5, 6)) ||
                               (pair == 6 && in_range(upcard, 2, 6)) ||
                               (pair == 7 && in_range(upcard, 2, 7)) ||
                               (pair == 9 && (in_range(upcard, 2, 6) || in_range(upcard, 8, 9)));
            if (split) {
                auto actions = pair == 1 && upcard == 6 ? std::vector<Action>{p, d, h} : std::vector<Action>{p};
                definition.entries.push_back(entry(StrategyGrid::pair, pair, upcard, std::move(actions)));
            }
        }
    }
    auto insurance = entry(StrategyGrid::offer, 0, 1, {Action::decline});
    insurance.phase = Phase::insurance;
    definition.entries.push_back(std::move(insurance));

    StrategyVariant hit_soft_17;
    hit_soft_17.soft17 = true;
    hit_soft_17.cells = {
        entry(StrategyGrid::hard, 11, 1, {d, h}), entry(StrategyGrid::hard, 15, 1, {r, h}),
        entry(StrategyGrid::hard, 17, 1, {r, s}), entry(StrategyGrid::pair, 8, 1, {r, p}),
        entry(StrategyGrid::soft, 18, 2, {d, s}), entry(StrategyGrid::soft, 19, 6, {d, s})
    };
    definition.variants.push_back(std::move(hit_soft_17));

    StrategyVariant no_das;
    no_das.double_after_split = false;
    no_das.cells = {
        entry(StrategyGrid::pair, 2, 2, {}), entry(StrategyGrid::pair, 2, 3, {}),
        entry(StrategyGrid::pair, 3, 2, {}), entry(StrategyGrid::pair, 3, 3, {}),
        entry(StrategyGrid::pair, 4, 5, {}), entry(StrategyGrid::pair, 4, 6, {}),
        entry(StrategyGrid::pair, 6, 2, {})
    };
    definition.variants.push_back(std::move(no_das));
    return definition;
}

Action CompiledStrategy::Actions::get(Phase phase, int legal) const {
    if (phase == Phase::play) return static_cast<Action>(play[legal]);
    return (bits(offer) & legal) != 0 ? offer : no_action;
}

CompiledStrategy::Cell& CompiledStrategy::OriginTables::at(StrategyGrid grid, int total, int upcard) {
    switch (grid) {
    case StrategyGrid::hard: return totals[0][total][upcard];
    case StrategyGrid::soft: return totals[1][total][upcard];
    case StrategyGrid::pair: return pair[total][upcard];
    case StrategyGrid::offer: return offer[upcard];
    }
    throw std::invalid_argument("invalid strategy grid");
}

CompiledStrategy CompiledStrategy::compile(const StrategyDefinition& definition, const Rules& rules,
                                           const CompiledCount& count) {
    validate_deck_range(definition.first_deck, definition.last_deck);
    if (definition.schema_version != 1 || definition.id == 0 || definition.version == 0 ||
        !in_range(count.decks(), definition.first_deck, definition.last_deck) ||
        (definition.american_peek_only && (rules.dealer_sequence != DealerSequence::american_peek || rules.early_upcards))) {
        throw std::invalid_argument("invalid strategy identity or unsupported preset rules");
    }
    if (rules.pair_mode != PairMode::same_rank && rules.pair_mode != PairMode::equal_value) {
        throw std::invalid_argument("invalid pair rule");
    }

    CompiledStrategy result;
    result.id_ = definition.id;
    result.version_ = definition.version;
    result.equal_value_pairs_ = rules.pair_mode == PairMode::equal_value;
    result.tables_.resize(3);
    std::unordered_set<unsigned> ids;
    std::unordered_map<const Cell*, unsigned> variant_priorities;
    const auto compile_entry = [&](const StrategyEntry& entry, bool active, unsigned priority) {
        const int phase = phase_index(entry.phase);
        const bool ordinary = entry.phase == Phase::play;
        const bool conditional = entry.overlay || entry.predicate.signal != CountSignal::always;
        const bool exact = entry.composition != CompositionKind::none;
        if (entry.source_id == 0 || !ids.insert(entry.source_id).second || !in_range(entry.upcard, 1, 10) ||
            (entry.phase == Phase::insurance && entry.upcard != 1) ||
            (entry.origin != StrategyOrigin::any && entry.origin != StrategyOrigin::original &&
             entry.origin != StrategyOrigin::split) ||
            (!ordinary && entry.origin == StrategyOrigin::split) ||
            (priority != 0 && (exact || conditional))) {
            throw std::invalid_argument("invalid identity, origin, or variant strategy entry");
        }
        switch (entry.grid) {
        case StrategyGrid::hard:
            if (!in_range(entry.row, 4, 20)) throw std::invalid_argument("invalid hard strategy total");
            break;
        case StrategyGrid::soft:
            if (!in_range(entry.row, 12, ordinary ? 20 : 21)) throw std::invalid_argument("invalid soft strategy total");
            break;
        case StrategyGrid::pair:
            if (!ordinary || !in_range(entry.row, 1, 10)) throw std::invalid_argument("invalid pair strategy row");
            break;
        case StrategyGrid::offer:
            if (ordinary || entry.row != 0) throw std::invalid_argument("invalid offer strategy row");
            break;
        default: throw std::invalid_argument("invalid strategy grid");
        }
        bj::validate_predicate(entry.predicate);
        if ((!ordinary && entry.actions.size() != 1) || entry.actions.size() > 5 ||
            (entry.actions.empty() && (entry.grid != StrategyGrid::pair || exact || conditional))) {
            throw std::invalid_argument("invalid strategy action list length");
        }
        Actions actions;
        actions.source_id = entry.source_id;
        int used = 0;
        for (Action action : entry.actions) {
            const int bit = bits(action);
            if (bit <= 0 || bit > bits(Action::decline) || (bit & (bit - 1)) != 0 || (used & bit) != 0 ||
                (bit & (ordinary ? ordinary_mask : offer_mask)) == 0 ||
                (action == Action::split && entry.grid != StrategyGrid::pair && !exact)) {
                throw std::invalid_argument("invalid action for strategy cell");
            }
            used |= bit;
            if (!ordinary) actions.offer = action;
            else {
                for (int mask = 1; mask <= ordinary_mask; ++mask) {
                    if ((mask & bit) != 0 && actions.play[mask] == 0) actions.play[mask] = static_cast<std::uint8_t>(bit);
                }
            }
        }

        auto cards = entry.cards;
        int exact_total = 0;
        if (exact) {
            if (!in_range(entry.card_count, 2, 3) || (entry.composition != CompositionKind::ranks &&
                                                     entry.composition != CompositionKind::faces)) {
                throw std::invalid_argument("unsupported strategy composition");
            }
            Hand hand;
            for (int i = 0; i < entry.card_count; ++i) {
                const int card = cards[i];
                const bool ranks = entry.composition == CompositionKind::ranks;
                if (!in_range(card, ranks ? 1 : 0, ranks ? 13 : cards_per_deck - 1)) {
                    throw std::invalid_argument("invalid strategy composition card");
                }
                hand.add(Card::from_face(ranks ? 4 * (card - 1) : card));
            }
            std::sort(cards.begin(), cards.begin() + entry.card_count);
            exact_total = hand.total();
            const bool pair = entry.card_count == 2 && (result.equal_value_pairs_ ? hand[0].value() == hand[1].value()
                                                                                : hand[0].rank() == hand[1].rank());
            if (!in_range(exact_total, 4, ordinary || entry.phase == Phase::early ? 20 : 21) ||
                (entry.grid == StrategyGrid::hard && (hand.soft() || entry.row != exact_total)) ||
                (entry.grid == StrategyGrid::soft && (!hand.soft() || entry.row != exact_total)) ||
                (entry.grid == StrategyGrid::pair && (!pair || entry.row != hand[0].value())) ||
                (entry.phase != Phase::play && entry.card_count != 2) ||
                (used & bits(Action::split) && !pair)) {
                throw std::invalid_argument("composition cannot match the strategy cell or actions");
            }
        } else if (entry.card_count != 0) {
            throw std::invalid_argument("strategy composition kind is required");
        }
        if (std::any_of(cards.begin() + entry.card_count, cards.end(), [](int card) { return card != 0; })) {
            throw std::invalid_argument("unused strategy composition cards must be zero");
        }
        if (!active || (definition.basic_only && conditional)) return;
        count.validate_predicate(entry.predicate);
        result.requires_count_ |= entry.predicate.signal != CountSignal::always;

        for (int split = 0; split <= 1; ++split) {
            if ((entry.origin == StrategyOrigin::original && split) ||
                (entry.origin == StrategyOrigin::split && !split) || (!ordinary && split)) continue;

            auto& tables = result.tables_[phase][split];
            auto& cell = tables.at(entry.grid, entry.row, entry.upcard);
            if (exact) {
                tables.exact[entry.upcard][exact_total][entry.card_count - 2].push_back(
                    {actions, entry.predicate, entry.composition, cards});
            } else if (conditional) {
                cell.deviations.push_back({actions, entry.predicate, entry.composition, cards});
            } else if (priority == 0) {
                if (cell.base.source_id) throw std::invalid_argument("overlapping strategy base cells");
                cell.base = actions;
            } else {
                auto [existing, inserted] = variant_priorities.emplace(&cell, priority);
                if (!inserted && existing->second == priority) {
                    throw std::invalid_argument("conflicting strategy variants at equal priority");
                }
                if (inserted || priority > existing->second) {
                    existing->second = priority;
                    cell.base = actions;
                }
            }
        }
    };

    for (const auto& entry : definition.entries) compile_entry(entry, true, 0);
    // Sort by priority so equal-priority conflicts are caught even if a higher variant exists.
    std::vector<const StrategyVariant*> variants;
    for (const auto& variant : definition.variants) variants.push_back(&variant);
    std::stable_sort(variants.begin(), variants.end(), [](const StrategyVariant* a, const StrategyVariant* b) {
        return a->priority < b->priority;
    });
    for (const auto* variant : variants) {
        validate_deck_range(variant->first_deck, variant->last_deck);
        if (variant->priority == 0) throw std::invalid_argument("strategy variant priority must be positive");
        const bool active = in_range(count.decks(), variant->first_deck, variant->last_deck) &&
                            (!variant->soft17 || *variant->soft17 == rules.soft17) &&
                            (!variant->double_after_split || *variant->double_after_split == rules.double_after_split);
        for (const auto& entry : variant->cells) compile_entry(entry, active, variant->priority);
    }

    for (int upcard = 1; upcard <= 10; ++upcard) {
        const int origin_count = rules.max_hands_per_spot > 1 ? 2 : 1;
        for (int split = 0; split < origin_count; ++split) {
            const auto& tables = result.tables_[phase_index(Phase::play)][split];
            for (int soft = 0; soft <= 1; ++soft) {
                for (int total = soft ? 12 : 4; total <= 20; ++total) {
                    if (tables.totals[soft][total][upcard].base.play[hit_stand] == 0) {
                        throw std::invalid_argument("strategy needs a hard or soft hit/stand fallback");
                    }
                }
            }
            if (split && rules.resplit_aces && !rules.hit_split_aces && rules.max_hands_per_spot > 2) {
                const int mask = bits(Action::stand) | bits(Action::split);
                if (tables.pair[1][upcard].base.play[mask] == 0 && tables.totals[1][12][upcard].base.play[mask] == 0) {
                    throw std::invalid_argument("strategy needs a split or stand fallback for restricted split aces");
                }
            }
        }

        for (const Phase phase : {Phase::insurance, Phase::early}) {
            const bool insured = phase == Phase::insurance && upcard == 1 && rules.insurance != Insurance::disabled;
            const bool early = phase == Phase::early && (rules.early_upcards & (1u << upcard)) != 0;
            if (!insured && !early) continue;
            const auto& tables = result.tables_[phase_index(phase)][0];
            if (tables.offer[upcard].base.offer != no_action) continue;
            for (int a = 1; a <= 10; ++a) {
                for (int b = a; b <= 10; ++b) {
                    const int total = a + b + (a == 1 ? 10 : 0);
                    const bool natural = a == 1 && b == 10;
                    if ((early && natural) || (insured && rules.insurance == Insurance::naturals_only && !natural)) {
                        continue;
                    }
                    if (tables.totals[a == 1][total][upcard].base.offer == no_action) {
                        throw std::invalid_argument("strategy needs a fallback answer for every enabled offer");
                    }
                }
            }
        }
    }
    return result;
}

std::vector<StrategyChoice> CompiledStrategy::choices(Phase phase, bool from_split, int pair, bool soft, int total,
                                                      int upcard, int legal) const {
    const auto& tables = tables_[phase_index(phase)][from_split];
    std::vector<StrategyChoice> result;
    const auto append = [&](const Cell& cell) {
        for (const auto& candidate : cell.deviations) {
            const Action action = candidate.actions.get(phase, legal);
            if (action != no_action) result.push_back({candidate.predicate, action});
        }
        const Action action = cell.base.get(phase, legal);
        if (action != no_action) result.push_back({{}, action});
    };
    if (phase == Phase::play && pair) append(tables.pair[pair][upcard]);
    append(tables.totals[soft][total][upcard]);
    if (phase != Phase::play) append(tables.offer[upcard]);
    return result;
}

bool CompiledStrategy::has_exact() const {
    for (const auto& phase : tables_)
        for (const auto& origin : phase)
            for (const auto& upcard : origin.exact)
                for (const auto& total : upcard)
                    for (const auto& entries : total)
                        if (!entries.empty()) return true;
    return false;
}

Action CompiledStrategy::choose(const Decision& decision, const CountSnapshot& count, unsigned* source_id) const {
    const int upcard = decision.upcard.value();
    const int total = decision.hand.total();
    const int length = decision.hand.size();
    const int allowed = decision.phase == Phase::play ? ordinary_mask : offer_mask;
    if (!in_range(upcard, 1, 10) || !in_range(total, 4, 21) || length < 2 || decision.legal <= 0 ||
        (decision.legal & ~allowed) != 0) {
        throw std::invalid_argument("invalid strategy decision state");
    }
    const auto& tables = tables_[phase_index(decision.phase)][decision.from_split];
    const auto resolve = [&](const Actions& actions) {
        const Action action = actions.get(decision.phase, decision.legal);
        if (action != no_action && source_id) *source_id = actions.source_id;
        return action;
    };
    const auto resolve_cell = [&](const Cell& cell) {
        for (const auto& candidate : cell.deviations) {
            if (!matches(candidate.predicate, count)) continue;
            const Action action = resolve(candidate.actions);
            if (action != no_action) return action;
        }
        return resolve(cell.base);
    };

    if (length <= 3) {
        const auto& exact = tables.exact[upcard][total][length - 2];
        if (!exact.empty()) {
            std::array<int, 3> composition[2]{};
            for (int i = 0; i < length; ++i) {
                composition[0][i] = decision.hand[i].rank();
                composition[1][i] = decision.hand[i].face();
            }
            for (auto& key : composition) std::sort(key.begin(), key.begin() + length);
            for (const auto& candidate : exact) {
                const auto& key = composition[candidate.composition == CompositionKind::faces];
                if (candidate.cards != key || !matches(candidate.predicate, count)) continue;
                const Action action = resolve(candidate.actions);
                if (action != no_action) return action;
            }
        }
    }
    if (decision.phase == Phase::play && length == 2) {
        const Card first = decision.hand[0], second = decision.hand[1];
        if (equal_value_pairs_ ? first.value() == second.value() : first.rank() == second.rank()) {
            const Action action = resolve_cell(tables.pair[first.value()][upcard]);
            if (action != no_action) return action;
        }
    }
    const Action total_action = resolve_cell(tables.totals[decision.hand.soft()][total][upcard]);
    if (total_action != no_action) return total_action;
    if (decision.phase != Phase::play) {
        const Action offer_action = resolve_cell(tables.offer[upcard]);
        if (offer_action != no_action) return offer_action;
    }
    throw std::logic_error("strategy produced no legal action");
}

} // namespace bj
