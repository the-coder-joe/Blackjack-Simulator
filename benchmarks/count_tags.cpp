// MSVC x64: cl /O2 /EHsc /std:c++20 count_tags.cpp
// Compare the same six-deck Hi-Lo deals, including a delayed hole-card reveal.
#include <algorithm>
#include <array>
#include <bit>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <random>
#include <type_traits>

struct Face { uint8_t bits; };
struct Tagged { uint8_t bits; int8_t tag; };
static_assert(sizeof(Face) == 1 && sizeof(Tagged) == 2);
using Tags = std::array<int8_t, 256>;
constexpr int trials = 9, shoes = 50000, dealt = 234;

template<class Card>
uint64_t simulate(const Tags& tags, bool shuffle, unsigned seed) {
    std::array<Card, 312> shoe;
    int n = 0;
    for (int deck = 0; deck < 6; ++deck)
        for (int rank = 1; rank <= 13; ++rank)
            for (int suit = 0; suit < 4; ++suit) {
                auto v = std::min(rank, 10);
                uint8_t bits = ((rank - v) << 6) | (suit << 4) | v;
                if constexpr (std::is_same_v<Card, uint16_t>)
                    shoe[n++] = bits | (uint16_t(uint8_t(tags[bits])) << 8);
                else if constexpr (sizeof(Card) == 2) shoe[n++] = {bits, tags[bits]};
                else shoe[n++] = {bits};
            }
    std::mt19937 rng(seed);
    auto mix = [&] {
        for (int i = 311; i > 0; --i)
            std::swap(shoe[i], shoe[std::uniform_int_distribution<int>(0, i)(rng)]);
    };
    mix();
    uint64_t checksum = 0;
    for (int s = 0; s < shoes; ++s) {
        if (shuffle) mix();
        int rc = 0;
        auto expose = [&](Card c) {
            if constexpr (std::is_same_v<Card, uint16_t>) {
                rc += std::bit_cast<int8_t>(uint8_t(c >> 8));
                checksum += (rc + 312) * (c & 15);
            } else {
                if constexpr (sizeof(Card) == 2) rc += c.tag;
                else rc += tags[c.bits];
                checksum += (rc + 312) * (c.bits & 15);
            }
        };
        // Rotate the starting index in the read-only test to vary the sequence.
        int start = shuffle ? 0 : s % 79;
        for (int i = start; i < start + dealt; i += 6) {
            expose(shoe[i]); expose(shoe[i+1]); expose(shoe[i+2]);
            expose(shoe[i+4]); expose(shoe[i+3]); expose(shoe[i+5]);
        }
    }
    return checksum;
}

int main() {
    Tags tags{};
    for (int i = 0; i < 256; ++i) {
        int v = i & 15;
        tags[i] = (v >= 2 && v <= 6) - (v == 1 || v == 10);
    }
    for (bool shuffle : {false, true}) {
        std::array<double, trials> times[3]{};
        for (int t = 0; t <= trials; ++t) {
            uint64_t sums[3]{};
            for (int turn = 0; turn < 3; ++turn) {
                int k = (turn + t) % 3;
                using Clock = std::chrono::steady_clock;
                auto begin = Clock::now();
                sums[k] = k == 2 ? simulate<uint16_t>(tags, shuffle, t)
                            : k ? simulate<Tagged>(tags, shuffle, t)
                            : simulate<Face>(tags, shuffle, t);
                double ms = std::chrono::duration<double, std::milli>(Clock::now()-begin).count();
                if (t) times[k][t-1] = ms;
            }
            if (sums[0] != sums[1] || sums[0] != sums[2]) return 1;
        }
        for (auto& series : times) std::sort(series.begin(), series.end());
        std::printf("%s median ms: lookup %.2f embedded %.2f packed %.2f\n",
            shuffle ? "shuffle + expose" : "expose", times[0][trials/2], times[1][trials/2], times[2][trials/2]);
    }
}
