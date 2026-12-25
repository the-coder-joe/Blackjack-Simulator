#include "aggregation.hpp"

#include <algorithm>
#include <array>
#include <chrono>
#include <iostream>
#include <stdexcept>
#include <string_view>

using namespace bj;

namespace {
void measure(std::string_view name, unsigned flags) {
    TableConfig table;
    table.rules.insurance = Insurance::all;
    table.rules.late_upcards = 0x7fe;
    table.seats.push_back({1,{0,2}});
    CountPredicate second{CountSignal::rounded, CountComparison::at_least, {3}};
    table.players[0].participation.bands = {{0,312,true,false,false,second}};
    Coverage coverage;
    coverage.flags = flags;
    coverage.signal = CountSignal::raw;
    coverage.steps = 2;
    constexpr Batch batch{42,54,0,0,500};
    Collector worker(table, {{coverage},batch.shoes});
    const auto& info = worker.info().front();

    // Warm up the page pool. Measure clearing the previous batch separately.
    const auto reference = worker.run(batch);
    const auto& expected = reference.players.front();
    std::array<double,5> seconds{};
    std::array<double,5> clear_us{};
    for (size_t trial = 0; trial < seconds.size(); ++trial) {
        const auto begin = std::chrono::steady_clock::now();
        worker.reset();
        const auto cleared = std::chrono::steady_clock::now();
        clear_us[trial] = std::chrono::duration<double,std::micro>(cleared - begin).count();
        const auto result = worker.run(batch);
        seconds[trial] = std::chrono::duration<double>(std::chrono::steady_clock::now() - begin).count();
        const auto& actual = result.players.front();
        if (result.dealer_rounds != reference.dealer_rounds || actual.rows != expected.rows ||
            actual.histogram != expected.histogram || actual.sign_counts != expected.sign_counts ||
            actual.action_counts != expected.action_counts)
            throw std::runtime_error("inconsistent repeated collection");
        for (size_t i = 0; i < expected.moments.size(); ++i)
            if (actual.moments[i].sums != expected.moments[i].sums)
                throw std::runtime_error("inconsistent repeated moments");
    }
    std::sort(seconds.begin(), seconds.end());
    std::sort(clear_us.begin(), clear_us.end());
    std::cout << name << ": " << reference.dealer_rounds << " rounds, "
              << expected.rows.size() << "/" << info.slots << " occupied, "
              << expected.histogram.size() << " joint rows, "
              << info.bytes << " dense bytes, " << worker.bytes() - info.bytes << " sparse bytes, "
              << clear_us[2] << " us reset, "
              << static_cast<std::uint64_t>(reference.dealer_rounds / seconds[2])
              << " rounds/s (median of 5 batches)\n";
}
} // namespace

int main() {
    measure("Standard", 0);
    measure("Extended", higher | signs | actions);
    measure("Distribution", distribution);
}
