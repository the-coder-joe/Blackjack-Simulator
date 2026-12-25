// Plays the same seeds through the general and the fast engine and compares everything.
#include "aggregation.hpp"
#include "fast.hpp"

#include <iostream>
#include <random>
#include <stdexcept>
#include <string>

namespace {
using namespace bj;

void check(bool condition, const std::string& message) {
    if (!condition) throw std::runtime_error(message);
}

int pick(std::mt19937& random, int low, int high) {
    return low + static_cast<int>(random() % static_cast<unsigned>(high - low + 1));
}

CountPredicate random_predicate(std::mt19937& random, bool true_count) {
    constexpr CountComparison comparisons[]{CountComparison::at_least, CountComparison::greater,
                                            CountComparison::at_most, CountComparison::less};
    CountPredicate result{CountSignal::running, comparisons[random() % 4], {pick(random, -6, 8)}};
    if (true_count) {
        result.signal = random() % 2 ? CountSignal::rounded : CountSignal::raw;
        if (result.signal == CountSignal::raw && random() % 2) result.threshold = {pick(random, -9, 11), 2};
    }
    return result;
}

CountDefinition random_count(std::mt19937& random) {
    auto count = CountDefinition::hi_lo();
    switch (random() % 4) {
    case 1: // Unbalanced running count.
        count.mode = CountMode::running;
        for (int face = 24; face < 28; ++face) count.tags[face] = {1};
        for (int decks = 0; decks < 8; ++decks) count.initial[decks] = Rational{-4 * decks};
        break;
    case 2: // Half points and half-deck estimation.
        for (int face = 4; face < 8; ++face) count.tags[face] = {1, 2};
        for (int face = 32; face < 36; ++face) count.tags[face] = {-1, 2};
        count.estimation_cards = 26;
        count.minimum_remaining_cards = 26;
        count.final_rounding = CountRounding::nearest_even;
        break;
    case 3:
        count.final_rounding = CountRounding::truncate;
        count.shift = {1, 3};
        break;
    }
    return count;
}

Player random_player(std::mt19937& random, const Rules& rules) {
    Player player;
    if (random() % 5 == 0) player.count.reset();
    else player.count = random_count(random);
    auto& strategy = player.strategy;
    strategy.first_deck = 1;
    strategy.last_deck = 8;
    if (!player.count || random() % 4 == 0) return player;

    const bool true_count = player.count->mode == CountMode::true_count;
    if (random() % 4 == 0) player.bet_tags = CountDefinition::hi_lo().tags;
    if (random() % 4 == 0) player.insurance_tags = CountDefinition::hi_lo().tags;
    strategy.basic_only = false;
    unsigned id = 900000;
    if (rules.insurance != Insurance::disabled) {
        StrategyEntry insure;
        insure.source_id = id++;
        insure.overlay = true;
        insure.phase = Phase::insurance;
        insure.grid = StrategyGrid::offer;
        insure.upcard = 1;
        insure.predicate = random_predicate(random, true_count);
        insure.actions = {Action::accept};
        strategy.entries.push_back(insure);
    }
    for (int i = pick(random, 0, 40); i > 0; --i) {
        StrategyEntry entry;
        entry.source_id = id++;
        entry.overlay = true;
        entry.upcard = pick(random, 1, 10);
        entry.predicate = random_predicate(random, true_count);
        entry.origin = static_cast<StrategyOrigin>(random() % 3);
        const int grid = random() % 3;
        entry.grid = grid == 0 ? StrategyGrid::hard : grid == 1 ? StrategyGrid::soft : StrategyGrid::pair;
        entry.row = grid == 0 ? pick(random, 5, 18) : grid == 1 ? pick(random, 13, 19) : pick(random, 1, 10);
        constexpr Action actions[]{Action::hit, Action::stand, Action::double_down, Action::surrender};
        entry.actions = {grid == 2 ? Action::split : actions[random() % 4]};
        strategy.entries.push_back(entry);
    }
    return player;
}

struct Case {
    TableConfig table;
    CollectionPlan plan;
};

Case random_case(std::mt19937& random) {
    Case result;
    auto& table = result.table;
    auto& rules = table.rules;
    table.decks = pick(random, 1, 8);
    rules.soft17 = random() % 2;
    rules.double_after_split = random() % 2;
    rules.resplit_aces = random() % 2;
    rules.hit_split_aces = random() % 3 == 0;
    rules.insurance = static_cast<Insurance>(random() % 3);
    rules.pair_mode = static_cast<PairMode>(random() % 2);
    rules.max_hands_per_spot = pick(random, 1, 5);
    if (random() % 2) {
        rules.late_upcards = 0x7fe;
        rules.surrender_after_split = random() % 3 == 0;
        rules.surrender_multi = random() % 3 == 0;
    }
    if (random() % 3 == 0) rules.double_hard = 0xe00;
    if (random() % 3 == 0) rules.double_soft = 0;
    if (random() % 2) { rules.natural_num = 6; rules.natural_den = 5; }
    table.burns = pick(random, 0, 3);
    table.expose_burns = random() % 2;

    const int seats = table.decks == 1 ? 1 : pick(random, 1, table.decks < 4 ? 3 : 7);
    table.stop = Cut{std::min(20 + 5 * seats + pick(random, 0, 30), table.decks * 52 - 8)};
    table.players.clear();
    table.seats.clear();
    for (int i = 0; i < seats; ++i) table.players.push_back(random_player(random, rules));
    // Seat order differs from player order.
    for (int i = 0; i < seats; ++i) table.seats.push_back({2 * i, {(i + 1) % seats, 1}});

    result.plan.max_shoes = 60;
    for (int i = 0; i < seats; ++i) {
        if (i && random() % 2) continue;
        Coverage coverage;
        coverage.player = i;
        const auto& count = table.players[i].count;
        if (!count || random() % 5 == 0) coverage.signal.reset();
        else if (count->mode == CountMode::running) coverage.signal = CountSignal::running;
        else if (random() % 2) { coverage.signal = CountSignal::raw; coverage.steps = 2; }
        coverage.minimum = -pick(random, 2, 20);
        coverage.maximum = pick(random, 2, 20);
        coverage.depth_width = random() % 2 ? 1 : 26;
        result.plan.players.push_back(coverage);
    }
    return result;
}

void compare_totals(const BatchResult& a, const BatchResult& b) {
    check(a.identity == b.identity && a.dealer_rounds == b.dealer_rounds && a.scale == b.scale &&
          a.players.size() == b.players.size(), "batch totals differ");
    for (std::size_t i = 0; i < a.players.size(); ++i) {
        const auto& left = a.players[i];
        const auto& right = b.players[i];
        check(left.rows == right.rows, "result rows differ");
        check(left.moments.size() == right.moments.size(), "moment columns differ");
        for (std::size_t m = 0; m < left.moments.size(); ++m)
            check(left.moments[m].width == right.moments[m].width && left.moments[m].sums == right.moments[m].sums,
                  "moment sums differ");
        check(right.sign_counts.empty() && right.action_counts.empty() && right.histogram.empty(), "unexpected extras");
    }
}

// Card order, every spot in every round, and where the random stream ends.
std::uint64_t compare_rounds(const TableConfig& config, std::uint64_t stream) {
    const TablePlan table(config);
    const auto block = fast::compile(table, {});
    check(block != nullptr, "case should use the fast engine");
    const auto& game = block->game();
    Stream general(99, stream), quick(99, stream);
    fast::Deck deck(game, quick);
    std::uint64_t splits = 0;
    for (int shoe = 0; shoe < 12; ++shoe) {
        const auto expected = table.run(general, {.trace = true});
        deck.shuffle();
        std::size_t round = 0;
        const auto play = [&]<int Counts>() {
            return fast::play_shoe<Counts>(game, deck, [&](int depth, const std::int32_t*, const fast::Spot* spots) {
                check(round < expected.trace.size() && expected.trace[round].settlement, "round count differs");
                const auto& trace = expected.trace[round++];
                check(trace.depth == depth, "round starts at a different card");
                const auto& ledger = trace.settlement->spots;
                for (std::size_t seat = 0; seat < ledger.size(); ++seat) {
                    check(ledger[seat].net_ticks == spots[seat].net, "spot result differs");
                    check(ledger[seat].hands.size() == std::size_t(spots[seat].splits) + 1, "split count differs");
                    splits += spots[seat].splits;
                }
                for (const auto& event : trace.settlement->events)
                    if (event.kind == EventKind::reveal)
                        check(Card::from_face(event.face).bits() == deck.card(event.source_id), "card order differs");
            });
        };
        const auto status = game.counts == 1 ? play.template operator()<1>() : game.counts == 2 ? play.template operator()<2>()
            : game.counts == 4 ? play.template operator()<4>() : play.template operator()<8>();
        check(status == fast::Status::ok, "fast round failed");
        check(int(round) == expected.rounds, "round count differs");
    }
    for (int i = 0; i < 3; ++i) check(general.next() == quick.next(), "random streams end at different points");
    return splits;
}

void test_random_cases() {
    std::mt19937 random(20261225);
    std::uint64_t splits = 0, rounds = 0;
    int covered = 0, exhausted = 0;
    for (int number = 0; number < 120; ++number) {
        auto test = random_case(random);
        try {
            test.plan.engine = Engine::general;
            Collector general(test.table, test.plan);
            test.plan.engine = Engine::automatic;
            Collector automatic(test.table, test.plan);
            if (!automatic.fast()) continue; // More distinct counts than the fast engine holds.
            ++covered;
            auto worker = automatic.new_worker();
            bool complete = true;
            for (std::uint64_t stream = 0; stream < 2; ++stream) {
                const Batch batch{99, stream + 10 * std::uint64_t(number), stream, stream, 60};
                BatchResult expected;
                bool failed = false;
                try { expected = general.run(batch); }
                catch (const std::out_of_range&) { failed = true; }
                if (failed) {
                    ++exhausted;
                    complete = false;
                    bool same = false;
                    try { worker.run(batch); }
                    catch (const std::out_of_range&) { same = true; }
                    check(same, "only the general engine ran out of cards");
                    continue;
                }
                rounds += expected.dealer_rounds;
                compare_totals(expected, worker.run(batch));
            }
            // The same shoes, so none of them can run out.
            if (complete) splits += compare_rounds(test.table, 10 * std::uint64_t(number));
        } catch (const std::exception& error) {
            throw std::runtime_error("case " + std::to_string(number) + ": " + error.what());
        }
    }
    check(covered > 100 && splits > 100, "too few cases reached the fast engine");
    std::cout << covered << " setups, " << rounds << " rounds, " << exhausted << " batches ran out of cards\n";
}

void test_exhausted_shoe() {
    TableConfig table;
    table.decks = 1;
    table.stop = Cut{1};
    table.players[0].strategy.first_deck = 1;
    CollectionPlan plan{.players = {{}}, .max_shoes = 1000};
    plan.engine = Engine::fast;
    Collector fast(table, plan);
    plan.engine = Engine::general;
    Collector general(table, plan);
    const auto fails = [](Collector& collector) {
        try { collector.run({1, 1, 0, 0, 1000}); }
        catch (const std::out_of_range&) { return true; }
        return false;
    };
    check(fails(fast) && fails(general), "an empty shoe must fail in both engines");
    // A failed batch leaves nothing behind.
    int compared = 0;
    for (std::uint64_t stream = 2; stream < 40; ++stream) {
        const Batch batch{1, stream, 0, 0, 1};
        try { general.run(batch); } catch (const std::out_of_range&) { continue; }
        compare_totals(general.run(batch), fast.run(batch));
        ++compared;
    }
    check(compared > 0, "no complete batch after a failure");
}

void test_fallback() {
    const auto uses_fast = [](auto change) {
        TableConfig table;
        CollectionPlan plan{.players = {{}}};
        change(table, plan);
        return Collector(table, plan).fast();
    };
    check(uses_fast([](auto&, auto&) {}), "the default setup must be fast");
    check(!uses_fast([](auto& t, auto&) { t.stop = FixedRounds{4}; }), "fixed rounds need the general engine");
    check(!uses_fast([](auto&, auto& p) { p.players[0].flags = distribution; }), "histograms need the general engine");
    check(!uses_fast([](auto& t, auto&) { t.players[0].participation.bands = {{0, 312, true,
        CountPredicate{CountSignal::rounded, CountComparison::at_most, {-1}}}}; }), "leaving needs the general engine");
    check(!uses_fast([](auto& t, auto&) { t.seats.push_back({1, {0, 2}}); }), "two spots need the general engine");
}
} // namespace

int main() {
    try {
        test_fallback();
        test_exhausted_shoe();
        test_random_cases();
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
