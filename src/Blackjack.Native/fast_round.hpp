#pragma once

// The fast round. Everything here works on one flat block of numbers and fixed-size
// state, with no allocation, exceptions, callbacks or standard containers, so the same
// source can later be compiled for a GPU. Problems are reported as a status.
//
// round.cpp and table.cpp stay the reference. tests/fast_test.cpp compares both.

#include <cstdint>

#ifndef BJ_SHARED
#define BJ_SHARED inline
#endif

namespace bj::fast {

inline constexpr int max_seats = 8;
inline constexpr int max_hands = 8;
inline constexpr int max_counts = 8;

enum class Status : std::int32_t { ok, exhausted, no_action };

// Bits of the legal-play index. Standing is always legal and has no bit.
enum Legal : int { may_hit = 1, may_double = 2, may_split = 4, may_surrender = 8 };
// Same values as bj::Action.
enum Play : int { hit = 1, stand = 2, double_down = 4, split = 8, surrender = 16, accept = 32 };

// Strategy rows: hard 4-20, soft 12-20, then pairs of value 1-10.
inline constexpr int soft_row = 17 - 12, hard_row = -4, pair_row = 25;
inline constexpr int strategy_rows = 36, upcard_stride = 16, legal_stride = 16;
inline constexpr int play_cells = 2 * strategy_rows * upcard_stride * legal_stride;
inline constexpr int insurance_cells = 2 * 22;

BJ_SHARED constexpr int play_cell(bool from_split, int row, int upcard, int legal) {
    return ((from_split * strategy_rows + row) * upcard_stride + upcard) * legal_stride + legal;
}

// One step of a count-dependent decision. A negative limit always applies and ends the list.
struct Choice {
    std::int32_t limit; // first of size + 1 running counts, by cards dealt
    std::uint8_t action;
    std::uint8_t below; // applies under the limit instead of at or above it
};

// Codes below this are actions. The rest are positions in the choice list.
inline constexpr int first_choice = 128;

struct Record {
    std::int32_t seat, count;
    std::int32_t minimum, scale, width; // count part of the slot index, zero without a count
    std::uint32_t slots;     // byte offset of uint16 slots by (cards dealt, count)
    std::uint32_t rows;      // rows this record can use
    std::uint32_t first_row; // position in the shared output
};

struct Player {
    std::int32_t play_count, insurance_count;
    std::uint32_t plays, insurance; // byte offsets of uint16 codes
};

// Head of the block. Offsets are bytes from its start.
struct Game {
    std::int32_t size, stop, burns, seats, counts, records;
    std::int32_t scale, natural, hands;
    std::uint32_t double_hard, double_soft, late_upcards;
    std::uint8_t expose_burns, soft17, double_after_split, resplit_aces, hit_split_aces;
    std::uint8_t surrender_after_split, surrender_multi, insurance, naturals_only, pair_mask;
    std::uint32_t template_cards, tags, choices, limits;
    std::int32_t initial[max_counts];
    Player players[max_seats]; // by seat order
    Record record[max_seats];
};

template<class T>
BJ_SHARED const T* at(const Game& game, std::uint32_t offset) {
    return reinterpret_cast<const T*>(reinterpret_cast<const unsigned char*>(&game) + offset);
}

struct Spot {
    std::int32_t net, splits;
};

template<int Counts>
struct Running {
    std::int32_t value[Counts];

    BJ_SHARED void expose(const std::int32_t* tags, int card) {
        for (int i = 0; i < Counts; ++i) value[i] += tags[card * Counts + i];
    }
};

enum class HandState : std::uint8_t { live, stood, busted, natural, surrendered };

struct Hand {
    std::uint8_t low, aces, cards, first, second;
    bool from_split, split_aces;
    HandState state;
    std::int32_t next, bet;

