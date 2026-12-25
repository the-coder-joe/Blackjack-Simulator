#include "table.hpp"

#include <array>
#include <cmath>
#include <iostream>
#include <stdexcept>

using namespace bj;

namespace {
void check(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

void check_count(const CountSnapshot& snapshot, int running, int dealt) {
    const auto raw = snapshot.raw;
    check(snapshot.running == Rational{running}, "Hi-Lo running count");
    check(raw.numerator * (312 - dealt) == raw.denominator * running * 52,
          "true count based on cards dealt");
    check(snapshot.rounded == std::floor(running * 52.0 / (312 - dealt)), "floored true count");
}

// Recompute the count solely from public events, without the strategy's tag table.
void audit(const ShoeResult& result) {
    std::array<bool, 312> revealed{};
    int running = 0, dealt = 0;
    for (const auto& round : result.trace) {
        check(round.depth == dealt && dealt < 234, "pre-round cut");
        for (auto& proposal : round.proposals) check_count(proposal.prebet.value(), running, dealt);
        size_t decision = 0;
        for (const auto& e : round.settlement.value().events) {
            if (e.kind == EventKind::draw) {
                check(e.source_id == dealt++, "contiguous shoe positions");
            } else if (e.kind == EventKind::reveal) {
                check(e.source_id >= 0 && e.source_id < dealt && !revealed.at(e.source_id),
                      "first exposure only");
                revealed[e.source_id] = true;
                check(e.face >= 0 && e.face < 52, "visible face");
                const int rank = 1 + e.face / 4;
                running += rank == 1 || rank >= 10 ? -1 : rank <= 6 ? 1 : 0;
            } else if (e.kind == EventKind::decision) {
                auto& actual = round.decisions.at(decision++);
                check_count(actual.count.value(), running, dealt);
                check(actual.decision.seat == e.seat && actual.action == e.action &&
                      (e.legal & static_cast<int>(e.action)), "decision agrees with execution");
            }
        }
        check(decision == round.decisions.size(), "decision trace length");
    }
    check(dealt >= 234 && result.end == ShoeEnd::cut, "finish the crossing round");
}

void same_sample(const ShoeResult& a, const ShoeResult& b) {
    check(a.rounds == b.rounds && a.trace.size() == b.trace.size(), "replay length");
    for (size_t r = 0; r < a.trace.size(); ++r) {
        const auto& x = a.trace[r];
        const auto& y = b.trace[r];
        check(x.depth == y.depth && x.active == y.active, "same seats");
        auto& left = x.settlement.value().events;
        auto& right = y.settlement.value().events;
        check(left.size() == right.size(), "same event count");
        for (size_t i = 0; i < left.size(); ++i) {
            auto& e = left[i];
            auto& f = right[i];
            check(e.kind == f.kind && e.phase == f.phase && e.source_id == f.source_id &&
                  e.face == f.face && e.seat == f.seat && e.hand_index == f.hand_index &&
                  e.legal == f.legal && e.action == f.action && e.ticks == f.ticks,
                  "deal, decisions and ledgers must replay");
        }
    }
}

void worked_shoe(TableConfig config) {
    const TablePlan plan(config);
    Stream a(42, 54), b(42, 54);
    const RunOptions capture{std::nullopt, true};
    const auto first = plan.run(a, capture);
    const auto replay = plan.run(b, capture);
    audit(first);
    same_sample(first, replay);
    check(first.rounds == 42 && first.selected.at(0).split_hands == 2, "six-deck regression");
    check(a.next() == b.next(), "replay stream position");

    // Q,7,4,(5),J: hit hard 14, bust, discard the hidden five unseen.
    // J,A,5,(10): decline insurance, then expose dealer blackjack.
    // 5,J,A,(8): hit soft 16, hit hard 15 after the nine, stand on 17 after the two.
    const auto& t = first.trace;
    check(t.at(0).decisions.at(0).action == Action::hit && !t[0].settlement->dealer_total,
          "first bust");
    check(t.at(1).depth == 5 && t[1].proposals[0].prebet->running == Rational{-1} &&
          t[1].decisions.at(0).action == Action::decline && t[1].settlement->dealer_natural,
          "peek after insurance");
    check(t.at(2).depth == 9 && t[2].proposals[0].prebet->running == Rational{-3} &&
          t[2].decisions.at(0).action == Action::hit &&
          t[2].decisions.at(1).action == Action::hit &&
          t[2].decisions.at(2).action == Action::stand, "soft hand becomes hard");
    check(t.at(3).depth == 15 && t[3].proposals[0].prebet->running == Rational{-3},
          "delayed reveal count");
    std::cout << "Seed 42 stream 54: " << first.rounds << " rounds, "
              << first.selected[0].split_hands << " split hands\n";
}

void scripted_actions(const TableConfig& config) {
    auto shoe = Shoe::scripted(6, {36,37,20,32, 28,20,29,36,8,37,38,30});
    auto one = config;
    one.stop = FixedRounds{2};
    auto result = TablePlan(one).run(shoe, {std::nullopt, true});
    const auto& first = result.trace[0];
    check(first.decisions.at(0).action == Action::surrender &&
          first.settlement->spots.at(0).net_ticks == -1, "hard 16 late surrender");
    const auto& second = result.trace[1];
    check(second.decisions.at(0).action == Action::split &&
          second.decisions.at(1).action == Action::double_down &&
          second.decisions.at(2).action == Action::stand &&
          second.settlement->spots.at(0).net_ticks == 6, "split eights then double against six");
    check(result.selected[0].initial_hands == 2 && result.selected[0].split_hands == 1,
          "one additional hand");
}

void selection(TableConfig config) {
    config.players.emplace_back();
    config.seats = {{0,{0,1}}, {1,{1,1}}, {2,{0,2}}};
    CountPredicate second{CountSignal::rounded, CountComparison::at_least, {3}};
    config.players[0].participation.bands = {{0,312,true,false,false,second}};
    const TablePlan plan(config);
    Stream a(42, 54), b(42, 54), c(42, 54);
    bool saw_second = false;
    for (int i = 0; i < 12; ++i) {
        auto focal = plan.run(a, {std::nullopt, true});
        auto both = plan.run(b, {std::vector<int>{0,1}, true});
        auto other = plan.run(c, {std::vector<int>{1}, false});
        audit(focal);
        same_sample(focal, both);
        check(focal.selected.size() == 1 && both.selected.size() == 2 &&
              other.selected.at(0).player == 1 && other.trace.empty() &&
              other.rounds == both.rounds && other.selected[0].split_hands == both.selected[1].split_hands,
              "only requested coverage");
        for (const auto& r : focal.trace) {
            const int expected = r.proposals[0].prebet->rounded >= 3 ? 2 : 1;
            check(r.proposals[0].spots == expected, "second spot at +3");
            saw_second |= expected == 2;
        }
    }
    auto next = a.next();
    check(saw_second && b.next() == next && c.next() == next, "selection or trace changed stream");
}
} // namespace

int main() try {
    TableConfig config;
    config.rules.late_upcards = 0x7fe;
    config.rules.insurance = Insurance::all;
    worked_shoe(config);
    scripted_actions(config);
    selection(config);
} catch (const std::exception& e) {
    std::cerr << e.what() << '\n';
    return 1;
}
