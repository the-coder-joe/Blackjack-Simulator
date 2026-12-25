#include "histogram.hpp"

#include <limits>
#include <map>
#include <stdexcept>
#include <tuple>
#include <vector>

namespace {

using bj::Histogram;
using bj::HistogramEntry;

void check(bool condition, const char* message) {
    if (!condition) {
        throw std::runtime_error(message);
    }
}

template<typename Operation>
void expect_budget_error(Operation operation) {
    try {
        operation();
    } catch (const std::length_error&) {
        return;
    }
    throw std::runtime_error("joint histogram silently exceeded its budget");
}

void test_joint_outcomes() {
    const auto min = std::numeric_limits<std::int64_t>::min();
    const auto max = std::numeric_limits<std::int64_t>::max();
    const auto last_bucket = std::numeric_limits<std::uint32_t>::max();
    Histogram histogram(4096);
    histogram.add(last_bucket, max, min);
    histogram.add(last_bucket, min, max);
    histogram.add(9, -1, -1);
    histogram.add(7, 0, 0);
    histogram.add(7, -1, -1);
    histogram.add(7, -2, -1);
    histogram.add(7, -1, -2);
    histogram.add(7, -2, -2);
    histogram.add(7, -1, -1);
    histogram.add(last_bucket, max - 1, min + 1);
    const std::vector<HistogramEntry> expected{
        {7, -2, -2, 1}, {7, -2, -1, 1}, {7, -1, -2, 1},
        {7, -1, -1, 2}, {7, 0, 0, 1},   {9, -1, -1, 1},
        {last_bucket, min, max, 1}, {last_bucket, max - 1, min + 1, 1},
        {last_bucket, max, min, 1},
    };
    check(histogram.entries() == expected, "joint keys or signed tick ordering changed");
}

void test_budget_and_reuse() {
    const auto minimum = Histogram::minimum_budget_bytes();
    Histogram too_small(minimum - 1);
    expect_budget_error([&] { too_small.add(0, 0, 0); });
    check(too_small.bytes() == 0 && too_small.entries().empty(),
          "failed initial add allocated storage or changed entries");
    too_small.reset();

    Histogram histogram(minimum);
    check(histogram.bytes() == 0, "empty histogram allocated pages");
    histogram.add(0, -2, 0);
    histogram.add(0, -1, 1);
    check(histogram.bytes() == minimum, "single page uses more than the advertised minimum budget");
    expect_budget_error([&] { histogram.add(0, 0, 0); });
    expect_budget_error([&] { histogram.add(1, -2, 0); });
    histogram.add(0, -2, 0);
    check(histogram.entries() == std::vector<HistogramEntry>{{0, -2, 0, 2}, {0, -1, 1, 1}},
          "budget failure changed existing entries");

    histogram.reset();
    check(histogram.bytes() == minimum && histogram.entries().empty(),
          "reset must clear outcomes and account for retained storage");
    histogram.add(23, 4, -8);
    check(histogram.bytes() == minimum &&
              histogram.entries() == std::vector<HistogramEntry>{{23, 4, -8, 1}},
          "a reset page must accept new keys within the existing budget");
}

void test_page_index() {
    constexpr std::size_t budget = 1024 * 1024;
    Histogram histogram(budget);
    using Key = std::tuple<std::uint32_t, std::int64_t, std::int64_t>;
    std::map<Key, std::uint64_t> oracle;
    std::vector<Key> observations;
    for (std::int64_t i = 0; i < 17000; ++i) {
        const Key key{static_cast<std::uint32_t>(i % 11), i % 97 - 48, i % 13 - 7};
        observations.push_back(key);
        ++oracle[key];
    }
    std::vector<HistogramEntry> expected;
    for (const auto& [key, frequency] : oracle) {
        const auto& [bucket, x, y] = key;
        expected.push_back({bucket, x, y, frequency});
    }
    for (const auto& [bucket, x, y] : observations) {
        histogram.add(bucket, x, y);
    }
    check(histogram.entries() == expected, "growth lost outcomes or altered frequencies");
    const auto retained = histogram.bytes();
    check(retained <= budget, "index growth exceeded the budget");

    histogram.reset();
    for (std::uint32_t bucket = 50; bucket < 70; ++bucket) {
        histogram.add(bucket, -1, -1);
    }
    check(histogram.entries().size() == 20 && histogram.bytes() == retained,
          "partially reused pages leaked old data or grew retained storage");
    histogram.reset();
    for (auto it = observations.rbegin(); it != observations.rend(); ++it) {
        const auto& [bucket, x, y] = *it;
        histogram.add(bucket, x, y);
    }
    check(histogram.entries() == expected && histogram.bytes() == retained,
          "refill at full previous occupancy differs from the fresh histogram");

    Histogram bounded(3 * Histogram::minimum_budget_bytes());
    for (std::uint32_t bucket = 0; bucket < 3; ++bucket) {
        bounded.add(bucket, 0, 0);
    }
    const auto three_pages = bounded.bytes();
    expect_budget_error([&] { bounded.add(3, 0, 0); });
    check(bounded.entries().size() == 3 && bounded.bytes() == three_pages,
          "failed index growth changed the histogram");
}

} // namespace

int main() {
    test_joint_outcomes();
    test_budget_and_reuse();
    test_page_index();
}
