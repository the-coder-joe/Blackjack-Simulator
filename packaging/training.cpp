// Plays typical setups through a native DLL. The recording it leaves tunes the release build.
// Usage: training DLL RESULTS writes a fingerprint of every total.
//        training DLL RESULTS check fails unless the DLL produces that same fingerprint.
#include "blackjack.h"

#include <windows.h>

#include <array>
#include <cstdint>
#include <cstring>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
void check(bool ok, const std::string& message) {
    if (!ok) throw std::runtime_error(message);
}

struct Setup {
    std::vector<bj_player_v2> players;
    std::vector<bj_seat_v2> seats;
    int coverage_flags = 0;
    int fixed_rounds = 0;
    int soft17 = 0;
    std::uint64_t batches = 4;
};

class Library {
public:
    explicit Library(const char* path) : module_(LoadLibraryA(path)) {
        check(module_, std::string("cannot load ") + path);
        load(compile, "bj_compile_profiles_v2");
        load(run, "bj_run_batch_v2");
        load(release, "bj_release_v2");
    }
    ~Library() { FreeLibrary(module_); }
    Library(const Library&) = delete;
    Library& operator=(const Library&) = delete;

    decltype(&bj_compile_profiles_v2) compile{};
    decltype(&bj_run_batch_v2) run{};
    decltype(&bj_release_v2) release{};

private:
    template<class T>
    void load(T& function, const char* name) {
        function = reinterpret_cast<T>(GetProcAddress(module_, name));
        check(function, std::string("missing ") + name);
    }
    HMODULE module_;
};

class Fingerprint {
public:
    template<class T>
    void add(const std::vector<T>& values) {
        const auto* bytes = reinterpret_cast<const unsigned char*>(values.data());
        for (std::size_t i = 0; i < values.size() * sizeof(T); ++i) value_ = (value_ ^ bytes[i]) * 1099511628211ull;
    }
    std::uint64_t value() const { return value_; }

private:
    std::uint64_t value_ = 14695981039346656037ull;
};

std::uint64_t play(const Library& library, const Setup& setup) {
    const std::string tags = "-1,1,1,1,1,1,0,0,0,-1";
    const std::string strategy =
        "+ I * 1 Y >=3\n+ H 16 10 S >=0\n+ H 15 10 S >=4\n+ H 12 3 S >=2\n+ H 12 2 S >=3\n+ H 13 2 H <=-1\n"
        "+ H 11 1 D >=1\n+ H 10 10 D >=4\n+ H 9 2 D >=1\n+ H 9 7 D >=3\n+ H 16 9 S >=5\n+ P 10 6 P >=4\n";
    const std::vector<bj_profile_v2> profiles(setup.players.size(),
        {tags.data(), tags.size(), strategy.data(), strategy.size()});
    std::vector<bj_coverage_v2> coverage;
    for (int player = 0; player < static_cast<int>(setup.players.size()); ++player)
        coverage.push_back({player, setup.coverage_flags, 3, 1, 1, -40, 40, 1, 1, 1});
    const bj_config_v2 config{sizeof(bj_config_v2), 2, 6, 78, setup.fixed_rounds, 1,
        setup.soft17, 1, 0, 1, 4, 0, 0x7fe, 3, 2, 1, 1, 1, 1'000'000'000, 1ull << 30,
        setup.players.data(), setup.players.size(), setup.seats.data(), setup.seats.size(),
        coverage.data(), coverage.size()};

    std::array<char, 512> error{};
    std::vector<bj_info_v2> info(coverage.size());
    bj_plan_v2* plan = nullptr;
    check(library.compile(&config, profiles.data(), profiles.size(), &plan, info.data(), info.size(),
                          error.data(), error.size()) == 0, error.data());

    Fingerprint fingerprint;
    for (std::uint64_t id = 0; id < setup.batches; ++id) {
        const bj_batch_v2 batch{sizeof(bj_batch_v2), 2, 42, id + 54, id, 0, 1000, nullptr, 0};
        bj_totals_v2 totals{};
        const bj_buffers_v2 query{.size_bytes = sizeof(bj_buffers_v2), .version = 2};
        check(library.run(plan, &batch, &query, &totals, error.data(), error.size()) == 1, error.data());
        std::vector<bj_row_v2> rows(totals.rows);
        std::vector<std::int64_t> narrow(totals.narrow);
        std::vector<bj_wide_v2> wide(totals.wide);
        std::vector<bj_extra_v2> extras(totals.extras);
        std::vector<bj_joint_v2> joint(totals.joint);
        const bj_buffers_v2 buffers{sizeof(bj_buffers_v2), 2, rows.data(), rows.size(), narrow.data(), narrow.size(),
            wide.data(), wide.size(), extras.data(), extras.size(), joint.data(), joint.size()};
        check(library.run(plan, &batch, &buffers, &totals, error.data(), error.size()) == 0, error.data());
        fingerprint.add(rows);
        fingerprint.add(narrow);
        fingerprint.add(wide);
        fingerprint.add(extras);
        fingerprint.add(joint);
        fingerprint.add(std::vector{totals.dealer_rounds});
    }
    library.release(plan);
    return fingerprint.value();
}

std::string play_all(const char* path) {
    const Library library(path);
    const bj_player_v2 always{1, 0, 0, 1, INT32_MIN, INT32_MIN};
    const bj_player_v2 second_spot{1, 1, 2, 1, INT32_MIN, INT32_MIN};
    const bj_player_v2 back_counter{1, 0, 0, 0, 1, -1};
    constexpr int extras = 1 | 2 | 4, histogram = 8;
    const std::vector<Setup> setups{
        {.players = {always}, .seats = {{0, 1}}, .batches = 8},
        {.players = {always, always, always}, .seats = {{0, 1}, {1, 1}, {2, 1}}, .soft17 = 1},
        {.players = {second_spot}, .seats = {{0, 1}, {0, 2}}},
        {.players = {always, back_counter}, .seats = {{0, 1}, {1, 1}}, .soft17 = 1},
        {.players = {second_spot}, .seats = {{0, 1}, {0, 2}}, .coverage_flags = extras},
        {.players = {always}, .seats = {{0, 1}}, .fixed_rounds = 30},
        // Histograms use the general engine.
        {.players = {always}, .seats = {{0, 1}}, .coverage_flags = histogram, .batches = 1},
    };
    std::string result;
    for (const auto& setup : setups) result += std::to_string(play(library, setup)) + '\n';
    return result;
}
}

int main(int count, char** arguments) {
    try {
        check(count == 3 || (count == 4 && !std::strcmp(arguments[3], "check")), "usage: training DLL RESULTS [check]");
        const auto results = play_all(arguments[1]);
        if (count == 3) {
            std::ofstream output(arguments[2]);
            check(static_cast<bool>(output << results << std::flush), "cannot write the training results");
            return 0;
        }
        std::ifstream input(arguments[2]);
        const std::string expected{std::istreambuf_iterator<char>(input), {}};
        check(results == expected, "The tuned engine gives different results from the recorded one.");
        std::cout << "The tuned engine matches the recorded results.\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "training: error: " << error.what() << '\n';
        return 1;
    }
}
