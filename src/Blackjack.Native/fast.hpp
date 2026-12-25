#pragma once

#include "fast_round.hpp"
#include "table.hpp"

#include <algorithm>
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
        while (prepared_ < game_.stop) prepare();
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

struct RecordPlan {
    int player;
    bool counting;
    std::uint32_t rows;
    // Row for a one-spot bet at this depth and count snapshot.
    std::function<std::uint32_t(int depth, const std::optional<CountSnapshot>&)> row;
};

// Empty when the game needs the general engine. Never an error for a valid table.
std::shared_ptr<const Block> compile(const TablePlan& table, const std::vector<RecordPlan>& records);

struct Row {
    std::uint64_t rounds, splits;
    std::int64_t x, xx;
};

// Worker-local totals. The caller must have checked that every total fits.
class Tally {
public:
    explicit Tally(std::shared_ptr<const Block> block);
    std::uint64_t run(Stream& stream, std::uint64_t shoes);
    // Calls visit(row, totals) in row order, then clears that record.
    template<class Visit>
    void take(int record, Visit&& visit) {
        const auto& r = block_->game().record[record];
        for (std::uint32_t i = 0; i < r.rows; ++i) {
            auto& row = rows_[r.first_row + i];
            if (!row.rounds) continue;
            visit(i, row);
            row = {};
        }
    }
    void reset() { std::fill(rows_.begin(), rows_.end(), Row{}); }

private:
    template<int Counts>
    std::uint64_t run(Stream& stream, std::uint64_t shoes);

    std::shared_ptr<const Block> block_;
    std::vector<Row> rows_;
};

[[noreturn]] void fail(Status status);

} // namespace bj::fast
