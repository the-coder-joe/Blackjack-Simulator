#pragma once

#include <cstddef>
#include <cstdint>
#include <memory>
#include <vector>

namespace bj {

struct HistogramEntry {
    std::uint32_t bucket;
    std::int64_t x;
    std::int64_t y;
    std::uint64_t frequency;

    bool operator==(const HistogramEntry&) const = default;
};

// Worker-local exact joint distribution, with a compiled collection cell as its bucket.
class Histogram {
public:
    explicit Histogram(std::size_t budget_bytes);
    ~Histogram();

    // Minimum budget that can hold the first outcome. An empty histogram allocates nothing.
    static std::size_t minimum_budget_bytes() noexcept;

    // Throws std::length_error on budget exhaustion and std::overflow_error on frequency overflow.
    void add(std::uint32_t bucket, std::int64_t x, std::int64_t y);
    // Caller-owned output sorted by bucket, x and y.
    std::vector<HistogramEntry> entries() const;
    void reset() noexcept;
    // Allocation payload for retained pages and the index, excluding the object and export.
    std::size_t bytes() const noexcept { return bytes_; }

private:
    struct Page;
    static constexpr std::size_t initial_index_size = 4;

    static Page*& find_slot(Page** index, std::size_t size, std::uint32_t bucket,
                            std::int64_t x_base, std::int64_t y_base) noexcept;
    void prepare_index();

    std::size_t budget_;
    std::size_t bytes_ = 0;
    std::size_t index_size_ = 0;
    std::size_t active_pages_ = 0;
    std::size_t occupied_entries_ = 0;
    std::unique_ptr<Page*[]> index_;
    std::unique_ptr<Page> pages_;
    Page* next_free_ = nullptr;
};

} // namespace bj
