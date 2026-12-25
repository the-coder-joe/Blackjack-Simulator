#pragma once

#include <bit>
#include <cstdint>
#include <limits>
#include <stdexcept>

namespace bj {

// Two's-complement value with the same limbs as the v2 moment output.
struct Wide {
    std::uint64_t low;
    std::int64_t high;
    bool operator==(const Wide&) const = default;
};

namespace exact_detail {

inline constexpr auto sign_bit = std::uint64_t{1} << 63;

struct UnsignedWide {
    std::uint64_t low;
    std::uint64_t high;
};

inline constexpr UnsignedWide negate(UnsignedWide value) {
    return {std::uint64_t{0} - value.low, ~value.high + (value.low == 0)};
}

inline constexpr UnsignedWide magnitude(Wide value) {
    const UnsignedWide bits{value.low, static_cast<std::uint64_t>(value.high)};
    return value.high < 0 ? negate(bits) : bits;
}

inline constexpr std::uint64_t magnitude(std::int64_t value) {
    const auto bits = static_cast<std::uint64_t>(value);
    return value < 0 ? std::uint64_t{0} - bits : bits;
}

inline constexpr UnsignedWide multiply_limbs(std::uint64_t left, std::uint64_t right) {
    // Each 32-by-32 partial product and its incoming carry fit in 64 bits.
    constexpr std::uint64_t word_mask = 0xffffffff;
    const auto left_low = left & word_mask;
    const auto left_high = left >> 32;
    const auto right_low = right & word_mask;
    const auto right_high = right >> 32;
    const auto low_product = left_low * right_low;
    const auto cross = left_high * right_low + (low_product >> 32);
    const auto middle = left_low * right_high + (cross & word_mask);
    return {(middle << 32) | (low_product & word_mask),
            left_high * right_high + (cross >> 32) + (middle >> 32)};
}

inline constexpr UnsignedWide multiply_unsigned(UnsignedWide left, std::uint64_t right) {
    auto result = multiply_limbs(left.low, right);
    if (left.high != 0) {
        const auto upper = multiply_limbs(left.high, right);
        if (upper.high != 0 || upper.low > std::numeric_limits<std::uint64_t>::max() - result.high)
            throw std::overflow_error("Exact product exceeds signed 128-bit range");
        result.high += upper.low;
    }
    return result;
}

inline constexpr Wide signed_product(UnsignedWide value, bool negative) {
    // The negative range has room for one extra magnitude, exactly 2^127.
    if (value.high >= sign_bit && (!negative || value.high != sign_bit || value.low != 0))
        throw std::overflow_error("Exact product exceeds signed 128-bit range");
    const auto bits = negative ? negate(value) : value;
    return {bits.low, std::bit_cast<std::int64_t>(bits.high)};
}

inline constexpr bool fits_signed64(Wide value) {
    return (value.high == 0 && value.low < sign_bit) || (value.high == -1 && value.low >= sign_bit);
}

} // namespace exact_detail

inline constexpr Wide widen(std::int64_t value) {
    return {static_cast<std::uint64_t>(value), value < 0 ? -1 : 0};
}

inline constexpr Wide checked_add(Wide left, Wide right) {
    const auto low = left.low + right.low;
    const auto high_bits = static_cast<std::uint64_t>(left.high) + static_cast<std::uint64_t>(right.high)
        + (low < left.low);
    const auto high = std::bit_cast<std::int64_t>(high_bits);
    if ((left.high < 0) == (right.high < 0) && (left.high < 0) != (high < 0))
        throw std::overflow_error("Exact sum exceeds signed 128-bit range");
    return {low, high};
}

inline constexpr Wide checked_mul(Wide left, std::int64_t right) {
    const auto product = exact_detail::multiply_unsigned(exact_detail::magnitude(left), exact_detail::magnitude(right));
    return exact_detail::signed_product(product, (left.high < 0) != (right < 0));
}

inline constexpr std::int64_t narrow(Wide value) {
    if (!exact_detail::fits_signed64(value))
        throw std::overflow_error("Exact value exceeds signed 64-bit range");
    return std::bit_cast<std::int64_t>(value.low);
}

inline constexpr std::int64_t checked_add(std::int64_t left, std::int64_t right) {
    constexpr auto min = std::numeric_limits<std::int64_t>::min();
    constexpr auto max = std::numeric_limits<std::int64_t>::max();
    if ((right > 0 && left > max - right) || (right < 0 && left < min - right))
        throw std::overflow_error("Exact sum exceeds signed 64-bit range");
    return left + right;
}

inline constexpr std::int64_t checked_mul(std::int64_t left, std::int64_t right) {
    return narrow(checked_mul(widen(left), right));
}

inline constexpr int moment_width(std::int64_t spot_bound, std::uint64_t observations, int degree) {
    if (spot_bound < 0 || degree < 1)
        throw std::invalid_argument("Moment width requires a nonnegative spot bound and positive degree");

    // Both spots share the bound, so all mixed moments of a degree use the same limit.
    // The power must fit even for a zero observation bound.
    auto power = widen(spot_bound);
    for (int exponent = 1; spot_bound > 1 && exponent < degree; ++exponent)
        power = checked_mul(power, spot_bound);
    const auto sum = exact_detail::signed_product(
        exact_detail::multiply_unsigned(exact_detail::magnitude(power), observations), false);
    return exact_detail::fits_signed64(power) && exact_detail::fits_signed64(sum) ? 64 : 128;
}

} // namespace bj
