#include "aggregation.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <iostream>
#include <map>
#include <stdexcept>
#include <string>
#include <string_view>
#include <tuple>
#include <utility>

namespace {
using namespace bj;
using Integer = std::int64_t;
using Counter = std::uint64_t;
using JointKey = std::tuple<Bucket, Integer, Integer>;
using Powers = std::array<Integer, 4>;

constexpr std::array exponents{
    std::pair{1, 0}, std::pair{0, 1}, std::pair{2, 0}, std::pair{0, 2}, std::pair{1, 1},
    std::pair{3, 0}, std::pair{2, 1}, std::pair{1, 2}, std::pair{0, 3},
    std::pair{4, 0}, std::pair{3, 1}, std::pair{2, 2}, std::pair{1, 3}, std::pair{0, 4}
};

void check(bool condition, std::string_view message) {
    if (!condition) throw std::runtime_error(std::string(message));
}

Integer power(Integer value, int exponent) {
    Integer product = 1;
    for (int i = 0; i < exponent; ++i) product *= value;
    return product;
}

TableConfig test_table() {
    TableConfig table;
    table.stop = FixedRounds{4};
    table.rules.insurance = Insurance::all;
    table.rules.late_upcards = 1u << 1;
    table.rules.natural_num = 6;
    table.rules.natural_den = 5;
    table.players.resize(3);
    table.seats = {{0, {0, 1}}, {1, {1, 1}}, {3, {0, 2}}, {5, {2, 1}}};

    auto& focal = table.players[0];
    focal.participation.bands = {{0, 312, true, false, false,
        CountPredicate{CountSignal::running, CountComparison::at_least, {3}}}};
    for (auto& entry : focal.strategy.entries) {
        if (entry.phase == Phase::insurance) entry.actions = {Action::accept};
    }

    table.players[1].count.reset();
    auto& watching = table.players[2];
    watching.count->offset = {-1, 2};
    watching.participation.initially_playing = false;
    watching.participation.search_rounds = 6;
    watching.participation.bands = {{0, 15, false}, {15, 312, false, false, true}};
    return table;
}

CollectionPlan test_coverage() {
    CollectionPlan plan;
    plan.max_shoes = 2;
    // Coverage order and seat order deliberately differ.
    plan.players = {
        {.player = 2, .flags = higher | signs, .signal = CountSignal::raw,
         .steps = 2, .minimum = -2, .maximum = 2, .depth_width = 13},
        {.player = 0, .flags = higher | signs | actions | distribution, .signal = CountSignal::running,
         .steps = 2, .minimum = -4, .maximum = 8, .depth_width = 13},
        {.player = 1, .flags = actions | distribution, .signal = std::nullopt,
         .depth_width = 13, .histogram_depth_factor = 2}
    };
    return plan;
}

std::vector<int> faces_from_ranks(std::initializer_list<int> ranks) {
    std::array<int, 14> copies{};
    std::vector<int> faces;
    for (int rank : ranks) faces.push_back(4 * (rank - 1) + copies.at(rank)++ % 4);
    return faces;
}

std::vector<int> scripted_shoe(bool reverse_spots) {
    return faces_from_ranks({
        8, 8, 6, 9, 5, 5, 7,                                  // running count reaches +3
        10, 9, 10, 10, reverse_spots ? 8 : 10, 9, reverse_spots ? 10 : 8, 9,
        8, 10, 6, 8, 9, 10, 3, 10, 10, 8,                     // split and winning double
        10, 8, 1, 6, 5, 9, 8                                    // insurance, surrender and hit
    });
}

struct Observation {
    int player;
    Bucket key;
    Counter rounds = 1, hands = 0, splits = 0;
    Integer x = 0, y = 0;
    Actions decisions{};
};

struct TraceSample {
    Counter dealer_rounds = 0;
    std::vector<Observation> observations;
};

std::optional<int> count_key(const Coverage& coverage, const Opening& opening) {
    if (!coverage.signal || !opening.prebet) return std::nullopt;
    const auto& prebet = *opening.prebet;
    const auto count = *coverage.signal == CountSignal::running ? prebet.running : prebet.raw;
    check(coverage.rounding == CountRounding::floor, "Oracle fixture uses floor quantization");
    const Integer scaled = count.numerator * coverage.steps;
    const Integer floored = (scaled - (scaled < 0 ? count.denominator - 1 : 0)) / count.denominator;
    return static_cast<int>(std::clamp<Integer>(floored, coverage.minimum, coverage.maximum));
}

void observe_action(Observation& observation, const RoundEvent& event) {
    if (event.kind != EventKind::decision || event.seat.player != observation.player) return;
    switch (event.action) {
    case Action::hit: ++observation.decisions[0]; break;
    case Action::stand: ++observation.decisions[1]; break;
    case Action::double_down: ++observation.decisions[2]; break;
    case Action::split: ++observation.decisions[3]; break;
    case Action::surrender: ++observation.decisions[4]; break;
    case Action::accept:
        ++observation.decisions[event.phase == Phase::insurance ? 5 : 4];
        break;
    case Action::decline: break;
    }
}

void record_shoe(TraceSample& sample, const ShoeResult& shoe, const CollectionPlan& plan) {
    for (const auto& trace : shoe.trace) {
        if (!trace.settlement) continue;
        ++sample.dealer_rounds;
        for (const auto& coverage : plan.players) {
            const auto& opening = trace.proposals.at(coverage.player);
            Observation round{coverage.player, {3, std::nullopt, 0}};
            if (opening.after != Mode::away) {
                round.key = {opening.spots, count_key(coverage, opening),
                             trace.depth / coverage.depth_width * coverage.depth_width};
            }
            for (const auto& spot : trace.settlement->spots) {
                if (spot.seat.player != coverage.player) continue;
                ++round.hands;
                round.splits += spot.hands.size() - 1;
            }
            // Replay the ledger components independently of the collector's spot totals.
            for (const auto& event : trace.settlement->events) {
                if (event.seat.player == coverage.player && event.kind == EventKind::net_component) {
                    auto& ticks = event.seat.slot == 1 ? round.x : round.y;
                    ticks += event.ticks;
                }
                observe_action(round, event);
            }
            sample.observations.push_back(round);
        }
    }
    // Residual time has no round settlement or corresponding dealer cycle.
    for (const auto& activity : shoe.selected) {
        if (activity.residual > 0) {
            sample.observations.push_back({activity.player, {4, std::nullopt, 0},
                                           static_cast<Counter>(activity.residual)});
        }
    }
}

TraceSample replay(const TablePlan& table, const CollectionPlan& plan, const Batch& batch,
                   const std::vector<std::vector<int>>& scripts = {}) {
    TraceSample sample;
    const RunOptions options{std::vector<int>{0, 1, 2}, true};
    Stream stream(batch.seed, batch.stream);
    for (Counter i = 0; i < batch.shoes; ++i) {
        if (scripts.empty()) {
            record_shoe(sample, table.run(stream, options), plan);
        } else {
            auto shoe = Shoe::scripted(6, scripts.at(i));
            record_shoe(sample, table.run(shoe, options), plan);
        }
    }
    return sample;
}

struct ExpectedRow {
    Counter rounds = 0, originals = 0, splits = 0;
    std::array<Integer, exponents.size()> moments{};
    Signs signs{};
    Actions decisions{};
};

struct ExpectedPlayer {
    std::map<Bucket, ExpectedRow> rows;
    std::map<JointKey, Counter> histogram;
};

ExpectedPlayer summarize(const TraceSample& trace, const Coverage& coverage) {
    ExpectedPlayer expected;
    for (const auto& round : trace.observations) {
        if (round.player != coverage.player) continue;
        auto& row = expected.rows[round.key];
        row.rounds += round.rounds;
        row.originals += round.hands;
        row.splits += round.splits;
        for (std::size_t i = 0; i < exponents.size(); ++i) {
            const auto [a, b] = exponents[i];
            row.moments[i] += power(round.x, a) * power(round.y, b);
        }
        if (round.hands != 0) {
            const Integer net = round.x + round.y;
            ++row.signs[net < 0 ? 0 : net > 0 ? 2 : 1];
            for (std::size_t i = 0; i < round.decisions.size(); ++i) row.decisions[i] += round.decisions[i];
            auto key = round.key;
            const int histogram_depth = coverage.depth_width * coverage.histogram_depth_factor;
            key.depth = key.depth / histogram_depth * histogram_depth;
            if (key.count) {
                const int offset = *key.count - coverage.minimum;
                key.count = *key.count - offset % coverage.histogram_count_width;
            }
            ++expected.histogram[{key, round.x, round.y}];
        }
    }
    return expected;
}

const PlayerRows& player_rows(const BatchResult& actual, int player) {
    const auto found = std::ranges::find_if(actual.players, [player](const PlayerRows& rows) {
        return rows.coverage.player == player;
    });
    check(found != actual.players.end(), "Missing selected player");
    return *found;
}

auto coverage_fields(const Coverage& coverage) {
    return std::tie(coverage.player, coverage.flags, coverage.signal, coverage.steps, coverage.rounding,
                    coverage.minimum, coverage.maximum, coverage.depth_width,
                    coverage.histogram_count_width, coverage.histogram_depth_factor);
}

void verify_player(const PlayerRows& actual, const ExpectedPlayer& expected, const Coverage& coverage) {
    check(coverage_fields(actual.coverage) == coverage_fields(coverage), "Frozen player coverage changed");
    check(actual.rows.size() == expected.rows.size(), "Occupied base row count differs from trace");
    check(actual.moments.size() == ((coverage.flags & higher) ? exponents.size() : 5),
          "Enabled moment schema differs from coverage");
    for (std::size_t column = 0; column < actual.moments.size(); ++column) {
        const auto& moment = actual.moments[column];
        check(std::pair{moment.a, moment.b} == exponents[column], "Incorrect moment descriptor order or exponent");
        const auto* sums = std::get_if<std::vector<Integer>>(&moment.sums);
        check(moment.width == 64 && sums && sums->size() == actual.rows.size(),
              "Small fixtures require row-aligned signed 64-bit moments");
    }
    check(actual.sign_counts.size() == ((coverage.flags & signs) ? actual.rows.size() : 0),
          "Sign buffer differs from requested coverage");
    check(actual.action_counts.size() == ((coverage.flags & actions) ? actual.rows.size() : 0),
          "Action buffer differs from requested coverage");
    std::size_t i = 0;
    for (const auto& [key, row] : expected.rows) {
        check(actual.rows[i] == BaseRow{key, row.rounds, row.originals, row.splits},
              "Base key, observation count or hand counters differ from trace");
        for (std::size_t m = 0; m < actual.moments.size(); ++m) {
            const auto value = row.moments[m];
            check(actual.moments[m].at(i) == Wide{static_cast<Counter>(value), value < 0 ? -1 : 0},
                  "Exact moment differs from a direct sum of trace returns");
        }
        if (coverage.flags & signs) check(actual.sign_counts[i] == row.signs, "Signs differ from trace");
        if (coverage.flags & actions) check(actual.action_counts[i] == row.decisions, "Actions differ from trace");
        ++i;
    }
    check(actual.histogram.size() == ((coverage.flags & distribution) ? expected.histogram.size() : 0),
          "Histogram has wrong occupied pair count or appeared without coverage");
    if (coverage.flags & distribution) {
        i = 0;
        for (const auto& [joint, frequency] : expected.histogram) {
            const auto& [key, x, y] = joint;
            check(actual.histogram[i++] == JointRow{key, x, y, frequency},
                  "Joint histogram key, pair or multiplicity differs from trace");
        }
    }
}

void verify_result(const BatchResult& actual, const TraceSample& trace, const CollectionPlan& plan, const Batch& batch) {
    check(actual.identity == batch, "Group, batch, stream or shoe identity changed");
    check(actual.scale == 10, "6:5 payout requires ten settlement ticks per unit");
    check(actual.dealer_rounds == trace.dealer_rounds, "Dealer rounds must be counted once per table");
    check(actual.players.size() == plan.players.size(), "Collector returned a different player selection");
    for (const auto& coverage : plan.players) {
        verify_player(player_rows(actual, coverage.player), summarize(trace, coverage), coverage);
    }
}

std::pair<Integer, Integer> bets(const Bucket& key, Integer high) {
    if (key.activity != 1 && key.activity != 2) return {0, 0};
    return {key.count == 6 ? high : 15, key.activity == 2 ? 50 : 0};
}

struct Priced {
    Powers moments{};
    std::map<Integer, Counter> distribution;
    bool operator==(const Priced&) const = default;
};

Priced price_individual_rounds(const TraceSample& trace, Integer high) {
    Priced priced;
    for (const auto& round : trace.observations) {
        if (round.player != 0 || round.hands == 0) continue;
        const auto [a, b] = bets(round.key, high);
        const auto profit = a * round.x + b * round.y;
        ++priced.distribution[profit];
        for (std::size_t i = 0; i < priced.moments.size(); ++i) {
            priced.moments[i] += power(profit, static_cast<int>(i) + 1);
        }
    }
    return priced;
}

Priced price_collected(const PlayerRows& player, Integer high) {
    constexpr std::array binomial{
        std::array{1, 1, 0, 0, 0}, std::array{1, 2, 1, 0, 0},
        std::array{1, 3, 3, 1, 0}, std::array{1, 4, 6, 4, 1}
    };
    Priced priced;
    for (std::size_t row = 0; row < player.rows.size(); ++row) {
        const auto [a, b] = bets(player.rows[row].key, high);
        for (const auto& term : player.moments) {
            const auto degree_index = term.a + term.b - 1;
            priced.moments[degree_index] += binomial[degree_index][term.b]
                * power(a, term.a) * power(b, term.b) * narrow(term.at(row));
        }
    }
    for (const auto& entry : player.histogram) {
        const auto [a, b] = bets(entry.key, high);
        priced.distribution[a * entry.x + b * entry.y] += entry.frequency;
    }
    return priced;
}

void verify_prices(const BatchResult& result, const TraceSample& trace, Integer expected_delta) {
    // Divide by the settlement scale only at presentation. These sums retain the tick denominators.
    const auto& player = player_rows(result, 0);
    const auto original = price_collected(player, 50);
    const auto reweighted = price_collected(player, 75);
    check(original == price_individual_rounds(trace, 50), "Original ramp disagrees with independent replay");
    check(reweighted == price_individual_rounds(trace, 75), "Repriced ramp disagrees with independent replay");
    check(reweighted.moments[0] - original.moments[0] == expected_delta * result.scale,
          "The +3 wager edit did not change profit by the scripted amount");
    check(original.distribution.at(0) == 2 && !reweighted.distribution.contains(0),
          "Unequal X and Y wagers must reclassify offsetting returns");
}

void check_script(const TraceSample& trace) {
    constexpr std::array<Counter, 5> expected_activity{4, 6, 2, 4, 8};
    std::array<Counter, 5> activity{};
    Actions focal_actions{};
    Counter focal_split_hands = 0;
    Counter counted_zero = 0;
    Counter negative_tail = 0;
    Counter absent_count = 0;
    Counter floored_negative_count = 0;
    for (const auto& observation : trace.observations) {
        if (observation.player == 0 || observation.player == 2) activity[observation.key.activity] += observation.rounds;
        if (observation.player == 0) {
            focal_split_hands += observation.splits;
            for (std::size_t i = 0; i < focal_actions.size(); ++i) focal_actions[i] += observation.decisions[i];
            if (observation.key.count == 0) ++counted_zero;
            if (observation.key.count == -4) ++negative_tail;
        }
        if (observation.player == 1 && !observation.key.count) ++absent_count;
        if (observation.player == 2 && observation.key.count == -1) ++floored_negative_count;
    }
    // The scripted hit is taken by the non-counting player, so check it separately.
    const auto has_hit = std::ranges::any_of(trace.observations, [](const Observation& round) {
        return round.player == 1 && round.decisions[0] > 0;
    });
    check(activity == expected_activity && focal_split_hands == 2, "Fixture lost a participation or split case");
    check(counted_zero == 2 && absent_count == 8 && floored_negative_count == 2 && negative_tail == 2,
          "Fixture lost missing-count, measured zero, fractional floor or count-tail coverage");
    check(has_hit && std::all_of(focal_actions.begin() + 1, focal_actions.end(), [](Counter count) { return count > 0; }),
          "Fixture lost an executed action family");
}

void collector_matches_trace() {
    const auto table = test_table();
    const auto coverage = test_coverage();
    auto standard = coverage;
    for (auto& player : standard.players) {
        player.flags = 0;
        player.histogram_depth_factor = 1;
    }
    auto focal_only = standard;
    focal_only.players = {standard.players[1]};
    auto coarse = focal_only;
    coarse.players.front().flags = distribution;
    coarse.players.front().histogram_count_width = 3;
    coarse.players.front().histogram_depth_factor = 2;
    const TablePlan direct(table);
    Collector full(table, coverage);
    Collector base(table, standard);
    Collector focal(table, focal_only);
    Collector coarse_histogram(table, coarse);
    Collector second_worker(table, coverage);

    const Batch first{42, 54, 111, 1001, 2};
    const Batch second{42, 55, 222, 1002, 2};
    const Batch seeded{42, 56, 333, 1003, 2};
    const std::vector first_shoes(2, scripted_shoe(false));
    const std::vector second_shoes(2, scripted_shoe(true));

    const auto first_trace = replay(direct, coverage, first, first_shoes);
    check_script(first_trace);
    const auto first_collected = full.scripted(first, first_shoes);
    verify_result(first_collected, first_trace, coverage, first);
    verify_result(base.scripted(first, first_shoes), first_trace, standard, first);
    verify_prices(first_collected, first_trace, 50);

    const auto seeded_trace = replay(direct, coverage, seeded);
    verify_result(full.run(seeded), seeded_trace, coverage, seeded);
    verify_result(base.run(seeded), seeded_trace, standard, seeded);
    verify_result(focal.run(seeded), seeded_trace, focal_only, seeded);
    verify_result(coarse_histogram.run(seeded), seeded_trace, coarse, seeded);
    verify_result(second_worker.run(seeded), seeded_trace, coverage, seeded);

    const auto second_trace = replay(direct, coverage, second, second_shoes);
    const auto second_collected = full.scripted(second, second_shoes);
    verify_result(second_collected, second_trace, coverage, second);
    verify_prices(second_collected, second_trace, -50);

    verify_result(full.scripted(first, first_shoes), first_trace, coverage, first);
}
} // namespace

int main() try {
    collector_matches_trace();
    std::cout << "Collector matches table trace, exact repricing and worker reuse\n";
} catch (const std::exception& error) {
    std::cerr << error.what() << '\n';
    return 1;
}
