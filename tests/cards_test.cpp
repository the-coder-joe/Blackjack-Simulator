#include "cards.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <stdexcept>
#include <vector>

namespace {

using bj::Card;
using bj::CardLocation;
using bj::CardZone;
using bj::Hand;
using bj::Shoe;
using bj::Stream;

void check(bool condition, const char* message) {
    if (!condition) {
        throw std::runtime_error(message);
    }
}

template<typename Error, typename Operation>
void expect_error(Operation operation, const char* message) {
    try {
        operation();
    } catch (const Error&) {
        return;
    }
    throw std::runtime_error(message);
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
    expect_error<std::out_of_range>([] { Card::from_face(-1); }, "negative face accepted");
    expect_error<std::out_of_range>([] { Card::from_face(52); }, "oversized face accepted");
}

void test_hand() {
    Hand hand;
    check(hand.size() == 0 && hand.total() == 0 && !hand.soft(), "initial hand state");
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
    check(hand[0] == ace_clubs && hand[1] == ace_hearts && hand[2] == nine && hand[3] == ten,
          "hand preserves exact cards in order");
    hand.add(Card::from_face(4));
    check(hand.total() == 23 && !hand.soft(), "scorer reports the actual bust total");
    hand.clear();
    check(hand.size() == 0 && hand.total() == 0 && !hand.soft(), "clear resets hand state");
    expect_error<std::out_of_range>([&] { (void)hand[0]; }, "cleared card still accessible");
    expect_error<std::out_of_range>([&] { (void)hand[-1]; }, "negative hand index accepted");
    for (int index = 0; index < Hand::capacity; ++index) {
        hand.add(ace_clubs);
    }
    expect_error<std::length_error>([&] { hand.add(ten); }, "hand capacity was not enforced");
    check(hand.size() == 21 && hand.total() == 21 && !hand.soft() && hand[20] == ace_clubs,
          "capacity error must leave the hand intact");
    hand.clear();
    hand.add(ten);
    hand.add(ace_hearts);
    check(hand.total() == 21 && hand.soft(), "cleared hand can be used again");
}

void test_script_and_locations() {
    auto shoe = Shoe::scripted(2, {3, 51, 51, 19, 15, 8});
    constexpr CardLocation in_shoe{CardZone::shoe};
    constexpr CardLocation burn{CardZone::burn};
    constexpr CardLocation dealer{CardZone::dealer};
    constexpr CardLocation discard{CardZone::discard};
    constexpr CardLocation first{CardZone::player, 6, 0};
    constexpr CardLocation split{CardZone::player, 6, 1};
    check(shoe.decks() == 2 && shoe.dealt() == 0 && shoe.prepared() == 6 && shoe.remaining() == 104,
          "script preparation and physical depth are independent");
    check(shoe.location(0) == in_shoe && shoe.location(103) == in_shoe, "initial shoe location");
    expect_error<std::out_of_range>([&] { shoe.location(104); }, "outside location accepted");
    expect_error<std::invalid_argument>([&] { shoe.draw(in_shoe); }, "draw into shoe accepted");
    expect_error<std::invalid_argument>([&] { shoe.draw({CardZone::player}); }, "draw without hand accepted");
    expect_error<std::invalid_argument>([&] { shoe.move(0, first); }, "undealt card moved");
    check(shoe.dealt() == 0, "rejected operations must leave depth intact");

    check(shoe.draw(burn).face() == 3 && shoe.location(0) == burn, "script burn");
    check(shoe.draw(first).face() == 51 && shoe.location(1) == first, "script first player card");
    check(shoe.draw(dealer).face() == 51 && shoe.location(2) == dealer, "equal face has its own position");
    check(shoe.draw(first).face() == 19 && shoe.location(3) == first, "script second player card");
    shoe.move(3, split);
    check(shoe.location(3) == split && shoe.location(1) == first && shoe.dealt() == 4,
          "split moves only its selected card without consuming the shoe");
    expect_error<std::invalid_argument>([&] { shoe.move(3, {CardZone::player, 7, 0}); },
                                        "split moved a card to a different spot");
    shoe.move(0, discard);
    check(shoe.location(0) == discard && shoe.discarded() == 1 && shoe.remaining() == 100,
          "burn moves to discard without changing physical depth");
    shoe.discard_all();
    check(shoe.discarded() == 4 && shoe.remaining() == 100 && shoe.location(3) == discard &&
              shoe.location(2) == discard && shoe.location(4) == in_shoe,
          "round cleanup discards dealt cards only");
    expect_error<std::invalid_argument>([&] { shoe.move(3, first); }, "discard moved back onto table");
    check(shoe.draw(dealer).face() == 15 && shoe.location(4) == dealer, "deal after cleanup");
    check(shoe.draw().face() == 8 && shoe.location(5) == discard && shoe.discarded() == 5,
          "immediate discard lands after active cards");
    shoe.discard_all();
    check(shoe.discarded() == 6 && shoe.location(4) == discard, "later cleanup preserves previous discards");
    expect_error<std::out_of_range>([&] { shoe.draw(); }, "short script exhausted silently");
    check(shoe.dealt() == 6 && shoe.remaining() == 98 && shoe.location(6) == in_shoe,
          "failed draw must leave depth and locations intact");

    expect_error<std::invalid_argument>([] { Shoe::scripted(0, {}); }, "invalid deck count accepted");
    expect_error<std::invalid_argument>([] { Shoe::scripted(1, {0, 0}); }, "extra face copy accepted");
    expect_error<std::invalid_argument>([] { Shoe::scripted(1, std::vector<int>(53)); },
                                        "script longer than shoe accepted");
    expect_error<std::out_of_range>([] { Shoe::scripted(1, {52}); }, "invalid scripted face accepted");
}

void test_stream() {
    constexpr std::array<std::uint32_t, 6> expected{
        0xa15c02b7, 0x7b47f409, 0xba1d3330, 0x83d2f293, 0xbfa4784b, 0xcbed606e};
    Stream stream(42, 54);
    for (const auto word : expected) {
        check(stream.next() == word, "PCG32 differs from the published reference stream");
    }
    check(stream.seed() == 42 && stream.stream_id() == 54, "advancing changed stream identity");
    Stream alternate(42, 55);
    check(alternate.next() != expected[0], "logical stream IDs must change the stream");
    constexpr auto stream_limit = std::uint64_t{1} << 63;
    Stream last(42, stream_limit - 1);
    check(last.next() != expected[0], "largest stream ID must remain distinct");
    expect_error<std::invalid_argument>([] { Stream invalid(42, stream_limit); }, "invalid stream ID accepted");
    Stream unchanged(42, 54);
    expect_error<std::invalid_argument>([&] { Shoe::seeded(1, unchanged, -1); }, "negative preparation accepted");
    expect_error<std::invalid_argument>([&] { Shoe::seeded(1, unchanged, 53); }, "too many cards prepared");
    expect_error<std::invalid_argument>([&] { Shoe::seeded(9, unchanged, 0); }, "invalid deck count accepted");
    check(unchanged.next() == expected[0], "rejected seed parameters consumed RNG state");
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
    expect_error<std::out_of_range>([&] { eager.draw(); }, "full seeded shoe exhausted silently");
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

void test_first_card_distribution() {
    Stream stream(20250317, 221);
    std::array<int, Card::face_count> frequencies{};
    for (int iteration = 0; iteration < 52 * 256; ++iteration) {
        auto shoe = Shoe::seeded(6, stream, 0);
        ++frequencies[shoe.draw().face()];
    }
    for (const int count : frequencies) {
        check(count >= 144 && count <= 368, "unexpected first-card frequency in fixed sample");
    }
}

} // namespace

int main() {
    test_cards();
    test_hand();
    test_script_and_locations();
    test_stream();
    test_seeded_replay();
    test_shuffle_reference_and_conservation();
    test_first_card_distribution();
}
