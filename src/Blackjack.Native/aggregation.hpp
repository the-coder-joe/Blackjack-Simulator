#pragma once

#include "exact.hpp"
#include "table.hpp"

#include <array>
#include <compare>
#include <memory>
#include <variant>

namespace bj {

enum CollectionFlag : unsigned { higher = 1, signs = 2, actions = 4, distribution = 8 };

struct Coverage {
    int player = 0;
    unsigned flags = 0;
    // nullopt means unconditioned. The two endpoint keys include their outer tails.
    std::optional<CountSignal> signal = CountSignal::rounded;
    int steps = 1;
    CountRounding rounding = CountRounding::floor;
    int minimum = -40, maximum = 40;
    int depth_width = 1;
    int histogram_count_width = 1, histogram_depth_factor = 1;
};

// Both engines give identical results. The general one covers every setup.
enum class Engine { automatic, general, fast };

struct CollectionPlan {
    std::vector<Coverage> players; // empty selects the focal player
    std::uint64_t max_shoes = 100;
    std::size_t budget_bytes = 128ull << 20;
    Engine engine = Engine::automatic;
};

struct Batch {
    std::uint64_t seed, stream, batch, group, shoes;
    bool operator==(const Batch&) const = default;
};

struct Bucket {
    int activity; // watched, X, X+Y, missed, residual
    std::optional<int> count;
    int depth; // first dealt-card depth in band, zero for idle
    auto operator<=>(const Bucket&) const = default;
};

struct BaseRow {
    Bucket key;
    std::uint64_t rounds, original_hands, split_hands;
    bool operator==(const BaseRow&) const = default;
};

using Signs = std::array<std::uint64_t, 3>; // negative, zero, positive
using Actions = std::array<std::uint64_t, 6>; // hit, stand, double, split, surrender, insurance

struct JointRow {
    Bucket key;
    std::int64_t x, y;
    std::uint64_t frequency;
    auto operator<=>(const JointRow&) const = default;
};

struct Moment {
    int a, b, width;
    std::variant<std::vector<std::int64_t>, std::vector<Wide>> sums;
    Wide at(std::size_t row) const;
};

struct PlayerRows {
    Coverage coverage;
    std::vector<BaseRow> rows;
    std::vector<Moment> moments; // x, y, xx, yy, xy, then degree 3 and 4 in descending x power
    std::vector<Signs> sign_counts;
    std::vector<Actions> action_counts;
    std::vector<JointRow> histogram;
};

struct BatchResult {
    static constexpr int schema_version = 2;
    Batch identity;
    std::uint64_t dealer_rounds;
    std::int64_t scale;
    std::vector<PlayerRows> players;
    bool scripted = false; // Diagnostic prefixes cannot be replayed from the seed alone.
};

struct CollectionInfo {
    Coverage coverage;
    std::vector<int> widths;
    std::size_t slots, bytes;
};

// Worker-local scratch. Each call starts an independent, complete batch.
class Collector {
public:
    Collector(const TableConfig& table, CollectionPlan plan);
    ~Collector();
    Collector new_worker() const;
    const std::vector<CollectionInfo>& info() const;
    std::size_t bytes() const;
    bool fast() const;
    void reset(); // Optional early clear. Each new batch also does this automatically.
    BatchResult run(Batch batch);
    BatchResult scripted(Batch batch, const std::vector<std::vector<int>>& shoes);

private:
    struct Impl;
    explicit Collector(std::unique_ptr<Impl> impl);
    std::unique_ptr<Impl> impl_;
};

} // namespace bj
