#include "aggregation.hpp"

#include <array>
#include <iostream>
#include <map>
#include <set>
#include <stdexcept>

using namespace bj;

namespace {
void check(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

struct Totals {
    std::uint64_t rounds = 0;
    std::int64_t profit = 0, squared = 0;
};

// Integer floor, including negative nonintegral values.
int true_count(int running, int remaining) {
    const int numerator = running * 52;
    return numerator / remaining - (numerator % remaining < 0 ? 1 : 0);
}

void verify() {
    TableConfig config;
    config.decks = 6;
    config.stop = Cut{78};
    config.rules.late_upcards = 0;
    config.rules.early_upcards = 0;
    config.rules.insurance = Insurance::disabled;

    constexpr Batch batch{42, 54, 10, 7, 32};
    Coverage coverage;
    // Group only by count, preserving every possible prebet key.
    coverage.minimum = -312;
    coverage.maximum = 312;
    coverage.depth_width = 312;
    Collector collector(config, {{coverage}, batch.shoes});
    const auto collected = collector.run(batch);

    const TablePlan table(config);
    Stream stream(batch.seed, batch.stream);
    std::map<int, Totals> expected;
    std::uint64_t rounds = 0;
    bool negative_fraction = false, plus_three = false;
    for (std::uint64_t shoe = 0; shoe < batch.shoes; ++shoe) {
        const auto result = table.run(stream, {std::nullopt, true});
        std::array<bool, 312> exposed{};
        int running = 0, dealt = 0;
        for (const auto& round : result.trace) {
            check(round.depth == dealt && dealt < 234, "round starts before cut");
            const int remaining = 312 - dealt;
            const int count = true_count(running, remaining);
            negative_fraction |= running < 0 && (running * 52) % remaining != 0;
            plus_three |= count == 3;
            check(round.active.size() == 1 && round.proposals.at(0).spots == 1,
                  "single active spot");
            const auto& settlement = round.settlement.value();
            check(settlement.spots.size() == 1, "single settlement");
            const auto ticks = settlement.spots[0].net_ticks;
            auto& bucket = expected[count];
            ++bucket.rounds;
            bucket.profit += ticks;
            bucket.squared += ticks * ticks;
            ++rounds;

            // Check the prebet and decision snapshots from public reveals and physical draws.
            const auto check_count = [&](const CountSnapshot& snapshot) {
                const int left = 312 - dealt;
                check(snapshot.running == Rational{running}, "Hi-Lo running count");
                check(snapshot.raw.numerator * left == snapshot.raw.denominator * running * 52,
                      "true count based on cards dealt");
                check(snapshot.rounded == true_count(running, left), "floored true count");
            };
            check_count(round.proposals.at(0).prebet.value());
            size_t decision = 0;
            for (const auto& event : settlement.events) {
                if (event.kind == EventKind::draw) {
                    check(event.source_id == dealt++, "contiguous draws");
                } else if (event.kind == EventKind::reveal) {
                    check(event.source_id >= 0 && event.source_id < dealt &&
                          !exposed.at(event.source_id), "unique public reveal");
                    exposed[event.source_id] = true;
                    check(event.face >= 0 && event.face < 52, "public face");
                    const int rank = event.face / 4 + 1;
                    running += rank == 1 || rank >= 10 ? -1 : rank <= 6 ? 1 : 0;
                } else if (event.kind == EventKind::decision) {
                    const auto& actual = round.decisions.at(decision++);
                    check_count(actual.count.value());
                    check(actual.decision.seat == event.seat && actual.action == event.action &&
                          (event.legal & static_cast<int>(event.action)), "decision agrees with execution");
                }
            }
            check(decision == round.decisions.size(), "decision trace length");
        }
        check(result.end == ShoeEnd::cut && dealt >= 234, "cut reached");
    }
    check(negative_fraction && plus_three, "exercise negative floor and +3");
    check(rounds == collected.dealer_rounds, "dealer round total");
    const auto& player = collected.players[0];
    check(player.rows.size() == expected.size(), "count bucket cardinality");
    std::set<int> seen;
    for (size_t i = 0; i < player.rows.size(); ++i) {
        const auto& row = player.rows[i];
        check(row.key.activity == 1 && row.key.depth == 0 && row.key.count.has_value(),
              "single spot count key");
        check(seen.insert(*row.key.count).second, "duplicate count key");
        const auto found = expected.find(*row.key.count);
        check(found != expected.end(), "unexpected count key");
        const auto& totals = found->second;
        check(row.rounds == totals.rounds && row.original_hands == totals.rounds,
              "count frequency");
        check(player.moments.at(0).at(i) == widen(totals.profit), "count profit");
        check(player.moments.at(2).at(i) == widen(totals.squared), "count squared profit");
    }
    std::cout << "Verified " << rounds << " rounds across " << expected.size()
              << " true-count buckets in " << batch.shoes << " shoes\n";
}
} // namespace

int main() try {
    verify();
} catch (const std::exception& error) {
    std::cerr << error.what() << '\n';
    return 1;
}
