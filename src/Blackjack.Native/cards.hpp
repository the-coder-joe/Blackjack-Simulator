#pragma once

#include <array>
#include <bit>
#include <cstdint>
#include <stdexcept>
#include <vector>

namespace bj {

class Card {
public:
    static constexpr int face_count = 52;

    constexpr Card() = default;

    // Faces are rank-major, with clubs, diamonds, hearts and spades in that order.
    static constexpr Card from_face(int face) {
        if (face < 0 || face >= face_count) {
            throw std::out_of_range("card face must be between 0 and 51");
        }
        const int rank = face / 4 + 1;
        const int value = rank <= 10 ? rank : 10;
        const int suit = face % 4;
        return Card(static_cast<std::uint8_t>(((rank - value) << 6) | (suit << 4) | value));
    }

    constexpr int face() const noexcept { return (rank() - 1) * 4 + suit(); }
    constexpr int rank() const noexcept { return value() + (bits_ >> 6); }
    constexpr int suit() const noexcept { return (bits_ >> 4) & 3; }
    constexpr bool red() const noexcept { return suit() == 1 || suit() == 2; }
    constexpr int value() const noexcept { return bits_ & 15; }
    constexpr std::uint8_t bits() const noexcept { return bits_; }
    constexpr bool operator==(const Card&) const = default;

private:
    explicit constexpr Card(std::uint8_t bits) : bits_(bits) {}

    std::uint8_t bits_ = 1;
};

static_assert(sizeof(Card) == 1);

class Hand {
public:
    static constexpr int capacity = 21;

    void add(Card card);
    void clear() noexcept;

    int size() const noexcept { return count_; }
    int total() const noexcept { return low_total_ + (soft() ? 10 : 0); }
    bool soft() const noexcept { return aces_ != 0 && low_total_ <= 11; }
    Card operator[](int index) const;

private:
    std::array<Card, capacity> cards_;
    std::uint8_t count_ = 0;
    std::uint8_t low_total_ = 0;
    std::uint8_t aces_ = 0;
};

class Stream {
public:
    static constexpr std::uint32_t version = 1;

    Stream(std::uint64_t seed, std::uint64_t stream_id);
    std::uint64_t seed() const noexcept { return seed_; }
    std::uint64_t stream_id() const noexcept { return increment_ >> 1; }
    std::uint32_t next() noexcept;

private:
    std::uint64_t seed_;
    std::uint64_t state_ = 0;
    std::uint64_t increment_;
};

inline std::uint32_t Stream::next() noexcept {
    const auto previous = state_;
    state_ = previous * 6364136223846793005ULL + increment_;
    const auto mixed = static_cast<std::uint32_t>(((previous >> 18) ^ previous) >> 27);
    return std::rotr(mixed, static_cast<int>(previous >> 59));
}

// Unbiased choices from a pool of 3 to 416 cards. See Shuffle.md.
inline constexpr std::uint64_t word_range = std::uint64_t{1} << 32;

inline constexpr auto triple_thresholds = [] {
    std::array<std::uint32_t, 417> thresholds{};
    for (std::uint64_t pool = 3; pool <= 416; ++pool) {
        const auto tuples = pool * (pool - 1) * (pool - 2);
        thresholds[pool] = static_cast<std::uint32_t>(word_range % tuples);
    }
    return thresholds;
}();

inline std::array<int, 3> select_triple(Stream& stream, std::uint32_t pool) noexcept {
    std::array<int, 3> indices{};
    std::uint32_t remainder;
    do {
        remainder = stream.next();
        for (std::uint32_t index = 0; index < indices.size(); ++index) {
            const auto product = std::uint64_t{remainder} * (pool - index);
            indices[index] = static_cast<int>(product >> 32);
            remainder = static_cast<std::uint32_t>(product);
        }
    } while (remainder < triple_thresholds[pool]);
    return indices;
}

inline int select_single(Stream& stream, std::uint32_t pool) noexcept {
    const auto threshold = word_range % pool;
    std::uint64_t product;
    do {
        product = std::uint64_t{stream.next()} * pool;
    } while (static_cast<std::uint32_t>(product) < threshold);
    return static_cast<int>(product >> 32);
}

enum class CardZone : std::uint8_t { shoe, player, dealer, burn, discard };

struct CardLocation {
    CardZone zone = CardZone::shoe;
    int seat = -1;
    int hand = -1;

    bool operator==(const CardLocation&) const = default;
};

class Shoe {
public:
    static constexpr int max_decks = 8;
    static constexpr std::uint32_t shuffle_version = 1;
    static constexpr std::uint32_t template_version = 1;

    // A seeded shoe borrows its batch stream for lazy preparation. Keep the stream
    // alive and finish or abandon the shoe before using that stream for another shoe.
    static Shoe seeded(int decks, Stream& stream, int prepare);
    // A script supplies a prefix of the physical shoe in deal order.
    static Shoe scripted(int decks, std::vector<int> faces);

    Shoe(const Shoe&) = delete;
    Shoe& operator=(const Shoe&) = delete;
    Shoe(Shoe&&) = default;
    Shoe& operator=(Shoe&&) = default;

    int decks() const noexcept { return decks_; }
    int dealt() const noexcept { return dealt_; }
    int prepared() const noexcept { return prepared_; }
    int discarded() const noexcept { return discarded_; }
    int remaining() const noexcept { return decks_ * Card::face_count - dealt_; }

    // Each draw has a stable position equal to dealt() immediately before the draw.
    Card draw(CardLocation destination = {CardZone::discard});
    CardLocation location(int position) const;
    void move(int position, CardLocation destination);
    void discard_all() noexcept;

private:
    static constexpr int capacity = max_decks * Card::face_count;

    Shoe(int decks, Stream& stream, int prepare);
    Shoe(int decks, const std::vector<int>& faces);
    void prepare_next() noexcept;

    std::array<Card, capacity> cards_;
    std::array<CardLocation, capacity> locations_;
    Stream* stream_ = nullptr;
    int decks_;
    int prepared_ = 0;
    int dealt_ = 0;
    int discarded_ = 0;
    int discarded_through_ = 0;
    std::array<int, 3> indices_{};
    int next_index_ = 3;
};

} // namespace bj
