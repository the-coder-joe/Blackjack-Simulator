#include "histogram.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <stdexcept>
#include <tuple>
#include <utility>

namespace bj {
namespace {

std::uint64_t mix(std::uint64_t value) noexcept {
    value = (value ^ (value >> 30)) * 0xbf58476d1ce4e5b9ULL;
    value = (value ^ (value >> 27)) * 0x94d049bb133111ebULL;
    return value ^ (value >> 31);
}

} // namespace

struct Histogram::Page {
    std::unique_ptr<Page> next;
    std::int64_t x_base;
    std::int64_t y_base;
    std::uint32_t bucket;
    std::array<std::uint64_t, 4> frequencies;
};

Histogram::Histogram(std::size_t budget_bytes) : budget_(budget_bytes) {}

Histogram::~Histogram() {
    // Unlink before destroying each page so the chain does not recurse on destruction.
    while (pages_) {
        auto page = std::move(pages_);
        pages_ = std::move(page->next);
    }
}

std::size_t Histogram::minimum_budget_bytes() noexcept {
    return sizeof(Page) + initial_index_size * sizeof(Page*);
}

Histogram::Page*& Histogram::find_slot(Page** index, std::size_t size, std::uint32_t bucket,
                                       std::int64_t x_base, std::int64_t y_base) noexcept {
    const auto hash = mix(mix(bucket) ^ static_cast<std::uint64_t>(x_base));
    const auto mask = size - 1;
    auto slot = static_cast<std::size_t>(mix(hash ^ static_cast<std::uint64_t>(y_base))) & mask;
    while (auto* page = index[slot]) {
        if (page->bucket == bucket && page->x_base == x_base && page->y_base == y_base) {
            break;
        }
        slot = (slot + 1) & mask;
    }
    return index[slot];
}

void Histogram::prepare_index() {
    const auto page_bytes = next_free_ ? std::size_t{0} : sizeof(Page);
    // Keep one in four index slots empty to bound the load factor.
    if (index_size_ != 0 && active_pages_ < index_size_ - index_size_ / 4) {
        if (page_bytes > budget_ - bytes_) {
            throw std::length_error("joint histogram memory budget exhausted");
        }
        return;
    }

    const auto new_size = index_size_ == 0 ? initial_index_size : index_size_ * 2;
    if (new_size > (budget_ - bytes_) / sizeof(Page*)) {
        throw std::length_error("joint histogram memory budget exhausted growing page index");
    }
    const auto new_bytes = new_size * sizeof(Page*);
    const auto retained_bytes = bytes_ - index_size_ * sizeof(Page*);
    if (page_bytes > budget_ - retained_bytes - new_bytes) {
        throw std::length_error("joint histogram memory budget exhausted");
    }

    // Both index arrays count against the budget until the rehash completes.
    auto index = std::make_unique<Page*[]>(new_size);
    for (std::size_t i = 0; i < index_size_; ++i) {
        if (auto* page = index_[i]) {
            find_slot(index.get(), new_size, page->bucket, page->x_base, page->y_base) = page;
        }
    }
    index_ = std::move(index);
    index_size_ = new_size;
    bytes_ = retained_bytes + new_bytes;
}

void Histogram::add(std::uint32_t bucket, std::int64_t x, std::int64_t y) {
    // Pair adjacent coordinates in each dimension. INT64_MIN is itself even.
    const auto x_offset = static_cast<int>(static_cast<std::uint64_t>(x) & 1);
    const auto y_offset = static_cast<int>(static_cast<std::uint64_t>(y) & 1);
    const auto x_base = x - x_offset;
    const auto y_base = y - y_offset;
    const auto coordinate = static_cast<std::size_t>(2 * x_offset + y_offset);
    if (index_size_ != 0) {
        if (auto* page = find_slot(index_.get(), index_size_, bucket, x_base, y_base)) {
            auto& frequency = page->frequencies[coordinate];
            if (frequency == std::numeric_limits<std::uint64_t>::max()) {
                throw std::overflow_error("joint histogram frequency overflow");
            }
            occupied_entries_ += (frequency == 0);
            ++frequency;
            return;
        }
    }

    prepare_index();
    auto* page = next_free_;
    if (page) {
        next_free_ = page->next.get();
    } else {
        auto allocated = std::make_unique<Page>();
        page = allocated.get();
        allocated->next = std::move(pages_);
        pages_ = std::move(allocated);
        bytes_ += sizeof(Page);
    }
    page->bucket = bucket;
    page->x_base = x_base;
    page->y_base = y_base;
    page->frequencies.fill(0);
    page->frequencies[coordinate] = 1;
    find_slot(index_.get(), index_size_, bucket, x_base, y_base) = page;
    ++active_pages_;
    ++occupied_entries_;
}

std::vector<HistogramEntry> Histogram::entries() const {
    std::vector<HistogramEntry> result;
    result.reserve(occupied_entries_);
    for (const auto* page = pages_.get(); page != next_free_; page = page->next.get()) {
        for (std::size_t coordinate = 0; coordinate < page->frequencies.size(); ++coordinate) {
            if (const auto frequency = page->frequencies[coordinate]) {
                result.push_back({page->bucket, page->x_base + static_cast<std::int64_t>(coordinate / 2),
                                  page->y_base + static_cast<std::int64_t>(coordinate % 2), frequency});
            }
        }
    }
    std::sort(result.begin(), result.end(), [](const HistogramEntry& a, const HistogramEntry& b) {
        return std::tie(a.bucket, a.x, a.y) < std::tie(b.bucket, b.x, b.y);
    });
    return result;
}

void Histogram::reset() noexcept {
    std::fill_n(index_.get(), index_size_, nullptr);
    next_free_ = pages_.get();
    active_pages_ = 0;
    occupied_entries_ = 0;
}

} // namespace bj
