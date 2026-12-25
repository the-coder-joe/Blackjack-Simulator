#include "cards.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <stdexcept>
#include <vector>

namespace {

using bj::Card;
using bj::Hand;
using bj::Shoe;
using bj::Stream;

void check(bool condition, const char* message) {
    if (!condition) {
        throw std::runtime_error(message);
    }
}

void test_cards() {
    std::array<bool, 256> seen{};
    for (int rank = 1; rank <= 13; ++rank) {
        for (int suit = 0; suit < 4; ++suit) {
            const int face = (rank - 1) * 4 + suit;
            const int value = std::min(rank, 10);
            const int expected_bits = 64 * (rank - value) + 16 * suit + value;
            const Card card = Card::from_face(face);
            check(card.bits() == expected_bits, "card must match its packed bit pattern");
            check(card.red() == (suit == 1 || suit == 2), "diamonds and hearts are red");
            check(!seen[card.bits()], "face encoding must be unique");
            check(card.face() == face && card.rank() == rank && card.suit() == suit &&
                      card.value() == value,
                  "face and packed code must represent the same card");
            seen[card.bits()] = true;
        }
    }
}

void test_hand() {
    Hand hand;
    const Card ace_clubs = Card::from_face(0);
    const Card ace_hearts = Card::from_face(2);
    const Card nine = Card::from_face(32);
    const Card ten = Card::from_face(36);
    hand.add(ace_clubs);
    check(hand.total() == 11 && hand.soft(), "single ace is soft 11");
    hand.add(ace_hearts);
    check(hand.total() == 12 && hand.soft(), "two aces are soft 12");
    hand.add(nine);
    check(hand.total() == 21 && hand.soft(), "two aces and nine are soft 21");
    hand.add(ten);
    check(hand.total() == 21 && !hand.soft(), "extra ten makes the hand hard");
    hand.add(Card::from_face(4));
    check(hand.total() == 23 && !hand.soft(), "scorer reports the actual bust total");
    hand.clear();
    check(hand.size() == 0 && hand.total() == 0 && !hand.soft(), "clear resets hand state");
    for (int index = 0; index < Hand::capacity; ++index) {
        hand.add(ace_clubs);
    }
    check(hand.size() == 21 && hand.total() == 21 && !hand.soft() && hand[20] == ace_clubs,
          "a hand of 21 aces is hard 21");
    hand.clear();
    hand.add(ten);
    hand.add(ace_hearts);
    check(hand.total() == 21 && hand.soft(), "cleared hand can be used again");
}

void test_stream() {
    constexpr std::array<std::uint32_t, 6> expected{
        0xa15c02b7, 0x7b47f409, 0xba1d3330, 0x83d2f293, 0xbfa4784b, 0xcbed606e};
    Stream stream(42, 54);
    for (const auto word : expected) {
        check(stream.next() == word, "PCG32 differs from the published reference stream");
    }
}

// Reference each group by reducing a single 64-bit product and decoding its
// quotient, independently of the successive low-word multiplications.
std::vector<int> reference_deal(int decks, Stream& stream, int& rejected) {
    constexpr auto word_range = std::uint64_t{1} << 32;
    int pool = decks * Card::face_count;
    std::vector<int> cards(pool);
    for (int index = 0; index < pool; ++index) {
        cards[index] = index % Card::face_count;
    }
    while (pool >= 3) {
        const auto tuples = static_cast<std::uint64_t>(pool) * (pool - 1) * (pool - 2);
        auto scaled = std::uint64_t{stream.next()} * tuples;
        while (scaled % word_range < word_range % tuples) {
            ++rejected;
            scaled = std::uint64_t{stream.next()} * tuples;
        }
        const auto quotient = scaled / word_range;
        const auto leading = quotient / (pool - 2);
        const std::array indices{leading / (pool - 1), leading % (pool - 1), quotient % (pool - 2)};
        for (const auto index : indices) {
            std::swap(cards[--pool], cards[index]);
        }
    }
    while (pool > 0) {
        const auto index = std::uint64_t{stream.next()} * pool / word_range;
        std::swap(cards[--pool], cards[index]);
    }
    std::reverse(cards.begin(), cards.end());
    return cards;
}

void test_seeded_replay() {
    constexpr std::array<int, 18> expected{46, 25, 12, 16, 42, 40, 1, 18, 37,
                                           18, 41, 2, 30, 32, 6, 14, 41, 16};
    Stream eager_stream(42, 54);
    Stream lazy_stream(42, 54);
    Stream partial_triple_stream(42, 54);
    auto eager = Shoe::seeded(6, eager_stream, 234);
    auto lazy = Shoe::seeded(6, lazy_stream, 0);
    auto partial_triple = Shoe::seeded(6, partial_triple_stream, 235);
    check(eager.prepared() == 234 && eager.remaining() == 312 && eager.dealt() == 0,
          "eager preparation must not consume cards");
    check(lazy.prepared() == 0 && partial_triple.prepared() == 235, "exact preparation boundaries");
    for (int index = 0; index < 312; ++index) {
        const auto card = eager.draw();
        check(card == lazy.draw() && card == partial_triple.draw(), "preparation changed deal order");
        if (index < static_cast<int>(expected.size())) {
            check(card.face() == expected[index], "fixed seeded deal changed");
        }
        if (index == 232) {
            check(eager.remaining() == 79 && eager.prepared() == 234, "before the cut");
        }
        if (index == 234) {
            check(eager.remaining() == 77 && eager.prepared() == 235, "lazy extension through the cut");
        }
    }
    check(eager.remaining() == 0 && eager.prepared() == 312 && eager.discarded() == 312,
          "full seeded shoe consumed once");
    constexpr std::uint32_t next_word = 0x22acc9e6;
    check(eager_stream.next() == next_word && lazy_stream.next() == next_word &&
              partial_triple_stream.next() == next_word,
          "replay must continue with the same batch stream state after a complete shoe");
}

void test_shuffle_reference_and_conservation() {
    int rejected = 0;
    for (const int decks : {1, 2, 4, 6, 8}) {
        Stream actual_stream(81034, decks);
        Stream reference_stream(81034, decks);
        for (int iteration = 0; iteration < 24; ++iteration) {
            const auto reference = reference_deal(decks, reference_stream, rejected);
            const int prepare = iteration * 3 + iteration % 3;
            auto shoe = Shoe::seeded(decks, actual_stream, std::min(prepare, decks * Card::face_count));
            std::array<int, Card::face_count> frequencies{};
            for (const int face : reference) {
                const Card card = shoe.draw();
                check(card.face() == face, "shuffle differs from the wide-integer reference");
                ++frequencies[card.face()];
            }
            check(shoe.dealt() == decks * Card::face_count && shoe.remaining() == 0,
                  "seeded shoe did not consume each position once");
            for (const int count : frequencies) {
                check(count == decks, "shuffle failed to conserve a face");
            }
        }
        check(actual_stream.next() == reference_stream.next(), "stream state drift across shoes");
    }
    check(rejected > 0, "test did not exercise rejection of a complete triple");
}
} // namespace

int main() {
    test_cards();
    test_hand();
    test_stream();
    test_seeded_replay();
    test_shuffle_reference_and_conservation();
}
