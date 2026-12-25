#include "strategy.hpp"

#include <algorithm>
#include <initializer_list>
#include <iostream>
#include <limits>
#include <stdexcept>

using namespace bj;

namespace {

void check(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

template<class Error = std::invalid_argument, class Operation>
void rejects(Operation operation, const char* message) {
    try {
        operation();
    } catch (const Error&) {
        return;
    }
    throw std::runtime_error(message);
}

Card card(int rank, int suit = 0) { return Card::from_face(4 * (rank - 1) + suit); }

constexpr int bit(Action action) { return static_cast<int>(action); }
constexpr int hit_stand = bit(Action::hit) | bit(Action::stand);
constexpr int offers = bit(Action::accept) | bit(Action::decline);

Decision decision(std::initializer_list<Card> cards, int dealer_rank, int legal = hit_stand,
                  bool from_split = false, Phase phase = Phase::play) {
    Hand hand;
    for (Card c : cards) hand.add(c);
    return {{0, 1}, 0, phase, hand, card(dealer_rank), legal, from_split};
}

void count_observations() {
    const auto count = CompiledCount::compile(CountDefinition::hi_lo(), 6);
    CountObserver observer(count), other(count);
    const auto prebet = observer.snapshot({0, 0, 0});
    const int sequence[] = {2, 6, 7, 13, 1};
    const int expected[] = {1, 2, 2, 1, 0};
    for (int i = 0; i < 5; ++i) {
        if (i == 3) {
            const auto hidden = observer.snapshot({3, 4, 0});
            check(hidden.running == Rational{2} && hidden.raw == Rational{26, 77}, "hidden king only affects depth");
        }
        observer.observe(card(sequence[i]));
        check(observer.snapshot({i + 1, i + 1, 0}).running == Rational{expected[i]}, "Hi-Lo tag order");
    }
    observer.observe(card(2));
    check(prebet.running == Rational{0} && other.snapshot({0, 5, 0}).running == Rational{0},
          "bet snapshot and independent observer stay unchanged");
    observer.reset();
    check(observer.snapshot({0, 0, 0}).running == Rational{0}, "reset to initial count");

    for (int face = 0; face < 52; ++face) {
        observer.observe(Card::from_face(face));
    }
    check(observer.snapshot({52, 52, 52}).running == Rational{0}, "full set of Hi-Lo tags balances");
}

void depth_and_rounding() {
    auto definition = CountDefinition::hi_lo();
    definition.initial[5] = Rational{6};
    auto count = CompiledCount::compile(definition, 6);
    CountObserver observer(count);
    for (int dealt = 0; dealt <= 312; ++dealt) {
        const auto snapshot = observer.snapshot({0, dealt, 0});
        const int remaining = std::max(312 - dealt, 1);
        check(snapshot.raw.numerator * remaining == snapshot.raw.denominator * 312 &&
              snapshot.rounded == 312 / remaining, "exact depth conversion across entire shoe");
    }

    definition.estimation_cards = 26;
    definition.estimation_rounding = CountRounding::nearest_even;
    definition.basis = CountBasis::seen;
    count = CompiledCount::compile(definition, 6);
    check(observer.snapshot({143, 208, 52}).raw == Rational{2}, "seen depth and estimation tie to even");
    definition.basis = CountBasis::dealt;
    count = CompiledCount::compile(definition, 6);
    check(observer.snapshot({143, 208, 52}).raw == Rational{3}, "dealt depth independently uses hidden cards");
    definition.basis = CountBasis::discarded;
    count = CompiledCount::compile(definition, 6);
    check(observer.snapshot({143, 208, 52}).raw == Rational{6, 5}, "discarded depth excludes live layout");
    definition.divisor_unit_cards = 26;
    count = CompiledCount::compile(definition, 6);
    check(observer.snapshot({143, 208, 52}).raw == Rational{3, 5}, "divisor units independent of estimation");

    definition = CountDefinition::hi_lo();
    const CountRounding roundings[] = {CountRounding::floor, CountRounding::truncate,
                                      CountRounding::nearest_up, CountRounding::nearest_even};
    const int negative[] = {-2, -1, -1, -2}, positive[] = {2, 2, 3, 2};
    for (int i = 0; i < 4; ++i) {
        definition.final_rounding = roundings[i];
        definition.initial[5] = Rational{-3};
        count = CompiledCount::compile(definition, 6);
        observer.reset();
        check(observer.snapshot({0, 208, 0}).rounded == negative[i], "rounding a negative half tie");
        definition.initial[5] = Rational{5};
        count = CompiledCount::compile(definition, 6);
        observer.reset();
        check(observer.snapshot({0, 208, 0}).rounded == positive[i], "rounding a positive half tie");
    }
}

void custom_counts() {
    auto definition = CountDefinition::hi_lo();
    definition.tags = {};
    definition.tags[card(7, 1).face()] = {3, 2};
    definition.tags[card(7, 2).face()] = {-1, 2};
    definition.initial[5] = Rational{-1, 4};
    definition.offset = Rational{1, 2};
    SideCountDefinition aces;
    aces.name = "Aces";
    for (int i = 0; i < 4; ++i) aces.tags[card(1, i).face()] = {1};
    definition.side_counts.push_back(aces);
    definition.segments = {{1, 104, CountConversion::divide, {2}, {}},
                           {105, 312, CountConversion::multiply, {1, 2}, {}}};
    const auto count = CompiledCount::compile(definition, 6);
    CountObserver observer(count);
    observer.observe(card(7, 1));
    observer.observe(card(7, 2));
    observer.observe(card(7, 0));
    observer.observe(card(1));
    const auto at = observer.snapshot({4, 208, 0});
    check(at.running == Rational{5, 4} && at.raw == Rational{5, 8} &&
          observer.snapshot({4, 207, 0}).raw == at.raw, "fractional color tags, offset and segment boundary");
    check(observer.side_count(0) == Rational{1}, "side count uses a separate grid");
    observer.reset();
    check(observer.snapshot({0, 0, 0}).running == Rational{1, 4} && observer.side_count(0) == Rational{},
          "reset side count and resolved IRC");
    definition.segments.back().coefficient = {1, 4};
    const auto segmented = CompiledCount::compile(definition, 6);
    CountObserver pieces(segmented);
    check(pieces.snapshot({0, 208, 0}).raw == Rational{1, 8} &&
          pieces.snapshot({0, 207, 0}).raw == Rational{1, 16}, "adjacent depths select different segments");

    definition.tags = {};
    definition.tags[0] = {1};
    definition.initial[0] = Rational{0};
    definition.offset = {};
    definition.segments = {{1, 52, CountConversion::lookup, {1}, {{3}, {1, 2}}}};
    const auto lookup = CompiledCount::compile(definition, 1);
    CountObserver mapped(lookup);
    check(mapped.snapshot({0, 0, 0}).raw == Rational{3}, "lookup starts at minimum RC");
    mapped.observe(card(1));
    check(mapped.snapshot({1, 1, 0}).raw == Rational{1, 2}, "nonmonotone exact lookup");

    definition.segments.front().lookup.pop_back();
    rejects([&] { CompiledCount::compile(definition, 1); }, "short lookup accepted");
    definition.segments = {{1, 25, CountConversion::divide, {2}, {}},
                           {25, 52, CountConversion::multiply, {1, 2}, {}}};
    rejects([&] { CompiledCount::compile(definition, 1); }, "overlapping segments accepted");
    definition.segments.clear();
    definition.initial[0].reset();
    rejects([&] { CompiledCount::compile(definition, 1); }, "missing initial count accepted");
    definition.initial[0] = Rational{};
    definition.tags[0] = {1, 0};
    rejects([&] { CompiledCount::compile(definition, 1); }, "zero denominator accepted");
    definition.tags[0] = {std::numeric_limits<std::int64_t>::max()};
    rejects<std::overflow_error>([&] { CompiledCount::compile(definition, 6); }, "out of range tags accepted");
}

void exact_thresholds() {
    const CountSnapshot negative{{-3}, {-3, 2}, -2, CountRounding::floor};
    const CountPredicate inherited{CountSignal::rounded, CountComparison::at_least, {-1}};
    CountPredicate truncate = inherited;
    truncate.rounding_override = CountRounding::truncate;
    check(!matches(inherited, negative) && matches(truncate, negative) && negative.rounded == -2,
          "rounding override leaves original snapshot intact");

    const CountSnapshot below{{0}, {249, 100}, 2}, at{{0}, {5, 2}, 2}, above{{0}, {251, 100}, 2};
    for (const auto comparison : {CountComparison::at_least, CountComparison::greater,
                                  CountComparison::at_most, CountComparison::less}) {
        const CountPredicate predicate{CountSignal::raw, comparison, {5, 2}};
        check(matches(predicate, below) == (comparison == CountComparison::less || comparison == CountComparison::at_most),
              "raw comparison just below boundary");
        check(matches(predicate, at) == (comparison == CountComparison::at_least || comparison == CountComparison::at_most),
              "raw comparison at exact boundary");
        check(matches(predicate, above) == (comparison == CountComparison::greater || comparison == CountComparison::at_least),
              "raw comparison just above boundary");
    }
    const auto max = std::numeric_limits<std::int64_t>::max();
    const CountPredicate near_one{CountSignal::running, CountComparison::greater, {max - 2, max - 1}};
    check(matches(near_one, {{max - 1, max}}), "exact comparison of fractions whose cross products overflow");
}

void preset() {
    const auto count = CompiledCount::compile(CountDefinition::hi_lo(), 6);
    auto definition = StrategyDefinition::six_deck_basic();
    Rules rules;
    rules.insurance = Insurance::all;
    rules.late_upcards = 0x7fe;
    const auto s17 = CompiledStrategy::compile(definition, rules, count);
    const CountSnapshot positive{{60}, {60}, 60}, negative{{-60}, {-60}, -60};
    check(!s17.requires_count(), "basic strategy has no count dependency");
    unsigned id = 0;
    const auto hard15 = decision({card(10), card(5)}, 10, hit_stand | bit(Action::surrender));
    check(s17.choose(hard15, positive, &id) == Action::surrender && id != 0 &&
          s17.choose(hard15, negative) == Action::surrender, "basic play independent of observed count");
    const auto insurance = decision({card(1), card(13)}, 1, offers, false, Phase::insurance);
    check(s17.choose(insurance, positive) == Action::decline, "basic strategy declines insurance on natural");
    const auto pair = decision({card(8), card(8, 1)}, 1, hit_stand | bit(Action::split) | bit(Action::surrender));
    check(s17.choose(pair, {}) == Action::split, "S17 pair beats total surrender");
    const auto soft18 = decision({card(1), card(7)}, 2, hit_stand | bit(Action::double_down));
    check(s17.choose(soft18, {}) == Action::stand, "S17 soft 18 stands against 2");
    const auto split2 = decision({card(2), card(2, 1)}, 2, hit_stand | bit(Action::split));
    check(s17.choose(split2, {}) == Action::split, "2,2 versus 2 splits with DAS");
    const auto split11 = decision({card(8), card(3)}, 6, hit_stand | bit(Action::double_down), true);
    check(s17.choose(split11, {}) == Action::double_down, "double split child if legal");
    auto no_double = split11;
    no_double.legal = hit_stand;
    check(s17.choose(no_double, {}) == Action::hit, "unavailable double falls back to hit");

    rules.soft17 = true;
    rules.double_after_split = false;
    const auto h17 = CompiledStrategy::compile(definition, rules, count);
    check(h17.choose(pair, {}) == Action::surrender && h17.choose(soft18, {}) == Action::double_down &&
          h17.choose(split2, {}) == Action::hit, "H17 and no-DAS replace the intended base cells");
    rules.dealer_sequence = DealerSequence::delayed;
    rejects([&] { CompiledStrategy::compile(definition, rules, count); }, "American basic strategy accepted delayed rules");
    rules.dealer_sequence = DealerSequence::american_peek;
    const auto one_deck = CompiledCount::compile(CountDefinition::hi_lo(), 1);
    rejects([&] { CompiledStrategy::compile(definition, rules, one_deck); }, "six-deck preset accepted one deck");
}

StrategyEntry deviation(unsigned id, StrategyGrid grid, int row, int upcard, CountPredicate predicate,
                        std::vector<Action> actions) {
    StrategyEntry entry;
    entry.source_id = id;
    entry.grid = grid;
    entry.row = row;
    entry.upcard = upcard;
    entry.predicate = predicate;
    entry.actions = std::move(actions);
    return entry;
}

void custom_strategy() {
    const auto count = CompiledCount::compile(CountDefinition::hi_lo(), 6);
    auto definition = StrategyDefinition::six_deck_basic();
    definition.basic_only = false;
    const CountPredicate at_zero{CountSignal::rounded, CountComparison::at_least, {0}};
    definition.entries.push_back(deviation(1001, StrategyGrid::hard, 16, 10, at_zero, {Action::stand}));
    auto exact = deviation(1002, StrategyGrid::hard, 16, 10, {}, {Action::stand});
    exact.composition = CompositionKind::faces;
    exact.card_count = 2;
    exact.cards = {card(8, 1).face(), card(8).face()};
    auto split_only = deviation(1003, StrategyGrid::pair, 8, 10,
                                {CountSignal::running, CountComparison::less, {0}}, {Action::stand});
    split_only.origin = StrategyOrigin::split;
    definition.entries.push_back(split_only);
    auto insurance = deviation(1004, StrategyGrid::offer, 0, 1,
                               {CountSignal::raw, CountComparison::at_least, {5, 2}}, {Action::accept});
    insurance.phase = Phase::insurance;
    definition.entries.push_back(insurance);

    Rules rules;
    rules.insurance = Insurance::all;
    const auto strategy = CompiledStrategy::compile(definition, rules, count);
    const CountSnapshot negative{{-1}, {-1, 2}, -1}, zero{};
    auto pair = decision({card(8), card(8, 1)}, 10);
    unsigned id = 0;
    check(strategy.requires_count() && strategy.choose(pair, negative) == Action::hit &&
          strategy.choose(pair, zero, &id) == Action::stand && id == 1001, "pair continues to hard 16 at cap");
    pair.legal |= bit(Action::split);
    check(strategy.choose(pair, negative) == Action::split && strategy.choose(pair, zero) == Action::split,
          "pair base precedes hard total deviation");
    pair.from_split = true;
    check(strategy.choose(pair, negative, &id) == Action::stand && id == 1003, "origin selects a resplit index");
    pair.from_split = false;
    const auto offer = decision({card(9), card(7)}, 1, offers, false, Phase::insurance);
    check(strategy.choose(offer, {{0}, {249, 100}, 2}) == Action::decline &&
          strategy.choose(offer, {{0}, {5, 2}, 2}, &id) == Action::accept && id == 1004,
          "insurance compares raw true count before final rounding");

    definition.entries.push_back(exact);
    auto three_cards = deviation(1005, StrategyGrid::hard, 16, 10, {}, {Action::stand});
    three_cards.composition = CompositionKind::ranks;
    three_cards.card_count = 3;
    three_cards.cards = {8, 4, 4};
    definition.entries.push_back(three_cards);
    const auto overridden = CompiledStrategy::compile(definition, rules, count);
    check(overridden.choose(pair, negative, &id) == Action::stand && id == 1002 &&
          strategy.choose(pair, negative) == Action::split, "face exception wins and old strategy is frozen");
    auto other_suit = decision({card(8), card(8, 2)}, 10, pair.legal);
    check(overridden.choose(other_suit, negative) == Action::split, "exact faces distinguish suits");
    check(overridden.choose(decision({card(4), card(8), card(4, 2)}, 10), negative, &id) == Action::stand &&
          id == 1005 && overridden.choose(decision({card(4), card(7), card(5)}, 10), negative) == Action::hit,
          "three-card rank multiset keeps repeated ranks and ignores deal order");

    definition.basic_only = true;
    const auto basic = CompiledStrategy::compile(definition, rules, count);
    check(!basic.requires_count() && basic.choose(offer, {{0}, {5, 2}, 2}) == Action::decline &&
          basic.choose(pair, negative) == Action::stand, "basic-only removes indices and preserves exact base exceptions");

    definition.basic_only = false;
    auto running_only = CountDefinition::hi_lo();
    running_only.mode = CountMode::running;
    const auto rc = CompiledCount::compile(running_only, 6);
    rejects([&] { CompiledStrategy::compile(definition, rules, rc); }, "TC predicate accepted with RC-only count");
    definition.entries.push_back(exact);
    rejects([&] { CompiledStrategy::compile(definition, rules, count); }, "duplicate source ID accepted");
    definition.entries.clear();
    rejects([&] { CompiledStrategy::compile(definition, rules, count); }, "incomplete decision grid accepted");
}

void pair_modes_and_early_offer() {
    const auto count = CompiledCount::compile(CountDefinition::hi_lo(), 6);
    auto definition = StrategyDefinition::six_deck_basic();
    definition.american_peek_only = false;
    definition.entries.push_back(deviation(1001, StrategyGrid::pair, 10, 6, {}, {Action::split}));
    auto decline = deviation(1002, StrategyGrid::offer, 0, 10, {}, {Action::decline});
    auto accept = deviation(1003, StrategyGrid::hard, 16, 10, {}, {Action::accept});
    decline.phase = accept.phase = Phase::early;
    definition.entries.push_back(decline);
    definition.entries.push_back(accept);

    Rules rules;
    rules.early_upcards = 1u << 10;
    const auto by_rank = CompiledStrategy::compile(definition, rules, count);
    rules.pair_mode = PairMode::equal_value;
    const auto by_value = CompiledStrategy::compile(definition, rules, count);
    auto mixed = decision({card(10), card(13)}, 6);
    check(by_rank.choose(mixed, {}) == Action::stand, "mixed ranks stand in a rank-pair game");
    mixed.legal |= bit(Action::split);
    check(by_value.choose(mixed, {}) == Action::split,
          "mixed tens use the pair row only with equal-value pair matching");
    const auto early16 = decision({card(10), card(6)}, 10, offers, false, Phase::early);
    const auto early17 = decision({card(10), card(7)}, 10, offers, false, Phase::early);
    check(by_rank.choose(early16, {}) == Action::accept && by_rank.choose(early17, {}) == Action::decline,
          "early surrender total rule precedes its default offer response");
    check(by_rank.choose(decision({card(10), card(6)}, 10), {}) == Action::hit,
          "early offer response does not enter normal play grid");
}

} // namespace

int main() try {
    count_observations();
    depth_and_rounding();
    custom_counts();
    exact_thresholds();
    preset();
    custom_strategy();
    pair_modes_and_early_offer();
} catch (const std::exception& error) {
    std::cerr << error.what() << '\n';
    return 1;
}
