#include "cards.hpp"

#include <bit>
#include <cstddef>
#include <utility>

namespace bj {
namespace {

constexpr int max_pool = Shoe::max_decks * Card::face_count;
constexpr std::uint64_t word_range = std::uint64_t{1} << 32;

constexpr auto canonical_shoe = [] {
    std::array<Card, max_pool> cards{};
    for (int index = 0; index < max_pool; ++index) {
        cards[index] = Card::from_face(index % Card::face_count);
    }
    return cards;
}();

constexpr auto triple_thresholds = [] {
    std::array<std::uint32_t, max_pool + 1> thresholds{};
    for (std::uint64_t pool = 3; pool <= max_pool; ++pool) {
        const auto tuples = pool * (pool - 1) * (pool - 2);
        thresholds[pool] = static_cast<std::uint32_t>(word_range % tuples);
    }
    return thresholds;
}();

int checked_decks(int decks) {
    if (decks < 1 || decks > Shoe::max_decks) {
        throw std::invalid_argument("shoe must have between one and eight decks");
    }
    return decks;
}

std::uint64_t stream_increment(std::uint64_t stream_id) {
    if (stream_id >= (std::uint64_t{1} << 63)) {
        throw std::invalid_argument("stream ID must be less than 2^63");
    }
    return 2 * stream_id + 1;
}

std::array<int, 3> select_triple(Stream& stream, std::uint32_t pool) noexcept {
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

int select_single(Stream& stream, std::uint32_t pool) noexcept {
    const auto threshold = word_range % pool;
    std::uint64_t product;
    do {
        product = std::uint64_t{stream.next()} * pool;
    } while (static_cast<std::uint32_t>(product) < threshold);
    return static_cast<int>(product >> 32);
}

void validate_destination(CardLocation destination) {
    switch (destination.zone) {
    case CardZone::player:
        if (destination.seat >= 0 && destination.hand >= 0) {
            return;
        }
        break;
    case CardZone::dealer:
    case CardZone::burn:
    case CardZone::discard:
        if (destination.seat == -1 && destination.hand == -1) {
            return;
        }
        break;
    case CardZone::shoe:
        break;
    }
    throw std::invalid_argument("invalid drawn card destination");
}

} // namespace

void Hand::add(Card card) {
    if (count_ == capacity) {
        throw std::length_error("hand exceeds its card capacity");
    }
    cards_[count_++] = card;
    low_total_ = static_cast<std::uint8_t>(low_total_ + card.value());
    if (card.rank() == 1) {
        ++aces_;
    }
}

void Hand::clear() noexcept {
    count_ = 0;
    low_total_ = 0;
    aces_ = 0;
}

Card Hand::operator[](int index) const {
    if (index < 0 || index >= count_) {
        throw std::out_of_range("card index is outside the hand");
    }
    return cards_[index];
}

Stream::Stream(std::uint64_t seed, std::uint64_t stream_id)
    : seed_(seed), increment_(stream_increment(stream_id)) {
    next();
    state_ += seed;
    next();
}

std::uint32_t Stream::next() noexcept {
    const auto previous = state_;
    state_ = previous * 6364136223846793005ULL + increment_;
    const auto mixed = static_cast<std::uint32_t>(((previous >> 18) ^ previous) >> 27);
    return std::rotr(mixed, static_cast<int>(previous >> 59));
}

Shoe Shoe::seeded(int decks, Stream& stream, int prepare) {
    return Shoe(decks, stream, prepare);
}

Shoe Shoe::scripted(int decks, std::vector<int> faces) {
    return Shoe(decks, faces);
}

Shoe::Shoe(int decks, Stream& stream, int prepare)
    : cards_(canonical_shoe), stream_(&stream), decks_(checked_decks(decks)) {
    if (prepare < 0 || prepare > remaining()) {
        throw std::invalid_argument("preparation count is outside the shoe");
    }
    while (prepared_ < prepare) {
        prepare_next();
    }
}

Shoe::Shoe(int decks, const std::vector<int>& faces) : decks_(checked_decks(decks)) {
    if (faces.size() > static_cast<std::size_t>(remaining())) {
        throw std::invalid_argument("script exceeds the physical shoe size");
    }
    std::array<int, Card::face_count> copies{};
    int slot = remaining() - 1;
    for (const int face : faces) {
        const Card card = Card::from_face(face);
        if (++copies[face] > decks_) {
            throw std::invalid_argument("script exceeds the available copies of a face");
        }
        cards_[slot--] = card;
    }
    prepared_ = static_cast<int>(faces.size());
}

void Shoe::prepare_next() noexcept {
    const int pool = decks_ * Card::face_count - prepared_;
    constexpr int batch_size = 3;
    int selected;
    if (next_index_ < batch_size) {
        selected = indices_[next_index_++];
    } else if (pool >= batch_size) {
        // Sample fixed groups so preparation boundaries cannot change the deal.
        indices_ = select_triple(*stream_, static_cast<std::uint32_t>(pool));
        selected = indices_[0];
        next_index_ = 1;
    } else {
        selected = select_single(*stream_, static_cast<std::uint32_t>(pool));
    }
    std::swap(cards_[selected], cards_[pool - 1]);
    ++prepared_;
}

Card Shoe::draw(CardLocation destination) {
    validate_destination(destination);
    if (dealt_ == prepared_) {
        if (stream_ == nullptr || remaining() == 0) {
            throw std::out_of_range("shoe exhausted");
        }
        prepare_next();
    }
    const Card card = cards_[remaining() - 1];
    locations_[dealt_++] = destination;
    if (destination.zone == CardZone::discard) {
        ++discarded_;
    }
    return card;
}

CardLocation Shoe::location(int position) const {
    if (position < 0 || position >= decks_ * Card::face_count) {
        throw std::out_of_range("card position is outside the shoe");
    }
    if (position >= dealt_) {
        return {CardZone::shoe};
    }
    if (position < discarded_through_) {
        return {CardZone::discard};
    }
    return locations_[position];
}

void Shoe::move(int position, CardLocation destination) {
    validate_destination(destination);
    const CardLocation source = location(position);
    if (source.zone == CardZone::shoe || source.zone == CardZone::discard) {
        throw std::invalid_argument("only cards on the table can move");
    }
    if (source == destination) {
        return;
    }
    if (destination.zone != CardZone::discard &&
        (source.zone != CardZone::player || destination.zone != CardZone::player ||
         source.seat != destination.seat)) {
        throw std::invalid_argument("moving between hands requires the same player spot");
    }
    locations_[position] = destination;
    if (destination.zone == CardZone::discard) {
        ++discarded_;
    }
}

void Shoe::discard_all() noexcept {
    discarded_through_ = dealt_;
    discarded_ = dealt_;
}

} // namespace bj
