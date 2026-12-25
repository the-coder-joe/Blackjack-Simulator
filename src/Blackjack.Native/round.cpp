#include "round.hpp"

#include <algorithm>
#include <limits>
#include <numeric>
#include <stdexcept>
#include <utility>

namespace bj {
namespace {

constexpr std::uint32_t double_totals = 0x1ffffc;
constexpr std::uint32_t upcard_values = 0x7fe;

void validate(const Rules& rules) {
    if (rules.dealer_sequence != DealerSequence::american_peek && rules.dealer_sequence != DealerSequence::delayed)
        throw std::invalid_argument("Unknown dealer sequence");
    if (rules.liability < Liability::all || rules.liability > Liability::busted_plus_one)
        throw std::invalid_argument("Unknown dealer-natural liability rule");
    if (rules.dealer_sequence == DealerSequence::american_peek && rules.liability != Liability::all)
        throw std::invalid_argument("American peek requires all-bets liability");
    if (rules.insurance < Insurance::disabled || rules.insurance > Insurance::naturals_only)
        throw std::invalid_argument("Unknown insurance eligibility rule");
    if (rules.pair_mode != PairMode::same_rank && rules.pair_mode != PairMode::equal_value)
        throw std::invalid_argument("Unknown pair matching rule");
    if (rules.max_hands_per_spot < 1)
        throw std::invalid_argument("A spot must allow at least its initial hand");
    if ((rules.double_hard | rules.double_soft) & ~double_totals)
        throw std::invalid_argument("Double masks may only include totals from 2 through 20");
    if ((rules.early_upcards | rules.late_upcards) & ~upcard_values)
        throw std::invalid_argument("Surrender masks may only include upcard values from 1 through 10");
    if (rules.early_upcards & rules.late_upcards)
        throw std::invalid_argument("Early and late surrender overlap on an upcard");
    if ((rules.surrender_after_split || rules.surrender_multi) && rules.late_upcards == 0)
        throw std::invalid_argument("Split and multi-card surrender require a late surrender upcard");
    if (rules.natural_num == 0 || rules.natural_den == 0 || std::gcd(rules.natural_num, rules.natural_den) != 1)
        throw std::invalid_argument("Natural payout must be a positive reduced ratio");
    if (rules.bonus_count != 0)
        throw std::invalid_argument("Bonus payouts are unsupported");
}

constexpr int bit(Action action) { return static_cast<int>(action); }
constexpr int offers = bit(Action::accept) | bit(Action::decline);

bool is_natural(const Hand& hand) { return hand.size() == 2 && hand.total() == 21; }

class Round {
public:
    Round(Shoe& shoe, const CompiledRules& rules, std::span<const Seat> seats,
          const RoundCallbacks& callbacks, std::vector<SpotLedger> recycled)
        : shoe_(shoe), rules_(rules), callbacks_(callbacks),
          result_{.scale = rules.scale(), .spots = std::move(recycled), .events = {}} {
        if (seats.empty() || seats.size() > std::size_t(std::numeric_limits<int>::max()))
            throw std::invalid_argument("A round requires a representable nonempty active seat list");
        result_.spots.resize(seats.size());
        for (std::size_t i = 0; i < seats.size(); ++i) {
            const auto seat = seats[i];
            if (seat.player < 0 || (seat.slot != 1 && seat.slot != 2))
                throw std::invalid_argument("Invalid active seat");
            if (std::find(seats.begin(), seats.begin() + i, seat) != seats.begin() + i)
                throw std::invalid_argument("Duplicate active seat");
            // Keep only capacity. Seats, stake totals and all prior hands must reset.
            auto& spot = result_.spots[i];
            auto hands = std::move(spot.hands);
            hands.clear();
            spot = SpotLedger{.seat = seat, .hands = std::move(hands)};
            spot.hands.emplace_back().base_ticks = result_.scale;
        }
    }

    RoundResult run();

private:
    Shoe& shoe_;
    const CompiledRules& rules_;
    const RoundCallbacks& callbacks_;
    RoundResult result_;
    Hand dealer_;
    Card upcard_{};
    int hole_source_ = -1;

