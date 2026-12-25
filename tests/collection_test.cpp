#include "aggregation.hpp"
#include "histogram.hpp"

#include <iostream>
#include <stdexcept>

using namespace bj;

namespace {
void check(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

template<class E, class F> void rejects(F operation) {
    try { operation(); }
    catch (const E&) { return; }
    throw std::runtime_error("expected collector rejection");
}

const Batch one{42,54,10,7,1};
const std::vector<int> loss17{36,37,24,28};
const std::vector<int> win19{36,37,32,28};

void widths() {
    TableConfig table;
    table.stop = FixedRounds{1};
    table.rules.natural_num = 1;
    table.rules.natural_den = UINT32_MAX;
    CollectionPlan plan{{Coverage{}}, 1};
    Collector collector(table, plan);
    check(collector.info()[0].widths == std::vector<int>{64,64,128,128,128}, "selected widths");
    auto batch = collector.scripted(one, {loss17});
    check(batch.scripted && !collector.run(one).scripted, "distinguish scripts from seeded samples");
    const auto& columns = batch.players[0].moments;
    // The odd payout denominator gives scale 2(2^32-1). Its square is 2^66-2^35+4.
    check(batch.scale == 8589934590LL && columns[0].at(0) == widen(-batch.scale), "tick scale");
    check(columns[2].at(0) == Wide{UINT64_MAX - (1ull << 35) + 5, 3}, "widen before squaring");
    check(columns[4].at(0) == widen(0), "one spot omitted Y factor");
    plan.players[0].flags = higher;
    rejects<std::overflow_error>([&] { Collector bad(table, plan); });
    plan.players[0].flags = 0;
    plan.max_shoes = UINT64_MAX;
    rejects<std::overflow_error>([&] { Collector bad(table, plan); });
}

void budgets() {
    TableConfig table;
    table.stop = FixedRounds{1};
    CollectionPlan plan{{Coverage{}}, 2};
    auto& c = plan.players.front();
    c.flags = distribution;
    c.depth_width = 52;
    const size_t dense = Collector(table, plan).bytes();
    plan.budget_bytes = dense - 1;
    rejects<std::length_error>([&] { Collector bad(table, plan); });
    plan.budget_bytes = dense + Histogram::minimum_budget_bytes();
    Collector small(table, plan);
    auto two = one;
    two.shoes = 2;
    rejects<std::length_error>([&] { small.scripted(two, {win19,loss17}); });
    auto recovered = small.scripted(two, {win19,win19});
    const auto& p = recovered.players.at(0);
    check(small.bytes() == plan.budget_bytes && p.rows.size() == 1 &&
          p.rows[0].rounds == 2 && p.moments[0].at(0) == widen(4) &&
          p.histogram.size() == 1 && p.histogram[0].frequency == 2, "reuse after budget failure");
    rejects<std::out_of_range>([&] { small.scripted(two, {win19,{0}}); });
    check(small.scripted(one, {loss17}).players[0].moments[0].at(0) == widen(-2),
          "partial failed batch must not survive reset");
}

void coverage() {
    TableConfig table;
    table.stop = FixedRounds{1};
    table.players[0].count->offset = {-1,4};
    Coverage c;
    c.signal = CountSignal::running;
    c.steps = 2;
    c.flags = distribution;
    c.histogram_count_width = 4;
    auto sample = [&](Coverage spec) {
        return Collector(table, {{spec}, 1}).scripted(one, {win19}).players[0];
    };
    auto fractional = sample(c);
    check(fractional.rows[0].key.count == -1 && fractional.histogram[0].key.count == -4,
          "negative half-step key and coarser grouping");
    c.rounding = CountRounding::truncate;
    check(sample(c).rows[0].key.count == 0, "distinguish measured zero");
    table.players[0].count->offset = {1000};
    check(sample(c).rows[0].key.count == c.maximum, "declared upper tail");
    table.players[0].count->offset = {-1000};
    check(sample(c).rows[0].key.count == c.minimum, "declared lower tail");
    table.players[0].count.reset();
    check(!Collector(table, {}).scripted(one, {win19}).players[0].rows[0].key.count,
          "unconditioned default for a non-counter");
    rejects<std::invalid_argument>([&] { sample(c); });
    table.players[0].count = CountDefinition::hi_lo();
    c.histogram_count_width = 0;
    rejects<std::invalid_argument>([&] { sample(c); });
    c = Coverage{};
    c.flags = 16;
    rejects<std::invalid_argument>([&] { sample(c); });
    c = Coverage{};
    c.minimum = INT32_MIN;
    c.maximum = INT32_MAX;
    rejects<std::length_error>([&] { sample(c); });
    rejects<std::invalid_argument>([&] { Collector bad(table, {{Coverage{},Coverage{}}}); });
    Collector collector(table, {{},1});
    rejects<std::invalid_argument>([&] { collector.run({42,54,10,7,2}); });
    rejects<std::invalid_argument>([&] { collector.scripted(one, {}); });
}
} // namespace

int main() try {
    widths();
    budgets();
    coverage();
} catch (const std::exception& error) {
    std::cerr << error.what() << '\n';
    return 1;
}
