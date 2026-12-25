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

// Left to itself, MSVC stops inlining these three, which costs about 10%.
#ifndef BJ_HOT
#ifdef _MSC_VER
#define BJ_HOT __forceinline
#else
#define BJ_HOT inline
#endif
#endif

namespace bj::fast {

inline constexpr int max_seats = 8; // also the most players
inline constexpr int max_hands = 8;
inline constexpr int max_counts = 8;

enum class Status : std::int32_t { ok, exhausted, no_action, empty_table };

// Bits of the legal-play index. Standing is always legal and has no bit.
enum Legal : int { may_hit = 1, may_double = 2, may_split = 4, may_surrender = 8 };
// Same values as bj::Action.
enum Play : int { hit = 1, stand = 2, double_down = 4, split = 8, surrender = 16, accept = 32 };

// Strategy rows: hard 4-20, soft 12-20, then pairs of value 1-10.
inline constexpr int soft_row = 17 - 12, hard_row = -4, pair_row = 25;
inline constexpr int strategy_rows = 36, upcard_stride = 16, legal_stride = 16;
inline constexpr int play_cells = 2 * strategy_rows * upcard_stride * legal_stride;
inline constexpr int offer_cells = 2 * 22;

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

// What one recorded player adds up. Rows are numbered by hands bet (0, 1 or 2) * stride + slot,
// then one row for rounds missed while away and one for searching after the shoe.
struct Record {
    std::int32_t player, first_seat, second_seat; // seat -1 when the player has no second one
    std::int32_t count, minimum, scale, width; // count part of the slot index, zero without a count
    std::uint32_t slots;  // byte offset of uint16 slots by (cards dealt, count)
    std::uint32_t stride, away_row, rows;
    std::uint32_t fields; // int64 values per row, see Field
    std::uint32_t higher, signs, actions; // positions in the row, zero when not recorded
    std::uint32_t first;  // position in the shared output
};

enum Field : int { rounds_field, splits_field, x_field, xx_field, y_field, yy_field, xy_field };

struct Player {
    std::int32_t play_count, insurance_count;
    std::uint32_t plays, insurance, early; // byte offsets of uint16 codes
};

struct Seat {
    std::int32_t player, slot;
};

// Entering, leaving and playing a second spot. Gates answer yes or no.
enum Gate : int { enter_gate, leave_gate, abandon_gate, second_gate, gate_count };
inline constexpr int yes = 1, no = 2;

struct Policy {
    std::int32_t count, last_entry, wait_rounds, search_rounds;
    std::uint32_t bands, gates; // byte offsets of uint16 band by cards dealt, and codes by band
    std::uint8_t initially_playing, allow_return, blocked_outcomes, shuffle_on_exit;
};

// Head of the block. Offsets are bytes from its start.
struct Game {
    std::int32_t size, stop, fixed_rounds, burns, seats, players, counts, records;
    std::int32_t scale, natural, hands;
    std::uint32_t double_hard, double_soft, early_upcards, late_upcards;
    std::uint8_t full; // anything beyond one spot per player, always playing, with standard recording
    std::uint8_t expose_burns, soft17, double_after_split, resplit_aces, hit_split_aces;
    std::uint8_t surrender_after_split, surrender_multi, insurance, naturals_only, pair_mask;
    std::uint32_t template_cards, tags, choices, limits;
    std::int32_t initial[max_counts];
    Seat seat[max_seats]; // in playing order
    Player player[max_seats];
    Policy policy[max_seats];
    Record record[max_seats];
};

template<class T>
BJ_SHARED const T* at(const Game& game, std::uint32_t offset) {
    return reinterpret_cast<const T*>(reinterpret_cast<const unsigned char*>(&game) + offset);
}

struct Spot {
    std::int32_t net, splits;
    std::uint8_t actions[6]; // hit, stand, double, split, surrender, insurance. Full games only.
};

// Same values as bj::Mode and bj::Outcome.
enum class Mode : std::uint8_t { watching, playing, away };
enum Outcome : int { lost = 1, pushed = 2, won = 4 };

struct Participant {
    Mode mode;
    bool exited;
    std::uint8_t prior, spots;
    std::int32_t wait, search;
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
BJ_HOT int decide(const Game& game, int code, const Running<Counts>& running, int count, int dealt) {
    if (code < first_choice) return code;
    const auto* limits = at<std::int32_t>(game, game.limits);
    for (const auto* choice = at<Choice>(game, game.choices) + (code - first_choice);; ++choice) {
        if (choice->limit < 0) return choice->action;
        if ((running.value[count] >= limits[choice->limit + dealt]) != (choice->below != 0)) return choice->action;
    }
}

template<bool Full, int Counts, class Cards>
BJ_HOT Status play_hands(const Game& game, Cards& cards, Running<Counts>& running, const Player& player,
                            int upcard, Hand* hands, int& hand_count, bool& any_stood, Spot& spot) {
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

            if constexpr (Full) {
                if (legal) ++spot.actions[action == hit ? 0 : action == stand ? 1 : action == double_down ? 2 : action == split ? 3 : 4];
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

BJ_SHARED void natural_loss(const Game& game, const Hand& hand, Spot& spot) {
    if (hand.state == HandState::natural) return;
    spot.net -= hand.state == HandState::surrendered ? game.scale / 2 : game.scale;
}

// American peek. Plays the listed seats. The hole card counts only once it is turned over.
// Cards supplies draw() and dealt(), and exhausted() once a draw could not be met.
template<bool Full, int Counts, class Cards>
BJ_HOT Status play_round(const Game& game, Cards& cards, Running<Counts>& running,
                            const std::int32_t* active, int active_count, Spot* spots) {
    const auto* tags = at<std::int32_t>(game, game.tags);
    Hand hands[max_seats][max_hands];
    int hand_count[max_seats];
    const auto seat_at = [&](int i) { return Full ? active[i] : i; };
    const auto draw = [&] {
        const int card = cards.draw();
        running.expose(tags, card);
        return card;
    };

    for (int i = 0; i < active_count; ++i) {
        const int seat = seat_at(i);
        const int card = draw();
        hands[seat][0] = {static_cast<std::uint8_t>(card & 15), static_cast<std::uint8_t>((card & 15) == 1), 1,
                          static_cast<std::uint8_t>(card), 0, false, false, HandState::live, -1, game.scale};
        hand_count[seat] = 1;
        if constexpr (Full) spots[seat] = {};
        else spots[seat].net = spots[seat].splits = 0;
    }
    Hand dealer{};
    const int upcard = draw();
    dealer.add(upcard);
    const int up = upcard & 15;
    for (int i = 0; i < active_count; ++i) {
        auto& hand = hands[seat_at(i)][0];
        const int card = draw();
        hand.second = static_cast<std::uint8_t>(card);
        hand.add(card);
        if (hand.total() == 21) hand.state = HandState::natural;
    }
    const int hole = cards.draw();
    dealer.add(hole);
    const bool dealer_natural = dealer.total() == 21;

    if (up == 1 && game.insurance) {
        for (int i = 0; i < active_count; ++i) {
            const int seat = seat_at(i);
            const auto& hand = hands[seat][0];
            if (game.naturals_only && hand.state != HandState::natural) continue;
            const auto& player = game.player[game.seat[seat].player];
            const int code = at<std::uint16_t>(game, player.insurance)[hand.soft() * 22 + hand.total()];
            const int action = decide(game, code, running, player.insurance_count, cards.dealt());
            if (!action) return Status::no_action;
            if (action == accept) {
                spots[seat].net = dealer_natural ? game.scale : -(game.scale / 2);
                if constexpr (Full) ++spots[seat].actions[5];
            }
        }
    }
    if (game.early_upcards >> up & 1) {
        for (int i = 0; i < active_count; ++i) {
            const int seat = seat_at(i);
            auto& hand = hands[seat][0];
            if (hand.state == HandState::natural) continue;
            const auto& player = game.player[game.seat[seat].player];
            const int code = at<std::uint16_t>(game, player.early)[up * offer_cells + hand.soft() * 22 + hand.total()];
            const int action = decide(game, code, running, player.play_count, cards.dealt());
            if (!action) return Status::no_action;
            if (action == accept) {
                hand.state = HandState::surrendered;
                if constexpr (Full) ++spots[seat].actions[4];
            }
        }
    }

    if (dealer_natural) {
        running.expose(tags, hole);
        for (int i = 0; i < active_count; ++i) natural_loss(game, hands[seat_at(i)][0], spots[seat_at(i)]);
        return cards.exhausted() ? Status::exhausted : Status::ok;
    }

    bool any_stood = false;
    for (int i = 0; i < active_count; ++i) {
        const int seat = seat_at(i);
        const auto status = play_hands<Full>(game, cards, running, game.player[game.seat[seat].player], up,
                                             hands[seat], hand_count[seat], any_stood, spots[seat]);
        if (status != Status::ok) return cards.exhausted() ? Status::exhausted : status;
    }
    if (any_stood) {
        running.expose(tags, hole);
        while (dealer.total() < 17 || (dealer.total() == 17 && dealer.soft() && game.soft17)) dealer.add(draw());
    }
    if (cards.exhausted()) return Status::exhausted;

    const int dealer_total = dealer.total();
    for (int i = 0; i < active_count; ++i) {
        const int seat = seat_at(i);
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

// Decides what a player does before the next round. Returns whether they ask for a shuffle.
template<int Counts>
BJ_SHARED bool take_seat(const Game& game, const Policy& policy, const Running<Counts>& running, int dealt,
                         Participant& player) {
    player.spots = 0;
    const int prior = player.prior;
    player.prior = 0;
    if (player.mode == Mode::away) return false;
    const auto* gates = at<std::uint16_t>(game, policy.gates) +
        at<std::uint16_t>(game, policy.bands)[dealt] * gate_count;
    const auto passes = [&](Gate gate) { return decide(game, gates[gate], running, policy.count, dealt) == yes; };

    if (player.mode == Mode::watching) {
        if (passes(abandon_gate)) {
            player.mode = Mode::away;
            player.search = policy.search_rounds;
            return false;
        }
        if (player.wait || (player.exited && !policy.allow_return) ||
            (policy.last_entry >= 0 && dealt > policy.last_entry) || !passes(enter_gate)) return false;
        player.mode = Mode::playing;
    } else if (prior && !(prior & policy.blocked_outcomes) && passes(leave_gate)) {
        player.mode = passes(abandon_gate) ? Mode::away : Mode::watching;
        if (player.mode == Mode::away) player.search = policy.search_rounds;
        player.wait = policy.wait_rounds;
        player.exited = true;
        return policy.shuffle_on_exit != 0;
    }
    player.spots = passes(second_gate) ? 2 : 1;
    return false;
}

// Plays one shoe. After each round the sink receives round(cards dealt, counts before the bet,
// participants, spots by seat). Full games end with finish(participants), others pass none.
template<int Counts, bool Full, class Cards, class Sink>
BJ_SHARED Status play_shoe(const Game& game, Cards& cards, Sink& sink) {
    Running<Counts> running;
    for (int i = 0; i < Counts; ++i) running.value[i] = game.initial[i];
    for (int i = 0; i < game.burns; ++i) {
        const int card = cards.draw();
        if (game.expose_burns) running.expose(at<std::int32_t>(game, game.tags), card);
    }

    Participant players[max_seats];
    if constexpr (Full) {
        for (int i = 0; i < game.players; ++i)
            players[i] = {game.policy[i].initially_playing ? Mode::playing : Mode::watching, false, 0, 0, 0, 0};
    }
    std::int32_t active[max_seats];
    int active_count = game.seats;
    for (int seat = 0; seat < game.seats; ++seat) active[seat] = seat;

    Spot spots[max_seats];
    for (int round = 0; game.fixed_rounds ? round < game.fixed_rounds : cards.dealt() < game.stop; ++round) {
        const int depth = cards.dealt();
        if (depth == game.size) return Status::exhausted;
        if constexpr (Full) {
            bool shuffle = false;
            for (int i = 0; i < game.players; ++i) shuffle |= take_seat(game, game.policy[i], running, depth, players[i]);
            active_count = 0;
            for (int seat = 0; seat < game.seats && !shuffle; ++seat)
                if (players[game.seat[seat].player].spots >= game.seat[seat].slot) active[active_count++] = seat;
            if (!active_count) {
                if (!round) return Status::empty_table;
                break;
            }
        }
        const auto before = running;
        const auto status = play_round<Full>(game, cards, running, active, active_count, spots);
        if (status != Status::ok) return status;
        sink.round(depth, before.value, Full ? players : nullptr, spots);
        if constexpr (Full) {
            for (int i = 0; i < active_count; ++i) {
                const int net = spots[active[i]].net;
                players[game.seat[active[i]].player].prior |= static_cast<std::uint8_t>(net < 0 ? lost : net > 0 ? won : pushed);
            }
            for (int i = 0; i < game.players; ++i) {
                auto& player = players[i];
                if (player.mode == Mode::watching && player.wait) --player.wait;
                if (player.mode == Mode::away && player.search) --player.search;
            }
        }
    }
    if constexpr (Full) sink.finish(players);
    return Status::ok;
}

} // namespace bj::fast
