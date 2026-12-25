#pragma once

#include "round.hpp"

#include <array>
#include <bitset>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace bj {
namespace fast { struct Compiler; }

struct Rational {
    std::int64_t numerator{};
    std::int64_t denominator{1};
    bool operator==(const Rational&) const = default;
};

enum class CountRounding { inherit, floor, truncate, nearest_up, nearest_even };
enum class CountSignal { always, running, raw, rounded };
enum class CountComparison { always, at_least, greater, at_most, less };
enum class CountBasis { seen, dealt, discarded };
enum class CountMode { running, true_count };
enum class CountConversion { remaining_decks, divide, multiply, lookup };

struct CountDepth { int seen{}, dealt{}, discarded{}; };

struct CountSnapshot {
    Rational running{}, raw{};
    std::int64_t rounded{};
    CountRounding rounding{CountRounding::floor};
};

struct CountPredicate {
    CountSignal signal{CountSignal::always};
    CountComparison comparison{CountComparison::always};
    Rational threshold{};
    CountRounding rounding_override{CountRounding::inherit};
};

void validate_predicate(const CountPredicate& predicate);
bool matches(const CountPredicate& predicate, const CountSnapshot& snapshot);
std::int64_t quantize(Rational value, int steps, CountRounding rounding);

using CountTags = std::array<Rational, Card::face_count>;

// Adds weight times the surplus of the marked faces among the cards seen: how many were seen,
// less the number expected from a full deck's proportions.
CountTags with_surplus(CountTags tags, const std::bitset<Card::face_count>& faces, Rational weight);

struct SideCountDefinition {
    std::string name;
    CountTags tags{};
};

struct CountSegment {
    int first_remaining_card{}, last_remaining_card{}; // Inclusive, after estimation and clamping.
    CountConversion conversion{CountConversion::remaining_decks};
    Rational coefficient{1};
    // Dense row indexed by integer RC ticks from the compiled lower bound.
    std::vector<Rational> lookup;
};

struct CountDefinition {
    unsigned schema_version{1}, id{1}, version{1};
    std::string name;
    CountTags tags{};
    std::array<std::optional<Rational>, Shoe::max_decks> initial; // Index is deck count minus one.
    Rational offset{};
    CountMode mode{CountMode::true_count};
    CountBasis basis{CountBasis::dealt};
    int estimation_cards{1}, minimum_remaining_cards{1}, divisor_unit_cards{52};
    CountRounding estimation_rounding{CountRounding::floor};
    CountRounding final_rounding{CountRounding::floor};
    std::vector<CountSegment> segments; // Empty uses the ordinary remaining-decks divisor.
    std::vector<SideCountDefinition> side_counts;
    Rational shift{}; // Added to the true count after conversion and before final rounding.

    static CountDefinition hi_lo();
};

class CompiledCount {
public:
    static CompiledCount compile(const CountDefinition& definition, int decks);
    int decks() const { return decks_; }
    bool converts_true_count() const { return true_count_; }
    unsigned id() const { return id_; }
    unsigned version() const { return version_; }
    void validate_predicate(const CountPredicate& predicate) const;

private:
    friend class CountObserver;
    friend struct fast::Compiler;
    CompiledCount() = default;

    struct Grid {
        std::array<std::int64_t, 256> tags{};
        std::int64_t scale{1}, initial{}, minimum{}, maximum{};
    };
    struct DepthConversion {
        Rational factor{1};
        int lookup_index{-1};
    };

    // The count after the given cards were dealt, seen or discarded, depending on the basis.
    CountSnapshot snapshot(std::int64_t running, int depth) const;
    static Grid compile_grid(const CountTags& tags, Rational initial, int decks);

    unsigned id_{}, version_{};
    int decks_{};
    bool true_count_{};
    CountBasis basis_{};
    CountRounding rounding_{};
    Rational shift_{};
    Grid primary_;
    std::vector<Grid> sides_;
    std::vector<DepthConversion> conversions_;
    std::vector<std::vector<Rational>> lookup_;
};

class CountObserver {
public:
    // A batch observer borrows the frozen count definition for the shoe.
    explicit CountObserver(const CompiledCount& count);
    CountObserver(const CompiledCount&&) = delete;
    void reset();
    void observe(Card card);
    CountSnapshot snapshot(CountDepth depth) const;
    Rational side_count(std::size_t index) const;

private:
    const CompiledCount* count_;
    std::int64_t running_{};
    std::vector<std::int64_t> sides_;
};

enum class StrategyGrid { hard, soft, pair, offer };
enum class StrategyOrigin { any, original, split };
enum class CompositionKind { none, ranks, faces };

struct StrategyEntry {
    unsigned source_id{};
    bool overlay{}; // Try this action first, retaining the chart fallback.
    Phase phase{Phase::play};
    StrategyGrid grid{StrategyGrid::hard};
    int row{}, upcard{};
    StrategyOrigin origin{StrategyOrigin::any};
    CountPredicate predicate{};
    CompositionKind composition{CompositionKind::none};
    int card_count{};
    std::array<int, 3> cards{};
    std::vector<Action> actions;
};

struct StrategyVariant {
    int first_deck{1}, last_deck{8};
    unsigned priority{1};
    std::optional<bool> soft17, double_after_split;
    // Variants replace common base cells. Deviations and exceptions stay in entries.
    std::vector<StrategyEntry> cells;
};

struct StrategyDefinition {
    unsigned schema_version{1}, id{1}, version{1};
    std::string name;
    int first_deck{1}, last_deck{8};
    bool american_peek_only{}, basic_only{};
    std::vector<StrategyEntry> entries;
    std::vector<StrategyVariant> variants;

    static StrategyDefinition six_deck_basic();
};

struct StrategyChoice {
    CountPredicate predicate;
    Action action;
};

class CompiledStrategy {
public:
    static CompiledStrategy compile(const StrategyDefinition& definition, const Rules& rules,
                                    const CompiledCount& count);
    Action choose(const Decision& decision, const CountSnapshot& count,
                  unsigned* source_id = nullptr) const;
    // Every answer choose() could give without exact cards, in the order it tries them.
    // The first one whose predicate matches applies. Pair is the pair's card value, or zero.
    std::vector<StrategyChoice> choices(Phase phase, bool from_split, int pair, bool soft, int total,
                                        int upcard, int legal) const;
    bool has_exact() const;
    bool requires_count() const { return requires_count_; }
    unsigned id() const { return id_; }
    unsigned version() const { return version_; }

private:
    CompiledStrategy() = default;

    struct Actions {
        std::array<std::uint8_t, 32> play{};
        Action offer{};
        unsigned source_id{};
        Action get(Phase phase, int legal) const;
    };
    struct Candidate {
        Actions actions;
        CountPredicate predicate;
        CompositionKind composition;
        std::array<int, 3> cards;
    };
    struct Cell {
        Actions base;
        std::vector<Candidate> deviations;
    };
    using Row = std::array<Cell, 11>;
    struct OriginTables {
        std::array<std::array<Row, 22>, 2> totals;
        std::array<Row, 11> pair;
        std::array<Cell, 11> offer;
        // Group by dealer upcard, total, and card count (2 or 3).
        std::array<std::array<std::array<std::vector<Candidate>, 2>, 22>, 11> exact;
        Cell& at(StrategyGrid grid, int total, int upcard);
    };

    unsigned id_{}, version_{};
    bool equal_value_pairs_{}, requires_count_{};
    std::vector<std::array<OriginTables, 2>> tables_;
};

} // namespace bj
