#include "exact.hpp"

#include <cstdint>
#include <initializer_list>
#include <iostream>
#include <limits>
#include <stdexcept>

namespace {
using namespace bj;

constexpr auto min64 = std::numeric_limits<std::int64_t>::min();
constexpr auto max64 = std::numeric_limits<std::int64_t>::max();
constexpr auto max_unsigned = std::numeric_limits<std::uint64_t>::max();
constexpr auto sign_bit = std::uint64_t{1} << 63;
constexpr Wide min128{0, min64};
constexpr Wide max128{max_unsigned, max64};

void check(bool condition, const char* description) {
    if (!condition)
        throw std::runtime_error(description);
}

template<class Error = std::overflow_error, class Function>
void expect_failure(Function run, const char* description) {
    try {
        run();
    } catch (const Error&) {
        return;
    }
    throw std::runtime_error(description);
}

void conversion_and_narrow_arithmetic() {
    check(widen(min64) == Wide{sign_bit, -1}, "Sign extension of signed 64-bit minimum");
    check(widen(max64) == Wide{sign_bit - 1, 0}, "Widen signed 64-bit maximum");
    check(narrow(widen(min64)) == min64, "Narrow signed 64-bit minimum");
    check(narrow(widen(max64)) == max64, "Narrow signed 64-bit maximum");
    expect_failure([] { narrow(Wide{sign_bit, 0}); }, "Reject 2^63 on narrowing");
    expect_failure([] { narrow(Wide{sign_bit - 1, -1}); }, "Reject -2^63 - 1 on narrowing");

    check(checked_add(min64, max64) == -1, "Add opposing signed 64-bit extrema");
    check(checked_add(min64 + 1, -1) == min64, "Add to signed 64-bit minimum");
    check(checked_add(max64 - 1, 1) == max64, "Add to signed 64-bit maximum");
    expect_failure([] { checked_add(min64, -1); }, "Reject signed 64-bit sum underflow");
    expect_failure([] { checked_add(max64, 1); }, "Reject signed 64-bit sum overflow");

    check(checked_mul(min64, 1) == min64, "Multiply signed 64-bit minimum by one");
    check(checked_mul(min64, 0) == 0, "Multiply signed 64-bit minimum by zero");
    check(checked_mul(min64 / 2, 2) == min64, "Multiply to signed 64-bit minimum");
    check(checked_mul(-max64, -1) == max64, "Multiply to signed 64-bit maximum");
    expect_failure([] { checked_mul(min64, -1); }, "Reject negated signed 64-bit minimum");
    expect_failure([] { checked_mul(2, min64); }, "Reject signed 64-bit product underflow");
    expect_failure([] { checked_mul(max64, 2); }, "Reject signed 64-bit product overflow");
}

void wide_addition() {
    check(checked_add(Wide{max_unsigned, 0}, widen(1)) == Wide{0, 1}, "Addition carries into upper limb");
    check(checked_add(widen(-1), widen(1)) == widen(0), "Wide negative sum cancels across a carry");
    check(checked_add(min128, max128) == widen(-1), "Add opposing signed 128-bit extrema");
    check(checked_add(Wide{1, min64}, widen(-1)) == min128, "Add to signed 128-bit minimum");
    check(checked_add(Wide{0, max64 - 1}, Wide{0, 1}) == Wide{0, max64}, "Upper-limb signed sum fits");
    expect_failure([] { checked_add(max128, widen(1)); }, "Reject signed 128-bit sum overflow through a carry");
    expect_failure([] { checked_add(min128, widen(-1)); }, "Reject signed 128-bit sum underflow");
    expect_failure([] { checked_add(min128, min128); }, "Reject signed 128-bit sum that wraps to zero");
}

void wide_multiplication() {
    check(checked_mul(widen(max64), max64) == Wide{1, 0x3fffffffffffffff}, "Square signed 64-bit maximum");
    check(checked_mul(widen(min64), min64) == Wide{0, 0x4000000000000000}, "Square signed 64-bit minimum");
    check(checked_mul(Wide{max_unsigned, 0}, max64) == Wide{0x8000000000000001, max64 - 1},
          "A full lower limb contributes to both product limbs");
    check(checked_mul(Wide{max_unsigned, 1}, 0x3fffffffffffffff) == Wide{0xc000000000000001, max64 - 2},
          "Both input limbs contribute to the upper product limb");
    check(checked_mul(Wide{1, -1}, min64) == Wide{sign_bit, max64}, "Multiply two negative multilimbed magnitudes");
    check(checked_mul(Wide{0, 1}, min64) == min128, "Multiply to signed 128-bit minimum");
    check(checked_mul(min128, 1) == min128, "Multiply signed 128-bit minimum by one");
    check(checked_mul(min128, 0) == widen(0), "Multiply signed 128-bit minimum by zero");
    check(checked_mul(max128, -1) == Wide{1, min64}, "Negate signed 128-bit maximum");
    check(checked_mul(Wide{1, min64}, -1) == max128, "Multiply to signed 128-bit maximum");
    expect_failure([] { checked_mul(min128, -1); }, "Reject negated signed 128-bit minimum");
    expect_failure([] { checked_mul(Wide{1, 1}, min64); }, "Reject a negative product below signed 128-bit minimum");
    expect_failure([] { checked_mul(Wide{0, max64}, 3); }, "Reject product with a third nonzero limb");
    expect_failure([] { checked_mul(Wide{max_unsigned, 2}, max64); }, "Reject a carry out of the upper product limb");
}

void selected_widths() {
    check(moment_width(0, max_unsigned, 4) == 64, "A zero return bound needs no widening");
    check(moment_width(1, static_cast<std::uint64_t>(max64), 1) == 64, "Signed 64-bit maximum observation sum fits");
    check(moment_width(1, sign_bit, 1) == 128, "Observation sums widen at 2^63");
    check(moment_width(1, max_unsigned, 4) == 128, "The observation bound is unsigned");
    check(moment_width(max64, max_unsigned, 1) == 128, "Large unsigned observation counts can fit with a large return");

    struct PowerBoundary {
        int degree;
        std::int64_t last_narrow;
    };
    for (const auto edge : {PowerBoundary{2, 3037000499}, PowerBoundary{3, 2097151}, PowerBoundary{4, 55108}}) {
        check(moment_width(edge.last_narrow, 1, edge.degree) == 64, "Largest signed 64-bit spot power fits");
        check(moment_width(edge.last_narrow + 1, 1, edge.degree) == 128, "Next spot power requires 128 bits");
    }
    check(moment_width(5541191377756, 1, 3) == 128, "Largest signed 128-bit cube fits");
    expect_failure([] { moment_width(5541191377757, 1, 3); }, "Reject the first cube outside signed 128-bit range");
    check(moment_width(3611622602, 1, 4) == 128, "Largest signed 128-bit fourth power fits");
    expect_failure([] { moment_width(3611622603, 1, 4); }, "Reject the first fourth power outside signed 128-bit range");
    check(moment_width(std::int64_t{1} << 42, 1, 3) == 128, "A 2^126 observation sum fits");
    expect_failure([] { moment_width(std::int64_t{1} << 42, 2, 3); }, "Reject a 2^127 observation sum");
    check(moment_width(3037000500, 0, 2) == 128, "Width covers powers even with zero observations");
    expect_failure([] { moment_width(max64, 0, 4); }, "Reject power overflow despite zero observations");
    expect_failure<std::invalid_argument>([] { moment_width(-1, 1, 2); }, "Reject negative spot bound");
    expect_failure<std::invalid_argument>([] { moment_width(1, 1, 0); }, "Reject nonpositive moment degree");
}
} // namespace

int main() {
    try {
        conversion_and_narrow_arithmetic();
        wide_addition();
        wide_multiplication();
        selected_widths();
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