    BJ_SHARED void add(int card) {
        const int value = card & 15;
        low = static_cast<std::uint8_t>(low + value);
        aces = static_cast<std::uint8_t>(aces + (value == 1));
        ++cards;
    }
    BJ_SHARED bool soft() const { return aces != 0 && low <= 11; }
    BJ_SHARED int total() const { return low + (soft() ? 10 : 0); }
};

template<int Counts>
BJ_SHARED int decide(const Game& game, int code, const Running<Counts>& running, int count, int dealt) {
    if (code < first_choice) return code;
    const auto* limits = at<std::int32_t>(game, game.limits);
    for (const auto* choice = at<Choice>(game, game.choices) + (code - first_choice);; ++choice) {
        if (choice->limit < 0) return choice->action;
        if ((running.value[count] >= limits[choice->limit + dealt]) != (choice->below != 0)) return choice->action;
    }
}

template<int Counts, class Cards>
BJ_SHARED Status play_hands(const Game& game, Cards& cards, Running<Counts>& running, const Player& player,
                            int upcard, Hand* hands, int& hand_count, bool& any_stood) {
    const auto* tags = at<std::int32_t>(game, game.tags);
    const auto* plays = at<std::uint16_t>(game, player.plays);
    const auto draw = [&](Hand& hand) {
        const int card = cards.draw();
        running.expose(tags, card);
        hand.add(card);
        return card;
    };
    for (int index = 0; index != -1; index = hands[index].next) {
        auto& hand = hands[index];
        while (hand.state == HandState::live) {
            if (hand.cards == 1) hand.second = static_cast<std::uint8_t>(draw(hand));
            const bool soft = hand.soft();
            const int total = hand.total();
            if (total >= 21) {
                hand.state = total > 21 ? HandState::busted : HandState::stood;
                break;
            }

            const bool two = hand.cards == 2;
            const bool pair = two && ((hand.first ^ hand.second) & game.pair_mask) == 0;
            int legal = 0;
            if (pair && hand_count < game.hands && (!hand.split_aces || game.resplit_aces)) legal = may_split;
            if (!hand.split_aces || game.hit_split_aces) {
                legal |= may_hit;
                if (two && (!hand.from_split || game.double_after_split) &&
                    ((soft ? game.double_soft : game.double_hard) >> total & 1)) legal |= may_double;
                if ((game.late_upcards >> upcard & 1) && (!hand.from_split || game.surrender_after_split) &&
                    (two || game.surrender_multi)) legal |= may_surrender;
            }
            int action = stand;
            if (legal) {
                const int row = pair ? pair_row + (hand.first & 15) : total + (soft ? soft_row : hard_row);
                action = decide(game, plays[play_cell(hand.from_split, row, upcard, legal)], running,
                                player.play_count, cards.dealt());
            }

            switch (action) {
            case hit:
                draw(hand);
                break;
            case stand:
                hand.state = HandState::stood;
                break;
            case double_down:
                draw(hand);
                hand.bet += game.scale;
                hand.state = hand.total() > 21 ? HandState::busted : HandState::stood;
                break;
            case split: {
                const int sibling = hand_count++;
                const auto first = hand.first, second = hand.second;
                const bool aces = (first & 15) == 1;
                const auto start = [&](std::uint8_t card, int next) {
                    return Hand{static_cast<std::uint8_t>(card & 15), static_cast<std::uint8_t>((card & 15) == 1), 1,
                                card, 0, true, aces, HandState::live, next, game.scale};
                };
                hands[sibling] = start(second, hand.next);
                hand = start(first, sibling);
                break;
            }
            case surrender:
                hand.state = HandState::surrendered;
                break;
            default:
                return Status::no_action;
            }
        }
        any_stood |= hand.state == HandState::stood;
    }
    return Status::ok;
}

// American peek, one spot per seat. The hole card counts only once it is turned over.
// Cards supplies draw() and dealt(), and exhausted() once a draw could not be met.
template<int Counts, class Cards>
BJ_SHARED Status play_round(const Game& game, Cards& cards, Running<Counts>& running, Spot* spots) {
    const auto* tags = at<std::int32_t>(game, game.tags);
    Hand hands[max_seats][max_hands];
    int hand_count[max_seats];
    const auto draw = [&] {
        const int card = cards.draw();
        running.expose(tags, card);
        return card;
    };

    for (int seat = 0; seat < game.seats; ++seat) {
        const int card = draw();
        hands[seat][0] = {static_cast<std::uint8_t>(card & 15), static_cast<std::uint8_t>((card & 15) == 1), 1,
                          static_cast<std::uint8_t>(card), 0, false, false, HandState::live, -1, game.scale};
        hand_count[seat] = 1;
    }
    Hand dealer{};
    const int upcard = draw();
    dealer.add(upcard);
    const int up = upcard & 15;
    for (int seat = 0; seat < game.seats; ++seat) {
        auto& hand = hands[seat][0];
        const int card = draw();
        hand.second = static_cast<std::uint8_t>(card);
        hand.add(card);
        if (hand.total() == 21) hand.state = HandState::natural;
    }
    const int hole = cards.draw();
    dealer.add(hole);
    const bool dealer_natural = dealer.total() == 21;

    for (int seat = 0; seat < game.seats; ++seat) spots[seat] = {0, 0};
    if (up == 1 && game.insurance) {
        for (int seat = 0; seat < game.seats; ++seat) {
            const auto& hand = hands[seat][0];
            if (game.naturals_only && hand.state != HandState::natural) continue;
            const auto& player = game.players[seat];
            const int code = at<std::uint16_t>(game, player.insurance)[hand.soft() * 22 + hand.total()];
            const int action = decide(game, code, running, player.insurance_count, cards.dealt());
            if (!action) return Status::no_action;
            if (action == accept) spots[seat].net = dealer_natural ? game.scale : -(game.scale / 2);
        }
    }

    if (dealer_natural) {
        running.expose(tags, hole);
        for (int seat = 0; seat < game.seats; ++seat)
            if (hands[seat][0].state != HandState::natural) spots[seat].net -= game.scale;
        return cards.exhausted() ? Status::exhausted : Status::ok;
    }

    bool any_stood = false;
    for (int seat = 0; seat < game.seats; ++seat) {
        const auto status = play_hands(game, cards, running, game.players[seat], up, hands[seat],
                                       hand_count[seat], any_stood);
        if (status != Status::ok) return cards.exhausted() ? Status::exhausted : status;
    }
    if (any_stood) {
        running.expose(tags, hole);
        while (dealer.total() < 17 || (dealer.total() == 17 && dealer.soft() && game.soft17)) dealer.add(draw());
    }
    if (cards.exhausted()) return Status::exhausted;

    const int dealer_total = dealer.total();
    for (int seat = 0; seat < game.seats; ++seat) {
        for (int index = 0; index < hand_count[seat]; ++index) {
            const auto& hand = hands[seat][index];
            const int total = hand.total();
            int net = 0;
            switch (hand.state) {
            case HandState::natural: net = game.natural; break;
            case HandState::surrendered: net = -game.scale / 2; break;
            case HandState::busted: net = -hand.bet; break;
            default:
                net = dealer_total > 21 ? hand.bet : ((total > dealer_total) - (total < dealer_total)) * hand.bet;
            }
            spots[seat].net += net;
        }
        spots[seat].splits = hand_count[seat] - 1;
    }
    return Status::ok;
}

// Everyone plays every round until the cut. Sink receives (cards dealt, counts before the bet, spots).
template<int Counts, class Cards, class Sink>
BJ_SHARED Status play_shoe(const Game& game, Cards& cards, Sink&& sink) {
    Running<Counts> running;
    for (int i = 0; i < Counts; ++i) running.value[i] = game.initial[i];
    for (int i = 0; i < game.burns; ++i) {
        const int card = cards.draw();
        if (game.expose_burns) running.expose(at<std::int32_t>(game, game.tags), card);
    }
    Spot spots[max_seats];
    while (cards.dealt() < game.stop) {
        const int depth = cards.dealt();
        const auto before = running;
        const auto status = play_round(game, cards, running, spots);
        if (status != Status::ok) return status;
        sink(depth, before.value, spots);
    }
    return Status::ok;
}

} // namespace bj::fast
