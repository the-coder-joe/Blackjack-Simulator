#include "aggregation.hpp"
#include "blackjack.h"

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstring>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <string_view>
#include <vector>

namespace {
constexpr std::uint32_t version = 2;
constexpr std::uint64_t max_shoes = 1'000'000'000'000'000;
constexpr std::uint64_t budget = 128ull << 20;
constexpr auto flags = bj::higher | bj::signs | bj::actions | bj::distribution;

void check(bool ok, const char* message) {
    if (!ok) throw std::runtime_error(message);
}

template<class T>
void mark(std::vector<T>& output) {
    std::memset(output.data(), 0xa5, output.size() * sizeof(T));
}

template<class T>
bool marked(const std::vector<T>& output) {
    const auto* bytes = reinterpret_cast<const unsigned char*>(output.data());
    return std::all_of(bytes, bytes + output.size() * sizeof(T),
                       [](unsigned char byte) { return byte == 0xa5; });
}

void compare_sizes(const bj_totals_v2& totals, const bj_totals_v2& expected) {
    check(totals.rows == expected.rows && totals.narrow == expected.narrow &&
          totals.wide == expected.wide && totals.extras == expected.extras &&
          totals.joint == expected.joint, "result size mismatch");
}

bool same_key(int player, int activity, int has_count, int count, int depth,
              const bj::Bucket& key) {
    return player == 0 && activity == key.activity &&
           has_count == int(key.count.has_value()) && count == key.count.value_or(0) && depth == key.depth;
}

void compare_batch(bj_plan_v2* plan, const bj_batch_v2& batch,
                   const bj::BatchResult& direct, bool exercise_short_buffers) {
    const auto& player = direct.players.at(0);
    std::vector<std::int64_t> expected_narrow;
    std::vector<bj::Wide> expected_wide;
    for (const auto& moment : player.moments) {
        for (std::size_t i = 0; i < player.rows.size(); ++i) {
            const auto value = moment.at(i);
            if (moment.width == 64) expected_narrow.push_back(bj::narrow(value));
            else expected_wide.push_back(value);
        }
    }
    const bj_totals_v2 expected{player.rows.size(), expected_narrow.size(), expected_wide.size(),
        player.rows.size(), player.histogram.size(), batch.batch_id, batch.shoes,
        direct.dealer_rounds, direct.scale};
    check(expected.rows && expected.narrow && expected.wide && expected.extras && expected.joint,
          "test batch must exercise every output array");

    bj_totals_v2 totals{};
    std::array<char, 256> error{};
    const bj_buffers_v2 query{.size_bytes = sizeof(bj_buffers_v2), .version = version};
    check(bj_run_batch_v2(plan, &batch, &query, &totals, error.data(), error.size()) == 1,
          "size query did not return short-buffer status");
    compare_sizes(totals, expected);

    std::vector<bj_row_v2> rows(totals.rows);
    std::vector<std::int64_t> narrow(totals.narrow);
    std::vector<bj_wide_v2> wide(totals.wide);
    std::vector<bj_extra_v2> extras(totals.extras);
    std::vector<bj_joint_v2> joint(totals.joint);
    const bj_buffers_v2 buffers{sizeof(bj_buffers_v2), version, rows.data(), rows.size(),
        narrow.data(), narrow.size(), wide.data(), wide.size(), extras.data(), extras.size(),
        joint.data(), joint.size()};

    if (exercise_short_buffers) {
        mark(rows);
        mark(narrow);
        mark(wide);
        mark(extras);
        mark(joint);
        for (const auto capacity : {&bj_buffers_v2::row_capacity, &bj_buffers_v2::narrow_capacity,
                 &bj_buffers_v2::wide_capacity, &bj_buffers_v2::extra_capacity,
                 &bj_buffers_v2::joint_capacity}) {
            auto short_buffer = buffers;
            --(short_buffer.*capacity);
            totals = {};
            check(bj_run_batch_v2(plan, &batch, &short_buffer, &totals, error.data(), error.size()) == 1,
                  "undersized output did not return short-buffer status");
            compare_sizes(totals, expected);
            check(marked(rows) && marked(narrow) && marked(wide) && marked(extras) && marked(joint),
                  "undersized output modified a caller array");
        }
    }

    totals = {};
    const auto status = bj_run_batch_v2(plan, &batch, &buffers, &totals, error.data(), error.size());
    if (status != 0) throw std::runtime_error(error.data());
    compare_sizes(totals, expected);
    check(totals.batch_id == expected.batch_id && totals.shoes == expected.shoes &&
          totals.dealer_rounds == expected.dealer_rounds && totals.scale == expected.scale,
          "batch metadata mismatch");
    check(narrow == expected_narrow, "narrow moment mismatch");
    for (std::size_t i = 0; i < wide.size(); ++i) {
        check(bj::Wide{wide[i].low, wide[i].high} == expected_wide[i], "wide moment mismatch");
    }
    for (std::size_t i = 0; i < rows.size(); ++i) {
        const auto& r = rows[i];
        const auto& row = player.rows[i];
        check(same_key(r.player, r.activity, r.has_count, r.count_key, r.depth, row.key) &&
              r.rounds == row.rounds && r.original_hands == row.original_hands &&
              r.split_hands == row.split_hands, "base row mismatch");
        const auto& e = extras[i];
        check(bj::Signs{e.negative, e.zero, e.positive} == player.sign_counts[i] &&
              bj::Actions{e.hit, e.stand, e.doubled, e.split, e.surrender, e.insurance} ==
                  player.action_counts[i], "sign or action count mismatch");
    }
    for (std::size_t i = 0; i < joint.size(); ++i) {
        const auto& j = joint[i];
        const auto& expected_joint = player.histogram[i];
        check(same_key(j.player, j.activity, j.has_count, j.count_key, j.depth, expected_joint.key) &&
              j.x == expected_joint.x && j.y == expected_joint.y &&
              j.frequency == expected_joint.frequency, "joint histogram mismatch");
    }
}

void test_abi() {
    check(blackjack_abi_version() == version, "wrong native ABI version");
    const bj_player_v2 player{1, 0, 0, 1, INT32_MIN, INT32_MIN};
    const bj_seat_v2 seat{0, 1};
    const bj_coverage_v2 coverage{0, flags, 3, 1, 1, -40, 40, 1, 1, 1};
    const bj_config_v2 config{sizeof(bj_config_v2), version, 6, 0, 2, 0,
        0, 1, 0, 1, 4, 0, 0x7fe, 3, 2, 1, 1, 1, max_shoes, budget,
        &player, 1, &seat, 1, &coverage, 1};
    std::array<char, 256> error{};
    bj_plan_v2* handle = nullptr;
    bj_info_v2 info{};

    check(bj_compile_v2(nullptr, &handle, &info, 1, error.data(), error.size()) == 2 &&
          handle == nullptr && error[0], "null config did not report an error");
    auto invalid_config = config;
    ++invalid_config.version;
    std::array<char, 2> short_error{'!', '!'};
    check(bj_compile_v2(&invalid_config, &handle, &info, 1, short_error.data(), short_error.size()) == 3 &&
          handle == nullptr && short_error.front() != '\0' && short_error.back() == '\0',
          "wrong config version did not report a terminated error");

    const auto status = bj_compile_v2(&config, &handle, &info, 1, error.data(), error.size());
    std::unique_ptr<bj_plan_v2, decltype(&bj_release_v2)> plan(handle, bj_release_v2);
    if (status != 0) throw std::runtime_error(error.data());
    check(plan != nullptr, "successful compilation did not return a plan");

    bj::TableConfig table;
    table.stop = bj::FixedRounds{2};
    table.rules.insurance = bj::Insurance::all;
    table.rules.late_upcards = 0x7fe;
    bj::Collector direct(table, {.players = {{.flags = flags}}, .max_shoes = max_shoes,
                                 .budget_bytes = budget});
    const auto& metadata = direct.info().at(0);
    std::uint32_t wide_mask = 0;
    for (std::size_t i = 0; i < metadata.widths.size(); ++i) {
        if (metadata.widths[i] == 128) wide_mask |= std::uint32_t{1} << i;
    }
    check(info.player == 0 && info.flags == flags && info.wide_mask == wide_mask &&
          info.columns == static_cast<int>(metadata.widths.size()) && info.slots == metadata.slots &&
          info.dense_bytes == metadata.bytes, "collection metadata mismatch");

    constexpr std::array<std::uint8_t, 12> faces{36, 37, 20, 32, 28, 20, 29, 36, 8, 37, 38, 30};
    const bj_batch_v2 scripted{sizeof(bj_batch_v2), version, 41, 23, 52, 7, 1, faces.data(), faces.size()};
    const bj_buffers_v2 query{.size_bytes = sizeof(bj_buffers_v2), .version = version};
    bj_totals_v2 totals{};
    check(bj_run_batch_v2(nullptr, &scripted, &query, &totals, nullptr, 0) == 2 &&
          bj_run_batch_v2(plan.get(), nullptr, &query, &totals, nullptr, 0) == 2 &&
          bj_run_batch_v2(plan.get(), &scripted, &query, nullptr, nullptr, 0) == 2,
          "null batch argument did not report an error");
    auto invalid_batch = scripted;
    ++invalid_batch.version;
    check(bj_run_batch_v2(plan.get(), &invalid_batch, &query, &totals, nullptr, 0) == 3,
          "wrong batch version did not report an error");
    auto invalid_buffers = query;
    ++invalid_buffers.version;
    check(bj_run_batch_v2(plan.get(), &scripted, &invalid_buffers, &totals, nullptr, 0) == 3,
          "wrong buffer version did not report an error");

    const auto result = direct.scripted({41, 23, 52, 7, 1},
        {std::vector<int>(faces.begin(), faces.end())});
    bj::Actions actions{};
    for (const auto& row : result.players.at(0).action_counts) {
        for (std::size_t i = 0; i < actions.size(); ++i) actions[i] += row[i];
    }
    check(result.dealer_rounds == 2 && actions[2] > 0 && actions[3] == 1 && actions[4] == 1,
          "script must exercise a double, split, and surrender");
    compare_batch(plan.get(), scripted, result, true);

    const bj_batch_v2 seeded{sizeof(bj_batch_v2), version, 41, 23, 53, 7, 2, nullptr, 0};
    compare_batch(plan.get(), seeded, direct.run({41, 23, 53, 7, 2}), false);
}

void test_count_profile() {
    const bj_player_v2 player{1, 0, 0, 1, INT32_MIN, INT32_MIN};
    const bj_seat_v2 seat{0, 1};
    const bj_coverage_v2 coverage{0, 0, 1, 2, 1, -40, 40, 1, 1, 1};
    const bj_config_v2 config{sizeof(bj_config_v2), version, 6, 0, 1, 0,
        0, 1, 0, 1, 4, 0, 0x7fe, 3, 2, 1, 1, 1, 1, budget,
        &player, 1, &seat, 1, &coverage, 1};
    constexpr std::string_view tags = "0,0,0,0,0,0,0,0,0,0;mode=running;start=-3/2";
    const bj_profile_v2 profile{tags.data(), tags.size(), nullptr, 0};
    std::array<char, 256> error{};
    bj_info_v2 info{};
    bj_plan_v2* handle = nullptr;
    const auto status = bj_compile_profiles_v2(&config, &profile, 1, &handle, &info, 1, error.data(), error.size());
    std::unique_ptr<bj_plan_v2, decltype(&bj_release_v2)> plan(handle, bj_release_v2);
    if (status != 0) throw std::runtime_error(error.data());

    constexpr std::array<std::uint8_t, 4> faces{36, 37, 20, 32}; // hard 16 vs dealer ten
    const bj_batch_v2 batch{sizeof(bj_batch_v2), version, 1, 2, 0, 0, 1, faces.data(), faces.size()};
    bj_row_v2 row{};
    std::array<std::int64_t, 5> moments{};
    const bj_buffers_v2 buffers{.size_bytes = sizeof(bj_buffers_v2), .version = version,
        .rows = &row, .row_capacity = 1, .narrow = moments.data(), .narrow_capacity = moments.size()};
    bj_totals_v2 totals{};
    if (bj_run_batch_v2(plan.get(), &batch, &buffers, &totals, error.data(), error.size()) != 0)
        throw std::runtime_error(error.data());
    check(totals.rows == 1 && row.has_count == 1 && row.count_key == -3,
          "profile-only compile must retain fractional start at half-count resolution");
}
} // namespace

int main() {
    try {
        test_abi();
        test_count_profile();
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "ABI test: " << error.what() << '\n';
        return 1;
    }
}