    void emit(RoundEvent event);
    void expose(Card card, int source, Phase phase, Seat seat, int hand_index);
    void draw_player(int seat_index, int hand_index, Phase phase);
    Card draw_dealer(Phase phase, bool visible);
    Action decide(const SpotLedger& spot, int hand_index, Phase phase, int legal);
    void stake(Seat seat, int hand_index, Phase phase, StakeOrigin origin, Component component, std::int64_t ticks);
    void component(Seat seat, int hand_index, StakeOrigin origin, Component component, std::int64_t ticks);
    void deal();
    void offer();
    void play(int seat_index);
    int legal_actions(const SpotLedger& spot, const HandLedger& hand) const;
    void split(int seat_index, int hand_index);
    void resolve_dealer(bool natural_possible);
    void settle();
    void settle_hand(SpotLedger& spot, int hand_index);
    std::int64_t natural_liability(const SpotLedger& spot) const;
    bool natural_would_matter(const SpotLedger& spot) const;
};

void Round::emit(RoundEvent event) {
    if (callbacks_.trace) {
        event.sequence = result_.events.size();
        result_.events.push_back(event);
    }
}

void Round::expose(Card card, int source, Phase phase, Seat seat, int hand_index) {
    emit({.kind = EventKind::reveal, .phase = phase, .seat = seat, .hand_index = hand_index,
          .source_id = source, .face = card.face()});
    if (callbacks_.exposure)
        callbacks_.exposure(source, card);
}

void Round::draw_player(int seat_index, int hand_index, Phase phase) {
    auto& spot = result_.spots[seat_index];
    auto& entry = spot.hands[hand_index];
    const int source = shoe_.dealt();
    const Card card = shoe_.draw({CardZone::player, seat_index, hand_index});
    if (entry.hand.size() < 2)
        entry.initial_sources[entry.hand.size()] = source;
    entry.hand.add(card);
    emit({.kind = EventKind::draw, .phase = phase, .seat = spot.seat, .hand_index = hand_index,
          .source_id = source, .face = card.face()});
    expose(card, source, phase, spot.seat, hand_index);
}

Card Round::draw_dealer(Phase phase, bool visible) {
    const int source = shoe_.dealt();
    const Card card = shoe_.draw({CardZone::dealer});
    dealer_.add(card);
    emit({.kind = EventKind::draw, .phase = phase, .source_id = source, .face = visible ? card.face() : -1});
    if (visible)
        expose(card, source, phase, {-1, -1}, -1);
    return card;
}

Action Round::decide(const SpotLedger& spot, int hand_index, Phase phase, int legal) {
    const auto& entry = spot.hands[hand_index];
    const Action action = callbacks_.decide
        ? callbacks_.decide({spot.seat, hand_index, phase, entry.hand, upcard_, legal, entry.from_split})
        : (phase == Phase::play ? Action::stand : Action::decline);
    switch (action) {
    case Action::hit:
    case Action::stand:
    case Action::double_down:
    case Action::split:
    case Action::surrender:
    case Action::accept:
    case Action::decline:
        if ((legal & bit(action)) != 0) {
            emit({.kind = EventKind::decision, .phase = phase, .seat = spot.seat, .hand_index = hand_index,
                  .legal = legal, .action = action});
            return action;
        }
    }
    throw std::invalid_argument("Decision returned an illegal action");
}

void Round::stake(Seat seat, int hand_index, Phase phase, StakeOrigin origin, Component component, std::int64_t ticks) {
    emit({.kind = EventKind::stake, .phase = phase, .seat = seat, .hand_index = hand_index,
          .origin = origin, .component = component, .ticks = ticks});
}

void Round::component(Seat seat, int hand_index, StakeOrigin origin, Component component, std::int64_t ticks) {
    emit({.kind = EventKind::net_component, .phase = Phase::settlement, .seat = seat, .hand_index = hand_index,
          .origin = origin, .component = component, .ticks = ticks});
}

void Round::deal() {
    const auto count = static_cast<int>(result_.spots.size());
    for (const auto& spot : result_.spots)
        stake(spot.seat, 0, Phase::opening, StakeOrigin::original, Component::base, result_.scale);

    for (int seat = 0; seat < count; ++seat)
        draw_player(seat, 0, Phase::deal);
    upcard_ = draw_dealer(Phase::deal, true);
    for (int seat = 0; seat < count; ++seat)
        draw_player(seat, 0, Phase::deal);
    if (rules_.value().dealer_sequence == DealerSequence::american_peek) {
        hole_source_ = shoe_.dealt();
        draw_dealer(Phase::deal, false);
    }
    for (auto& spot : result_.spots) {
        if (is_natural(spot.hands.front().hand))
            spot.hands.front().status = HandStatus::natural;
    }
}

void Round::offer() {
    const auto insurance = rules_.value().insurance;
    if (upcard_.value() == 1 && insurance != Insurance::disabled) {
        for (auto& spot : result_.spots) {
            if (insurance == Insurance::naturals_only && spot.hands.front().status != HandStatus::natural)
                continue;
            if (decide(spot, 0, Phase::insurance, offers) == Action::accept) {
                spot.insurance_stake_ticks = result_.scale / 2;
                stake(spot.seat, 0, Phase::insurance, StakeOrigin::insurance, Component::insurance,
                      spot.insurance_stake_ticks);
            }
        }
    }
    if (rules_.early_surrender(upcard_)) {
        for (auto& spot : result_.spots) {
            auto& initial = spot.hands.front();
            if (initial.status != HandStatus::natural && decide(spot, 0, Phase::early, offers) == Action::accept)
                initial.status = HandStatus::early_surrender;
        }
    }
}

int Round::legal_actions(const SpotLedger& spot, const HandLedger& entry) const {
    const auto& rules = rules_.value();
    const auto& hand = entry.hand;
    const bool locked_aces = entry.split_aces && !rules.hit_split_aces;
    int legal = bit(Action::stand);
    if (hand.size() == 2 && spot.hands.size() < std::size_t(rules.max_hands_per_spot) &&
        (!entry.split_aces || rules.resplit_aces) && rules_.can_split(hand[0], hand[1]))
        legal |= bit(Action::split);
    if (!locked_aces) {
        legal |= bit(Action::hit);
        if ((!entry.from_split || rules.double_after_split) && rules_.can_double(hand))
            legal |= bit(Action::double_down);
        if (rules_.late_surrender(upcard_, entry.from_split, hand.size()))
            legal |= bit(Action::surrender);
    }
    return legal;
}

void Round::split(int seat_index, int hand_index) {
    auto& spot = result_.spots[seat_index];
    auto& entry = spot.hands[hand_index];
    const auto sibling_index = static_cast<int>(spot.hands.size());
    const bool split_aces = entry.hand[0].rank() == 1;
    const int moved_source = entry.initial_sources[1];
    const Card first = entry.hand[0];
    const Card moved = entry.hand[1];

    HandLedger sibling;
    sibling.origin = StakeOrigin::split;
    sibling.from_split = true;
    sibling.split_aces = split_aces;
    sibling.next_hand = entry.next_hand;
    sibling.base_ticks = result_.scale;
    sibling.initial_sources[0] = moved_source;
    sibling.hand.add(moved);

    entry.hand = Hand{};
    entry.hand.add(first);
    entry.initial_sources[1] = -1;
    entry.from_split = true;
    entry.split_aces = split_aces;
    entry.next_hand = sibling_index;
    spot.hands.push_back(sibling);

    shoe_.move(moved_source, {CardZone::player, seat_index, sibling_index});
    emit({.kind = EventKind::move, .phase = Phase::play, .seat = spot.seat, .hand_index = sibling_index,
          .related_hand_index = hand_index, .source_id = moved_source, .face = moved.face(),
          .origin = StakeOrigin::split});
    stake(spot.seat, sibling_index, Phase::play, StakeOrigin::split, Component::base, result_.scale);
}

void Round::play(int seat_index) {
    auto& spot = result_.spots[seat_index];
    for (int index = 0; index != -1; index = spot.hands[index].next_hand) {
        while (spot.hands[index].status == HandStatus::live) {
            auto& entry = spot.hands[index];
            if (entry.hand.size() == 1)
                draw_player(seat_index, index, Phase::play);
            if (entry.hand.total() > 21) {
                entry.status = HandStatus::busted;
                break;
            }
            if (entry.hand.total() == 21) {
                entry.status = HandStatus::stood;
                break;
            }
            const int legal = legal_actions(spot, entry);
            const Action action = legal == bit(Action::stand) ? Action::stand : decide(spot, index, Phase::play, legal);
            switch (action) {
            case Action::hit:
                draw_player(seat_index, index, Phase::play);
                break;
            case Action::stand:
                entry.status = HandStatus::stood;
                break;
            case Action::double_down:
                entry.double_ticks = result_.scale;
                stake(spot.seat, index, Phase::play, entry.origin, Component::double_bet, entry.double_ticks);
                draw_player(seat_index, index, Phase::play);
                entry.status = entry.hand.total() > 21 ? HandStatus::busted : HandStatus::stood;
                break;
            case Action::split:
                split(seat_index, index);
                break;
            case Action::surrender:
                entry.status = HandStatus::late_surrender;
                break;
            case Action::accept:
            case Action::decline:
                throw std::logic_error("Ordinary play unexpectedly received an offer response");
            }
        }
    }
}

void Round::resolve_dealer(bool natural_possible) {
    const bool compare = std::ranges::any_of(result_.spots, [](const SpotLedger& spot) {
        return std::ranges::any_of(spot.hands, [](const HandLedger& hand) { return hand.status == HandStatus::stood; });
    });

    if (rules_.value().dealer_sequence == DealerSequence::delayed) {
        const bool pending_natural = natural_possible && std::ranges::any_of(result_.spots,
            [this](const SpotLedger& spot) { return natural_would_matter(spot); });
        if (compare || pending_natural) {
            draw_dealer(Phase::dealer, true);
            result_.dealer_natural = is_natural(dealer_);
            result_.dealer_total = dealer_.total();
        }
    } else if (compare) {
        expose(dealer_[1], hole_source_, Phase::dealer, {-1, -1}, -1);
        result_.dealer_total = dealer_.total();
    }

    if (compare && !result_.dealer_natural) {
        while (rules_.dealer_hits(dealer_))
            draw_dealer(Phase::dealer, true);
        result_.dealer_total = dealer_.total();
    }
}

std::int64_t Round::natural_liability(const SpotLedger& spot) const {
    const auto loss = result_.scale;
    std::int64_t all = 0;
    std::int64_t busted = 0;
    std::int64_t busted_split_bases = 0;
    for (const auto& hand : spot.hands) {
        const auto stake = hand.base_ticks + hand.double_ticks;
        all += stake;
        if (hand.status == HandStatus::busted) {
            busted += stake;
            if (hand.origin == StakeOrigin::split)
                busted_split_bases += hand.base_ticks;
        }
    }
    switch (rules_.value().liability) {
    case Liability::all: return -all;
    case Liability::original: return -loss;
    case Liability::original_and_busted_split_bases: return -(loss + busted_split_bases);
    case Liability::busted_plus_one: return -(busted == all ? all : busted + loss);
    }
    throw std::logic_error("Unvalidated dealer-natural liability rule");
}

// Whether a dealer blackjack would change this spot's money. Call it only when no hand
// is left standing, so every other result is already decided.
bool Round::natural_would_matter(const SpotLedger& spot) const {
    const auto initial = spot.hands.front().status;
    if (spot.insurance_stake_ticks != 0 || initial == HandStatus::natural) return true;
    if (initial == HandStatus::early_surrender) return false;
    std::int64_t without = 0;
    for (const auto& hand : spot.hands)
        without -= hand.status == HandStatus::late_surrender ? result_.scale / 2 : hand.base_ticks + hand.double_ticks;
    return natural_liability(spot) != without;
}

void Round::settle_hand(SpotLedger& spot, int index) {
    auto& entry = spot.hands[index];
    if (entry.status == HandStatus::early_surrender || entry.status == HandStatus::late_surrender) {
        entry.net_ticks = -result_.scale / 2;
        component(spot.seat, index, entry.origin, Component::surrender, entry.net_ticks);
    } else if (entry.status == HandStatus::natural) {
        entry.net_ticks = result_.dealer_natural ? 0 : rules_.natural_ticks();
        component(spot.seat, index, entry.origin, Component::natural, entry.net_ticks);
    } else {
        int sign = -1;
        if (entry.status != HandStatus::busted) {
            const int dealer = result_.dealer_total.value();
            sign = (dealer > 21 || entry.hand.total() > dealer) - (dealer <= 21 && entry.hand.total() < dealer);
        }
        component(spot.seat, index, entry.origin, Component::base, sign * entry.base_ticks);
        if (entry.double_ticks != 0)
            component(spot.seat, index, entry.origin, Component::double_bet, sign * entry.double_ticks);
        entry.net_ticks = sign * (entry.base_ticks + entry.double_ticks);
    }
    spot.main_ticks += entry.net_ticks;
}

void Round::settle() {
    for (auto& spot : result_.spots) {
        if (spot.insurance_stake_ticks != 0) {
            spot.insurance_ticks = result_.dealer_natural ? result_.scale : -spot.insurance_stake_ticks;
            component(spot.seat, 0, StakeOrigin::insurance, Component::insurance, spot.insurance_ticks);
        }

        const auto initial = spot.hands.front().status;
        if (result_.dealer_natural && initial != HandStatus::natural && initial != HandStatus::early_surrender) {
            if (initial == HandStatus::live)
                spot.hands.front().status = HandStatus::stopped_by_dealer_natural;
            spot.liability_ticks = natural_liability(spot);
            spot.main_ticks = spot.liability_ticks;
            component(spot.seat, -1, StakeOrigin::original, Component::liability, spot.liability_ticks);
        } else {
            for (int index = 0; index < static_cast<int>(spot.hands.size()); ++index)
                settle_hand(spot, index);
        }

        spot.net_ticks = spot.main_ticks + spot.insurance_ticks;
        emit({.kind = EventKind::spot_total, .phase = Phase::settlement, .seat = spot.seat, .ticks = spot.net_ticks});
    }
}

RoundResult Round::run() {
    deal();
    offer();

    const bool natural_possible = upcard_.value() == 1 || upcard_.value() == 10;
    if (rules_.value().dealer_sequence == DealerSequence::american_peek && natural_possible) {
        emit({.kind = EventKind::peek, .phase = Phase::peek, .source_id = hole_source_});
        if (is_natural(dealer_)) {
            result_.dealer_natural = true;
            expose(dealer_[1], hole_source_, Phase::peek, {-1, -1}, -1);
            result_.dealer_total = dealer_.total();
        }
    }
    if (!result_.dealer_natural) {
        for (int seat = 0; seat < static_cast<int>(result_.spots.size()); ++seat)
            play(seat);
        resolve_dealer(natural_possible);
    }

    settle();
    shoe_.discard_all();
    emit({.kind = EventKind::commit, .phase = Phase::commit});
    return std::move(result_);
}

} // namespace

CompiledRules::CompiledRules(const Rules& rules) : rules_(rules) {
    validate(rules);
    scale_ = std::lcm(std::int64_t{2}, std::int64_t{rules.natural_den});
    natural_ticks_ = (scale_ / rules.natural_den) * rules.natural_num;
    const auto insurance_bound = rules.insurance == Insurance::disabled ? 0 : scale_;
    const auto limit = std::numeric_limits<std::int64_t>::max() - insurance_bound;
    if (rules.max_hands_per_spot > limit / scale_ / 2)
        throw std::invalid_argument("Maximum spot exposure overflows the tick ledger");
    spot_bound_ticks_ = std::max(2 * scale_ * rules.max_hands_per_spot, natural_ticks_) + insurance_bound;

    for (int total = 0; total < 17; ++total)
        dealer_hits_[0][total] = dealer_hits_[1][total] = true;
    dealer_hits_[1][17] = rules.soft17;
    for (int total = 2; total <= 20; ++total) {
        double_[0][total] = (rules.double_hard & (1u << total)) != 0;
        double_[1][total] = (rules.double_soft & (1u << total)) != 0;
    }
    for (int a = 1; a <= 13; ++a) {
        for (int b = 1; b <= 13; ++b)
            pair_[a - 1][b - 1] = a == b || (rules.pair_mode == PairMode::equal_value && a >= 10 && b >= 10);
    }
}

bool CompiledRules::dealer_hits(const Hand& hand) const {
    return hand.total() <= 17 && dealer_hits_[hand.soft()][hand.total()];
}

bool CompiledRules::can_double(const Hand& hand) const {
    return hand.size() == 2 && hand.total() <= 20 && double_[hand.soft()][hand.total()];
}

bool CompiledRules::can_split(Card a, Card b) const {
    return pair_[a.rank() - 1][b.rank() - 1];
}

bool CompiledRules::early_surrender(Card upcard) const {
    return (rules_.early_upcards & (1u << upcard.value())) != 0;
}

bool CompiledRules::late_surrender(Card upcard, bool from_split, int card_count) const {
    return (rules_.late_upcards & (1u << upcard.value())) != 0 &&
           (!from_split || rules_.surrender_after_split) && (card_count == 2 || (card_count > 2 && rules_.surrender_multi));
}

RoundResult play_round(Shoe& shoe, const CompiledRules& rules, std::span<const Seat> seats,
                       const RoundCallbacks& callbacks, std::vector<SpotLedger> recycled) {
    Round round(shoe, rules, seats, callbacks, std::move(recycled));
    try {
        return round.run();
    } catch (...) {
        shoe.discard_all();
        throw;
    }
}

RoundResult play_round(Shoe& shoe, const Rules& rules, std::span<const Seat> seats, const RoundCallbacks& callbacks) {
    return play_round(shoe, CompiledRules(rules), seats, callbacks);
}

} // namespace bj
