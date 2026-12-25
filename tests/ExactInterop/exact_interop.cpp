#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <numeric>
#include <type_traits>

struct signed_limbs
{
    std::uint64_t low;
    std::int64_t high;
};

static_assert(std::is_standard_layout_v<signed_limbs>);
static_assert(sizeof(signed_limbs) == 16);
static_assert(alignof(signed_limbs) == 8);
static_assert(offsetof(signed_limbs, low) == 0);
static_assert(offsetof(signed_limbs, high) == 8);

constexpr std::uint64_t above_binary64_integer_precision = (std::uint64_t{1} << 53) + 1;
constexpr std::array<signed_limbs, 9> samples{{
    {0, 0},
    {std::numeric_limits<std::uint64_t>::max(), -1},
    {above_binary64_integer_precision, 0},
    {0 - above_binary64_integer_precision, -1},
    {std::numeric_limits<std::uint64_t>::max(), std::numeric_limits<std::int64_t>::max()},
    {0, std::numeric_limits<std::int64_t>::min()},
    {std::uint64_t{1} << 63, 0},
    {0, -1},
    {0, 1},
}};

extern "C" __declspec(dllexport) std::int32_t exact_fixture_layout(
    std::int32_t* bytes, std::int32_t* low_offset, std::int32_t* high_offset)
{
    *bytes = static_cast<std::int32_t>(sizeof(signed_limbs));
    *low_offset = static_cast<std::int32_t>(offsetof(signed_limbs, low));
    *high_offset = static_cast<std::int32_t>(offsetof(signed_limbs, high));
    return static_cast<std::int32_t>(samples.size());
}

extern "C" __declspec(dllexport) std::int32_t exact_fixture_value(
    std::uint32_t index, signed_limbs* value)
{
    if (index >= samples.size())
        return 0;
    *value = samples[index];
    return 1;
}

extern "C" __declspec(dllexport) void exact_fixture_payout(
    std::int32_t* scale, signed_limbs* sum_x, signed_limbs* sum_xx)
{
    constexpr std::int32_t tick_scale = std::lcm(2, 5);
    constexpr std::uint64_t ticks = 6 * (tick_scale / 5);
    *scale = tick_scale;
    *sum_x = {ticks, 0};
    *sum_xx = {ticks * ticks, 0};
}
