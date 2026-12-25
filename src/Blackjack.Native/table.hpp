#pragma once

#include "strategy.hpp"

#include <bitset>
#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace bj {

// One history per observer per shoe. Repeated faces in a multi-deck shoe
// count separately, but a private card subsequently shown in public does not.
class ObserverHistory {
public:
    // Absent betting and insurance counts fall back to the primary count.
    explicit ObserverHistory(const CompiledCount& count, const CompiledCount* bet = nullptr,
                             const CompiledCount* insurance = nullptr);
    ObserverHistory(CompiledCount&&) = delete;
    void expose(int position, Card card);
    CountSnapshot snapshot(const Shoe& shoe) const;
    CountSnapshot bet_snapshot(const Shoe& shoe) const;
    CountSnapshot insurance_snapshot(const Shoe& shoe) const;

private:
    CountSnapshot snapshot(const CountObserver& count, const Shoe& shoe) const;

    CountObserver count_;
    std::optional<CountObserver> bet_, insurance_;
    std::bitset<Shoe::max_decks * Card::face_count> seen_;
    int visible_ = 0;
};

// Coverage is a run output choice. It never participates in choosing a seat.
using Gate = std::variant<bool, CountPredicate>;

struct DepthBand {
    int begin, end; // cards dealt, [begin, end)
    Gate enter = true, leave = false, abandon = false, second = false;
};

enum Outcome : unsigned { loss = 1, push = 2, win = 4 };

struct Participation {
    bool initially_playing = true;
    int last_entry = -1; // inclusive, -1 means unrestricted
    bool allow_return = true;
    int wait_rounds = 0;
    unsigned blocked_outcomes = 0;
    bool shuffle_on_exit = false;
    int search_rounds = 0;
    std::vector<DepthBand> bands; // empty means play all on X
};

struct Player {
    std::optional<CountDefinition> count = CountDefinition::hi_lo();
    // Alternative tags for the same system. Betting tags drive participation and pre-bet
    // buckets, insurance tags drive insurance entries. Playing decisions use count.
    std::optional<CountTags> bet_tags, insurance_tags;
    StrategyDefinition strategy = StrategyDefinition::six_deck_basic();
    Participation participation;
};

struct Reservation {
    int position;
    Seat seat;
};

struct Cut { int remaining; };
struct FixedRounds { int rounds; };

struct TableConfig {
    int decks = 6;
    std::variant<Cut, FixedRounds> stop = Cut{78};
    int burns = 0;
    bool expose_burns = false;
    Rules rules;
    std::vector<Player> players{Player{}};
    std::vector<Reservation> seats{{0, {0, 1}}};
    int focal_player = 0;
};

enum class Mode { watching, playing, away };
enum class ShoeEnd { cut, round_limit, forced_shuffle, empty_table };

struct Activity {
    int player;
    int played = 0, watched = 0, missed = 0, residual = 0;
    int initial_hands = 0, split_hands = 0;
    int idle() const { return missed + residual; }
};

struct Opening {
    Mode before, after;
    int spots, wait;
    unsigned previous;
    bool force_shuffle;
    std::optional<CountSnapshot> prebet;
};

struct PlayTrace {
    Decision decision;
    std::optional<CountSnapshot> count;
    Action action;
    unsigned source_id;
};

struct TableTrace {
    int depth;
    std::vector<Opening> proposals;
    std::vector<Seat> active;
    std::vector<PlayTrace> decisions;
    std::optional<RoundResult> settlement; // empty on a shuffle before dealing
};

struct ShoeResult {
    int rounds = 0;
    ShoeEnd end = ShoeEnd::cut;
    std::vector<Activity> selected;
    std::vector<TableTrace> trace;
};

// Internal, synchronous observer. Spans and ledger references expire on return.
struct TableSink {
    virtual ~TableSink() = default;
    virtual void decision(const Decision&, Action) = 0;
    virtual void settled(int depth, std::span<const Opening>, const RoundResult&) = 0;
};

struct RunOptions {
    std::optional<std::vector<int>> collect; // absent means focal player only
    bool trace = false;
    TableSink* sink = nullptr;
};

// Compile once. All state that changes as cards are dealt belongs to run().
class TablePlan {
public:
    explicit TablePlan(TableConfig config);
    ShoeResult run(Shoe& fresh, const RunOptions& options = {}) const;
    ShoeResult run(Stream& stream, const RunOptions& options = {}) const;

private:
    friend struct fast::Compiler;

    struct Binding {
        bool counting;
        CompiledCount count;
        std::optional<CompiledCount> bet, insurance;
        CompiledStrategy strategy;
        Participation policy;
        std::vector<int> band_at;
    };

    int decks_, burns_, focal_;
    bool expose_burns_;
    std::variant<Cut, FixedRounds> stop_;
    CompiledRules rules_;
    std::vector<Reservation> seats_;
    std::vector<Binding> players_;
};

} // namespace bj
