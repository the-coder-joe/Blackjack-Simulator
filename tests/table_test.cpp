#include "table.hpp"

#include <array>
#include <iostream>
#include <stdexcept>

using namespace bj;

namespace {
void check(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

template<class E, class F>
void rejects(F operation) {
    try { operation(); }
    catch (const E&) { return; }
    throw std::runtime_error("expected failure");
}

Shoe script(std::initializer_list<int> ranks) {
    std::array<int, 14> copies{};
    std::vector<int> faces;
    for (int rank : ranks) faces.push_back(4 * (rank - 1) + copies.at(rank)++ % 4);
    return Shoe::scripted(6, faces);
}

CountPredicate at_least(int value) {
    return {CountSignal::running, CountComparison::at_least, {value}};
}

TableConfig two_players() {
    TableConfig config;
    config.players.emplace_back();
    config.seats = {{0,{0,1}}, {2,{1,1}}, {4,{0,2}}, {5,{1,2}}};
    return config;
}

const RunOptions both{std::vector<int>{0, 1}, true};
const RunOptions trace{std::nullopt, true};

void transitions() {
    auto config = two_players();
    config.stop = FixedRounds{4};
    auto& a = config.players[0].participation;
    auto& b = config.players[1].participation;
    a.bands = {{0,312,true,at_least(3),false,at_least(3)}};
    a.wait_rounds = 2;
    b.initially_playing = false;
    b.bands = {{0,312,at_least(3),false,false,at_least(3)}};
    b.last_entry = 5;
    auto cards = [] { return script({
        8,6,9,5,6,                // 17 vs 17, +3
        10,9,10,9,10,8,           // both stand, back to zero
        8,6,9,5,6,                // one spot, +3 again
        9,10,10,9,10,9,10,10,9,8 // X A, X B, Y A, Y B, dealer
    }); };
    auto shoe = cards();
    const auto result = TablePlan(config).run(shoe, both);
    const auto& t = result.trace;
    check(result.rounds == 4 && t.size() == 4 && shoe.dealt() == 26, "four locked deals");
    check(t[0].active == std::vector<Seat>{{0,1}}, "opening seat");
    check(t[1].active == std::vector<Seat>{{1,1},{1,2}}, "simultaneous departure and entry");
    check(t[2].active == std::vector<Seat>{{1,1}}, "delay and second spot off");
    check(t[3].active == std::vector<Seat>{{0,1},{1,1},{0,2},{1,2}}, "nonadjacent spots");
    check(t[1].proposals[0].wait == 2 && t[2].proposals[0].wait == 1, "watched delay");
    check(t[2].proposals[0].prebet->running == Rational{0}, "observer counted each card once");
    check(result.selected[0].watched == 2 && result.selected[0].initial_hands == 3 &&
          result.selected[1].watched == 1 && result.selected[1].initial_hands == 5,
          "count rounds separately from hands");
    a.allow_return = false;
    auto denied = cards();
    // Supply just the first three rounds and a new two-spot final deal.
    auto short_lineup = script({8,6,9,5,6, 10,9,10,9,10,8, 8,6,9,5,6, 10,9,10,9,10,8});
    check(TablePlan(config).run(short_lineup, both).selected[0].watched == 3, "no reentry");
    b.last_entry = 4;
    check(TablePlan(config).run(denied).end == ShoeEnd::empty_table, "inclusive entry cutoff");
}

void search_and_shuffle() {
    auto c = two_players();
    c.stop = Cut{298};
    auto& p = c.players[0].participation;
    p.bands = {{0,6}, {6,312,true,true,true}};
    p.search_rounds = 10;
    auto shoe = script({9,10,10,9,10,8, 10,10,9,8, 10,10,9,8});
    auto result = TablePlan(c).run(shoe, both);
    const auto& stats = result.selected[0];
    check(result.rounds == 3 && result.end == ShoeEnd::cut && stats.played == 1 &&
          stats.missed == 2 && stats.residual == 8 && stats.idle() == 10, "concurrent search");
    check(!result.trace[2].proposals[0].prebet && !result.selected[1].idle(), "away observer");
    p.shuffle_on_exit = true;
    const TablePlan plan(c);
    for (int i = 0; i < 2; ++i) {
        auto fresh = script({9,10,10,9,10,8});
        auto r = plan.run(fresh, both);
        check(r.rounds == 1 && r.end == ShoeEnd::forced_shuffle && r.selected[0].residual == 10 &&
              !r.trace.back().settlement && fresh.dealt() == 6, "no phantom shuffle round");
        check(r.trace.front().proposals[0].prebet->running == Rational{0}, "reset on fresh shoe");
    }
}

void mixed_outcomes() {
    TableConfig c;
    c.seats.push_back({3,{0,2}});
    c.stop = FixedRounds{2};
    auto& p = c.players[0].participation;
    p.bands = {{0,312,true,true,false,true}};
    for (unsigned mask : {0u, 2u, 3u, 6u}) {
        p.blocked_outcomes = mask;
        // Player totals 20 and 18 against 19. Preserve both signs even though they net to zero.
        auto shoe = script({10,10,10,10,8,9, 10,10,10,10,8,9});
        auto r = TablePlan(c).run(shoe, trace);
        check(r.trace[1].proposals[0].previous == (loss | win), "mixed outcomes");
        check(r.rounds == (mask >= 3 ? 2 : 1), "outcome blocks");
    }
}

void first_exposure() {
    auto compiled = CompiledCount::compile(CountDefinition::hi_lo(), 6);
    std::vector<ObserverHistory> histories(8, ObserverHistory(compiled));
    auto shoe = Shoe::scripted(6, {16,16}); // two identical fives
    auto five = shoe.draw({CardZone::player,7,0});
    histories[7].expose(0, five);
    check(histories[0].snapshot(shoe).running == Rational{0}, "private card leaked");
    check(histories[7].snapshot(shoe).running == Rational{1}, "private card missed");
    auto other = shoe.draw({CardZone::dealer});
    for (auto& observer : histories) {
        observer.expose(0, five);
        check(observer.snapshot(shoe).running == Rational{1}, "duplicate public reveal");
        observer.expose(1, other);
        check(observer.snapshot(shoe).running == Rational{2}, "same face, different card");
    }
}

void independent_observers() {
    auto c = two_players();
    c.stop = FixedRounds{1};
    for (int face = 24; face < 28; ++face) c.players[1].count->tags[face] = {1};
    for (int i = 0; i < 2; ++i) {
        StrategyEntry deviation;
        deviation.source_id = 91000 + i;
        deviation.row = 16;
        deviation.upcard = 10;
        deviation.predicate = at_least(i);
        deviation.actions = {Action::stand};
        c.players[i].strategy.basic_only = false;
        c.players[i].strategy.entries.push_back(deviation);
    }
    auto shoe = script({9,9,10,7,7,6,4,5});
    auto result = TablePlan(c).run(shoe, both);
    const auto& decisions = result.trace.front().decisions;
    check(decisions.front().count->running == Rational{-1} &&
          decisions.front().action == Action::hit, "first 16 vs ten");
    check(decisions.back().count->running == Rational{2} &&
          decisions.back().source_id == 91001 && decisions.back().action == Action::stand,
          "second observer sees sevens and the hit but no dealer hole");
    std::swap(c.players[0], c.players[1]);
    for (auto& reservation : c.seats) reservation.seat.player ^= 1;
    auto reordered = script({9,9,10,7,7,6,4,5});
    auto other = TablePlan(c).run(reordered, both);
    check(other.trace.front().decisions.back().source_id == 91001 &&
          reordered.dealt() == shoe.dealt(), "storage order cannot change deal order");
}

void boundaries() {
    TableConfig c;
    c.burns = 1;
    c.stop = FixedRounds{1};
    for (bool exposed : {false, true}) {
        c.expose_burns = exposed;
        auto shoe = script({2,8,6,9,5,6});
        auto result = TablePlan(c).run(shoe, trace);
        check(result.trace[0].depth == 1 && result.trace[0].proposals[0].prebet->running ==
              Rational{exposed ? 1 : 0}, "burn visibility");
    }
    c.burns = 0;
    c.stop = Cut{78};
    c.players[0].count.reset();
    // A canonical prefix of hidden burns isolates the 79-card boundary.
    c.burns = 233;
    std::vector<int> faces;
    for (int i = 0; i < 233; ++i) faces.push_back(i % 52);
    faces.insert(faces.end(), {3,36,48,32});
    auto cut = Shoe::scripted(6, faces);
    auto r = TablePlan(c).run(cut, trace);
    check(cut.remaining() == 75 && r.rounds == 1 && !r.trace[0].proposals[0].prebet,
          "start at 79 and finish across cut");
    c.burns = 230;
    faces.resize(230);
    faces.insert(faces.end(), {3,36,48,32});
    auto exact = Shoe::scripted(6, faces);
    check(TablePlan(c).run(exact).rounds == 1 && exact.remaining() == 78, "stop at 78");
}

void invalid_inputs() {
    TableConfig c;
    c.players[0].participation.initially_playing = false;
    c.players[0].participation.bands = {{0,312,false}};
    auto empty = script({8,6,9,5,6});
    rejects<std::runtime_error>([&] { TablePlan(c).run(empty); });
    check(!empty.dealt(), "empty opening cannot consume cards");
    Stream failed(42, 54), original(42, 54);
    rejects<std::runtime_error>([&] { TablePlan(c).run(failed); });
    check(failed.next() == original.next(), "failed shoe advanced the batch stream");
    c.players[0].participation.bands = {{0,311}};
    rejects<std::invalid_argument>([&] { TablePlan plan(c); });
    c.players[0].participation.bands = {{0,312,true,false,false,true}};
    rejects<std::invalid_argument>([&] { TablePlan plan(c); });
    c.players[0].participation.bands = {{0,312,at_least(1)}};
    c.players[0].count.reset();
    rejects<std::invalid_argument>([&] { TablePlan plan(c); });
    c = TableConfig{};
    c.seats.push_back({1,{0,1}});
    rejects<std::invalid_argument>([&] { TablePlan plan(c); });
    c.seats.pop_back();
    auto short_script = script({8,6,9,5});
    rejects<std::out_of_range>([&] { TablePlan(c).run(short_script); });
    rejects<std::invalid_argument>([&] { TablePlan(c).run(empty, {std::vector<int>{}}); });
}
} // namespace

int main() try {
    transitions();
    search_and_shuffle();
    mixed_outcomes();
    first_exposure();
    independent_observers();
    boundaries();
    invalid_inputs();
    std::cout << "Table and participation checks passed\n";
} catch (const std::exception& e) {
    std::cerr << e.what() << '\n';
    return 1;
}
