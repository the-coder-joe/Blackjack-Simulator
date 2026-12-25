#pragma once

#include "fast_round.hpp"
#include "table.hpp"

#include <algorithm>
#include <bit>
#include <functional>
#include <memory>
#include <optional>
#include <utility>
#include <vector>

namespace bj::fast {

// Same deals and random stream as Shoe, in whole groups of three.
class Deck {
public:
    explicit Deck(const Game& game, Stream& stream) : stream_(stream), game_(game) {}

    void shuffle() {
        const auto* cards = at<std::uint8_t>(game_, game_.template_cards);
        std::copy(cards, cards + game_.size, cards_);
        prepared_ = dealt_ = 0;
        exhausted_ = false;
        const int ready = game_.fixed_rounds ? 0 : game_.stop;
        while (prepared_ < ready) prepare();
    }
    int draw() {
        if (dealt_ == prepared_) [[unlikely]] {
            if (dealt_ == game_.size) {
                // Any card lets the round finish. Its result is then rejected.
                exhausted_ = true;
                return 10;
            }
            prepare();
        }
        return cards_[game_.size - 1 - dealt_++];
    }
    int dealt() const { return dealt_; }
    bool exhausted() const { return exhausted_; }
    int card(int position) const { return cards_[game_.size - 1 - position]; }

private:
    void prepare() {
        const auto pool = static_cast<std::uint32_t>(game_.size - prepared_);
        if (pool >= 3) {
            const auto selected = select_triple(stream_, pool);
            for (std::uint32_t i = 0; i < 3; ++i) std::swap(cards_[selected[i]], cards_[pool - 1 - i]);
            prepared_ += 3;
        } else {
            std::swap(cards_[select_single(stream_, pool)], cards_[pool - 1]);
            ++prepared_;
        }
    }

    Stream& stream_;
    const Game& game_;
    int prepared_ = 0, dealt_ = 0;
    bool exhausted_ = false;
    std::uint8_t cards_[Shoe::max_decks * Card::face_count];
};

// A compiled game in one contiguous allocation, ready to copy elsewhere.
class Block {
public:
    explicit Block(std::vector<std::uint64_t> words) : words_(std::move(words)) {}
    const Game& game() const { return *reinterpret_cast<const Game*>(words_.data()); }
    std::size_t bytes() const { return words_.size() * sizeof(std::uint64_t); }

private:
    std::vector<std::uint64_t> words_;
};

// Calls play<Counts, Full>() with the narrowest loop that covers the game.
template<class Play>
decltype(auto) dispatch(const Game& game, Play&& play) {
    const auto choose = [&]<bool Full>() -> decltype(auto) {
        switch (game.counts) {
        case 1: return play.template operator()<1, Full>();
        case 2: return play.template operator()<2, Full>();
        case 4: return play.template operator()<4, Full>();
        default: return play.template operator()<8, Full>();
        }
    };
    return game.full ? choose.template operator()<true>() : choose.template operator()<false>();
}

struct RecordPlan {
    int player;
    bool counting, two_spots, higher, signs, actions;
    std::uint32_t slots; // by count and depth
    std::function<std::uint32_t(int depth, const std::optional<CountSnapshot>&)> slot;
};

// Empty when the game needs the general engine. Never an error for a valid table.
std::shared_ptr<const Block> compile(const TablePlan& table, const std::vector<RecordPlan>& records);

// Worker-local totals. The caller must have checked that every total fits.
class Tally {
public:
    explicit Tally(std::shared_ptr<const Block> block);
    std::uint64_t run(Stream& stream, std::uint64_t shoes);
    // Calls visit(row, values by Field) in row order, then clears that record.
    template<class Visit>
    void take(int record, Visit&& visit) {
        const auto& r = block_->game().record[record];
        auto& used = used_[record];
        for (std::size_t word = 0; word < used.size(); ++word) {
            for (; used[word]; used[word] &= used[word] - 1) {
                const auto row = static_cast<std::uint32_t>(word * 64 + std::countr_zero(used[word]));
                auto* values = values_.data() + r.first + std::size_t{row} * r.fields;
                visit(row, static_cast<const std::int64_t*>(values));
                std::fill_n(values, r.fields, 0);
            }
        }
    }
    void reset() {
        for (int i = 0; i < block_->game().records; ++i) take(i, [](std::uint32_t, const std::int64_t*) {});
    }

private:
    template<bool Full>
    struct Recorder;

    std::shared_ptr<const Block> block_;
    std::vector<std::int64_t> values_;
    std::vector<std::vector<std::uint64_t>> used_; // one bit per row
};

[[noreturn]] void fail(Status status);

} // namespace bj::fast
