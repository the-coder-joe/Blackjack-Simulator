// MSVC x64: cl /O2 /EHsc /std:c++20 accumulation.cpp
#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <random>
#include <type_traits>
#include <unordered_map>
#include <utility>
#include <vector>

constexpr uint32_t depths = 234, counts = 81, activities = 3;
constexpr uint32_t bucketCount = depths * counts * activities;
constexpr uint32_t pageSize = 64;
constexpr uint32_t pageCount = (bucketCount + pageSize - 1) / pageSize;
constexpr std::size_t sampleSize = 240'000, trials = 7;

struct Update {
    uint32_t key;
    int32_t x, y; // Half-unit ticks.
    uint32_t splits;
};

struct Moments {
    uint64_t n{}, hands{}, splits{};
    int64_t x{}, y{}, xx{}, yy{}, xy{};

    void add(Update update) {
        const int64_t a = update.x, b = update.y;
        ++n;
        hands += update.key % activities; // Watched, one spot, two spots.
        splits += update.splits;
        x += a;
        y += b;
        xx += a * a;
        yy += b * b;
        xy += a * b;
    }

    bool operator==(const Moments&) const = default;
};

struct Row {
    uint32_t key;
    Moments moments;
    bool operator==(const Row&) const = default;
};

template<class T>
std::size_t bytes(const std::vector<T>& vector) {
    return vector.capacity() * sizeof(T);
}

struct FullScan {
    static constexpr const char* name = "Dense scan";
    std::vector<Moments> buckets = std::vector<Moments>(bucketCount);

    void add(Update update) { buckets[update.key].add(update); }
    void drain(std::vector<Row>& out) {
        for (uint32_t key = 0; key < bucketCount; ++key)
            if (buckets[key].n) out.push_back({key, buckets[key]});
        std::fill(buckets.begin(), buckets.end(), Moments{});
    }
    std::size_t payload() const { return bytes(buckets); }
};

struct Touched {
    static constexpr const char* name = "Dense touched";
    std::vector<Moments> buckets = std::vector<Moments>(bucketCount);
    std::vector<uint32_t> touched;

    void add(Update update) {
        auto& bucket = buckets[update.key];
        if (!bucket.n) touched.push_back(update.key);
        bucket.add(update);
    }
    void drain(std::vector<Row>& out) {
        std::sort(touched.begin(), touched.end());
        for (auto key : touched) {
            out.push_back({key, buckets[key]});
            buckets[key] = {};
        }
        touched.clear();
    }
    std::size_t payload() const { return bytes(buckets) + bytes(touched); }
};

struct Directory {
    static constexpr const char* name = "Directory + rows";
    std::vector<uint32_t> directory = std::vector<uint32_t>(bucketCount);
    std::vector<Row> rows;

    void add(Update update) {
        auto& index = directory[update.key];
        if (!index) {
            rows.push_back({update.key, {}});
            index = static_cast<uint32_t>(rows.size());
        }
        rows[index - 1].moments.add(update);
    }
    void drain(std::vector<Row>& out) {
        for (const auto& row : rows) {
            out.push_back(row);
            directory[row.key] = 0;
        }
        rows.clear();
    }
    std::size_t payload() const { return bytes(directory) + bytes(rows); }
};

struct Paged {
    static constexpr const char* name = "Paged scan";
    using Page = std::array<Moments, pageSize>;
    std::array<uint32_t, pageCount> directory{};
    std::vector<Page> pages;
    std::vector<uint32_t> activePages;

    void add(Update update) {
        const auto pageNo = update.key / pageSize;
        auto& index = directory[pageNo];
        if (!index) {
            if (activePages.size() == pages.size()) pages.emplace_back();
            activePages.push_back(pageNo);
            index = static_cast<uint32_t>(activePages.size());
        }
        pages[index - 1][update.key % pageSize].add(update);
    }
    void drain(std::vector<Row>& out) {
        std::sort(activePages.begin(), activePages.end());
        for (auto pageNo : activePages) {
            auto& page = pages[directory[pageNo] - 1];
            for (uint32_t slot = 0; slot < pageSize; ++slot)
                if (page[slot].n) out.push_back({pageNo * pageSize + slot, page[slot]});
            page.fill({});
            directory[pageNo] = 0;
        }
        activePages.clear();
    }
    std::size_t payload() const {
        return sizeof(directory) + bytes(pages) + bytes(activePages);
    }
};

struct Hash {
    static constexpr const char* name = "unordered_map";
    std::unordered_map<uint32_t, Moments> rows;
    std::size_t peakSize{};

    void add(Update update) { rows[update.key].add(update); }
    void drain(std::vector<Row>& out) {
        peakSize = std::max(peakSize, rows.size());
        for (const auto& [key, moments] : rows) out.push_back({key, moments});
        rows.clear();
    }
    std::size_t payload() const {
        return peakSize * sizeof(decltype(rows)::value_type);
    }
};

struct Scenario {
    const char* name;
    uint32_t occupied;
    bool banded;
};

