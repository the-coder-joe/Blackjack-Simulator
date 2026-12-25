#pragma once

#include "cards.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <optional>
#include <span>
#include <vector>

namespace bj {

enum class Action { hit = 1, stand = 2, double_down = 4, split = 8, surrender = 16, accept = 32, decline = 64 };
enum class Phase { play, insurance, early, opening, deal, peek, dealer, settlement, commit };

struct Seat {
    int player;
    int slot; // 1 = X, 2 = Y
    bool operator==(const Seat&) const = default;
};

struct Decision {
    Seat seat;
    int hand_index;
    Phase phase;
    Hand hand;
    Card upcard;
    int legal;
    bool from_split;
};

enum class DealerSequence { american_peek, delayed };
enum class Liability { all, original, original_and_busted_split_bases, busted_plus_one };
enum class Insurance { disabled, all, naturals_only };
enum class PairMode { same_rank, equal_value };

struct Rules {
    bool soft17 = false;
    DealerSequence dealer_sequence = DealerSequence::american_peek;
    Liability liability = Liability::all;
    Insurance insurance = Insurance::disabled;
    std::uint32_t double_hard = 0x1ffffc;
    std::uint32_t double_soft = 0x1ffffc;
    bool double_after_split = true;
    PairMode pair_mode = PairMode::same_rank;
    int max_hands_per_spot = 4;
    bool resplit_aces = false;
    bool hit_split_aces = false;
    std::uint32_t early_upcards = 0;
    std::uint32_t late_upcards = 0;
    bool surrender_after_split = false;
    bool surrender_multi = false;
    std::uint32_t natural_num = 3;
    std::uint32_t natural_den = 2;
    std::uint32_t bonus_count = 0; // Only the empty bonus profile is supported.
};

class CompiledRules {
public:
    explicit CompiledRules(const Rules& rules);

    const Rules& value() const { return rules_; }
    std::int64_t scale() const { return scale_; }
    std::int64_t natural_ticks() const { return natural_ticks_; }
    std::int64_t spot_bound_ticks() const { return spot_bound_ticks_; }

    bool dealer_hits(const Hand& hand) const;
    bool can_double(const Hand& hand) const;
    bool can_split(Card a, Card b) const;
    bool early_surrender(Card upcard) const;
    bool late_surrender(Card upcard, bool from_split, int card_count) const;

private:
    Rules rules_;
    std::int64_t scale_ = 0;
    std::int64_t natural_ticks_ = 0;
    std::int64_t spot_bound_ticks_ = 0;
    std::array<std::array<bool, 17 + 1>, 2> dealer_hits_{};
    std::array<std::array<bool, 20 + 1>, 2> double_{};
    std::array<std::array<bool, 13>, 13> pair_{};
};

enum class StakeOrigin { original, split, insurance };
enum class Component { base, double_bet, surrender, natural, insurance, liability };
enum class HandStatus { live, stood, busted, natural, early_surrender, late_surrender, stopped_by_dealer_natural };

struct HandLedger {
    Hand hand;
    StakeOrigin origin = StakeOrigin::original;
    HandStatus status = HandStatus::live;
    bool from_split = false;
    bool split_aces = false;
    int next_hand = -1; // Stable hand indices are creation ordered. The links give play order.
    std::int64_t base_ticks = 0;
    std::int64_t double_ticks = 0;
    std::int64_t net_ticks = 0;
    std::array<int, 2> initial_sources{-1, -1};
};

struct SpotLedger {
    Seat seat;
    std::vector<HandLedger> hands;
    std::int64_t insurance_stake_ticks = 0;
    std::int64_t main_ticks = 0;
    std::int64_t insurance_ticks = 0;
    std::int64_t net_ticks = 0;
    // Dealer-natural liability is resolved once per spot, separately from its hand returns.
    std::int64_t liability_ticks = 0;
};

enum class EventKind { draw, reveal, decision, stake, net_component, spot_total, commit, peek, move };

struct RoundEvent {
    std::size_t sequence = 0;
    EventKind kind = EventKind::draw;
    Phase phase = Phase::deal;
    Seat seat{-1, -1};
    int hand_index = -1;
    int related_hand_index = -1;
    int source_id = -1;
    int face = -1; // Unexposed card or event without a card.
    int legal = 0;
    Action action{};
    StakeOrigin origin = StakeOrigin::original;
    Component component = Component::base;
    std::int64_t ticks = 0;
};

struct RoundCallbacks {
    std::function<Action(const Decision&)> decide{}; // Defaults to stand and decline offers.
    bool trace = false;
    std::function<void(int source, Card)> exposure{};
};

struct RoundResult {
    std::int64_t scale;
    std::vector<SpotLedger> spots;
    std::vector<RoundEvent> events;
    bool dealer_natural = false;
    std::optional<int> dealer_total = std::nullopt; // Absent if the dealer's second card was never exposed.
};

RoundResult play_round(Shoe& shoe, const CompiledRules& rules, std::span<const Seat> seats,
                       const RoundCallbacks& callbacks = {}, std::vector<SpotLedger> recycled = {});
RoundResult play_round(Shoe& shoe, const Rules& rules, std::span<const Seat> seats,
                       const RoundCallbacks& callbacks = {});

} // namespace bj