std::vector<Update> makeInput(Scenario scenario, uint32_t seed) {
    std::mt19937 rng(seed);
    std::vector<uint32_t> keys;
    for (uint32_t depth = 0; depth < depths; ++depth)
        for (uint32_t count = 0; count < counts; ++count)
            if (!scenario.banded || (count >= 31 && count <= 49))
                for (uint32_t activity = 0; activity < activities; ++activity)
                    keys.push_back((depth * counts + count) * activities + activity);
    std::shuffle(keys.begin(), keys.end(), rng);
    keys.resize(scenario.occupied);

    std::vector<Update> input;
    input.reserve(sampleSize);
    std::uniform_int_distribution<std::size_t> bucket(0, keys.size() - 1);
    std::uniform_int_distribution<int32_t> result(0, 9);
    std::bernoulli_distribution split(0.04);
    constexpr int32_t ticks[] = {-4, -2, -2, -2, -1, 0, 2, 2, 3, 4};
    for (std::size_t i = 0; i < sampleSize; ++i) {
        const auto key = i < keys.size() ? keys[i] : keys[bucket(rng)];
        const auto hands = key % activities;
        input.push_back({key, hands ? ticks[result(rng)] : 0,
                         hands == 2 ? ticks[result(rng)] : 0, hands && split(rng)});
    }
    // Each selected key is guaranteed to occur without front-loading first touches.
    std::shuffle(input.begin(), input.end(), rng);
    return input;
}

std::vector<Row> expectedRows(const std::vector<Update>& input) {
    std::vector<Moments> reference(bucketCount);
    for (const auto& [key, x, y, splits] : input) {
        auto& result = reference[key];
        result.n += 1;
        result.hands += key % activities;
        result.splits += splits;
        result.x += x;
        result.y += y;
        result.xx += int64_t{x} * x;
        result.yy += int64_t{y} * y;
        result.xy += int64_t{x} * y;
    }
    std::vector<Row> out;
    for (uint32_t key = 0; key < bucketCount; ++key)
        if (reference[key].n) out.push_back({key, reference[key]});
    return out;
}

struct Batch {
    std::vector<Update> input;
    std::vector<Row> expected;
};

struct Timing {
    double updateMs, drainMs, totalMs;
};

template<class Collector>
struct Benchmark {
    Collector collector;
    std::array<Timing, trials> timings{};

    void run(const Batch& batch, std::vector<Row>& out, std::size_t trial) {
        using Clock = std::chrono::steady_clock;
        const auto begin = Clock::now();
        for (auto update : batch.input) collector.add(update);
        const auto updated = Clock::now();
        collector.drain(out);
        if constexpr (std::is_same_v<Collector, Directory> || std::is_same_v<Collector, Hash>)
            std::sort(out.begin(), out.end(), [](const Row& a, const Row& b) {
                return a.key < b.key;
            });
        const auto drained = Clock::now();
        if (out != batch.expected) {
            std::fprintf(stderr, "%s produced different rows for trial %zu\n",
                         Collector::name, trial);
            std::exit(EXIT_FAILURE);
        }
        out.clear();
        if (trial == trials) return; // Warmup and initial allocation.
        using Ms = std::chrono::duration<double, std::milli>;
        timings[trial] = {Ms(updated - begin).count(), Ms(drained - updated).count(),
                          Ms(drained - begin).count()};
    }

    void print() const {
        const auto median = [&](double Timing::*field) {
            std::array<double, trials> values{};
            std::transform(timings.begin(), timings.end(), values.begin(),
                           [&](const Timing& timing) { return timing.*field; });
            std::sort(values.begin(), values.end());
            return values[trials / 2];
        };
        std::printf("%-18s %9.3f %9.3f %9.3f %10.1f\n", Collector::name,
                    median(&Timing::updateMs), median(&Timing::drainMs),
                    median(&Timing::totalMs), collector.payload() / 1024.0);
    }
};

template<class... Collectors>
void compare(Scenario scenario, Benchmark<Collectors>... benchmarks) {
    std::vector<Row> output;
    output.reserve(scenario.occupied);
    const auto makeBatch = [&](std::size_t trial) {
        auto input = makeInput(scenario, 78129 + static_cast<uint32_t>(trial));
        auto expected = expectedRows(input);
        return Batch{std::move(input), std::move(expected)};
    };
    const auto warmup = makeBatch(trials);
    (benchmarks.run(warmup, output, trials), ...);
    for (std::size_t trial = 0; trial < trials; ++trial) {
        const auto batch = makeBatch(trial);
        // Rotate method order while giving all methods the same input.
        for (std::size_t i = 0; i < sizeof...(Collectors); ++i) {
            const auto selected = (i + trial) % sizeof...(Collectors);
            std::size_t method = 0;
            ((method++ == selected ? benchmarks.run(batch, output, trial) : void()), ...);
        }
    }
    std::printf("\n%s, %u/%u occupied (%.1f%%)\n", scenario.name, scenario.occupied,
                bucketCount, 100.0 * scenario.occupied / bucketCount);
    std::puts("method             update ms  drain ms  total ms payload KiB");
    (benchmarks.print(), ...);
}

int main() {
    const Scenario scenarios[] = {
        {"Central count band", 570, true},
        {"Wide count spread", 570, false},
        {"Wide count spread", 5686, false},
        {"Wide count spread", 28431, false},
        {"Wide count spread", bucketCount, false},
    };
    std::printf("%zu updates per batch, %zu trials, %zu bytes per Moments, %zu per Row\n",
                sampleSize, trials, sizeof(Moments), sizeof(Row));
    for (const auto scenario : scenarios)
        compare(scenario, Benchmark<FullScan>{}, Benchmark<Touched>{},
                Benchmark<Directory>{}, Benchmark<Paged>{}, Benchmark<Hash>{});
}
