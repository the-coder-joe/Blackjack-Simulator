#include "blackjack.h"

#include "aggregation.hpp"

#include <algorithm>
#include <bitset>
#include <charconv>
#include <cstddef>
#include <cstring>
#include <limits>
#include <mutex>
#include <numeric>
#include <optional>
#include <set>
#include <sstream>
#include <string_view>
#include <utility>

namespace {

constexpr std::uint32_t abi_version = 2;
constexpr unsigned insurance_option_source_id = 2000000;

enum Status : std::int32_t {
    ok = 0,
    short_buffer = 1,
    invalid_input = 2,
    unsupported_version = 3,
    exhausted_shoe = 4,
    overflow = 5,
    internal_failure = 6
};

struct VersionError {
    const char* message;
};

void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}

template<class T>
bool valid_array(const T* data, std::uint64_t count) {
    constexpr auto max_size = std::numeric_limits<std::ptrdiff_t>::max() / sizeof(T);
    return count <= max_size &&
           (data ? reinterpret_cast<std::uintptr_t>(data) % alignof(T) == 0 : count == 0);
}

template<class T>
void validate_header(const T* value, const char* invalid, const char* unsupported) {
    require(valid_array(value, 1) && value->size_bytes >= 2 * sizeof(std::uint32_t), invalid);
    if (value->version != abi_version) throw VersionError{unsupported};
    require(value->size_bytes == sizeof(T), invalid);
}

void write_error(char* error, std::uint64_t capacity, const char* message) noexcept {
    if (!capacity) return;
    const auto size = std::min<std::uint64_t>(std::strlen(message), capacity - 1);
    std::memcpy(error, message, static_cast<std::size_t>(size));
    error[size] = '\0';
}

template<class Operation>
std::int32_t boundary(char* error, std::uint64_t capacity, Status range_error,
                      Status length_error, const Operation& operation, Status overflow_error = overflow) noexcept {
    if (!valid_array(error, capacity)) return invalid_input;
    write_error(error, capacity, "");
    try {
        return operation();
    } catch (const VersionError& e) {
        write_error(error, capacity, e.message);
        return unsupported_version;
    } catch (const std::invalid_argument& e) {
        write_error(error, capacity, e.what());
        return invalid_input;
    } catch (const std::out_of_range& e) {
        write_error(error, capacity, e.what());
        return range_error;
    } catch (const std::length_error& e) {
        write_error(error, capacity, e.what());
        return length_error;
    } catch (const std::overflow_error& e) {
        write_error(error, capacity, e.what());
        return overflow_error;
    } catch (const std::exception& e) {
        write_error(error, capacity, e.what());
        return internal_failure;
    } catch (...) {
        write_error(error, capacity, "Unknown native failure");
        return internal_failure;
    }
}

bool boolean(std::int32_t value, const char* message) {
    require(value == 0 || value == 1, message);
    return value != 0;
}

bj::CountPredicate threshold(bj::CountComparison comparison, std::int32_t count) {
    return {bj::CountSignal::rounded, comparison, {count}};
}

// Count thresholds use the player's own scale: RC for a running-count system,
// otherwise the rounded true count.
bj::CountPredicate threshold(const bj::Player& player, bj::CountComparison comparison, std::int32_t count) {
    auto result = threshold(comparison, count);
    if (player.count && player.count->mode == bj::CountMode::running) result.signal = bj::CountSignal::running;
    return result;
}

bj::Player lower_player(const bj_player_v2& input, int shoe_size) {
    bj::Player player;
    const auto counting = boolean(input.counting, "player.counting must be 0 or 1");
    const auto second = boolean(input.second_enabled, "player.second_enabled must be 0 or 1");
    player.participation.initially_playing = boolean(input.initial_play, "player.initial_play must be 0 or 1");
    const auto enter_conditional = input.enter_at != INT32_MIN && input.enter_at != INT32_MAX;
    const auto leave_conditional = input.leave_at != INT32_MIN;
    const auto second_conditional = second && input.second_at != INT32_MIN;
    require(counting || !(enter_conditional || leave_conditional || second_conditional),
            "player needs Hi-Lo for count-based participation");
    if (!counting) player.count.reset();

    bj::DepthBand band{0, shoe_size};
    band.enter = input.enter_at != INT32_MAX;
    if (enter_conditional) band.enter = threshold(bj::CountComparison::at_least, input.enter_at);
    if (leave_conditional) band.leave = threshold(bj::CountComparison::at_most, input.leave_at);
    if (second) band.second = true;
    if (second_conditional) band.second = threshold(bj::CountComparison::at_least, input.second_at);
    player.participation.bands.push_back(band);
    return player;
}

bj::Coverage lower_coverage(const bj_coverage_v2& input) {
    require(input.signal >= 0 && input.signal <= 3, "invalid coverage.signal");
    require((input.rounding >= 1 && input.rounding <= 4) ||
            (input.signal == 0 && input.rounding == 0), "invalid coverage.rounding");
    constexpr auto known_flags = bj::higher | bj::signs | bj::actions | bj::distribution;
    require(!(static_cast<unsigned>(input.flags) & ~known_flags), "unknown coverage.flags");

    bj::Coverage coverage;
    coverage.player = input.player;
    coverage.flags = static_cast<unsigned>(input.flags);
    if (input.signal)
        coverage.signal = static_cast<bj::CountSignal>(input.signal);
    else
        coverage.signal.reset();
    coverage.steps = input.steps;
    coverage.rounding = static_cast<bj::CountRounding>(input.rounding);
    coverage.minimum = input.minimum;
    coverage.maximum = input.maximum;
    coverage.depth_width = input.depth_width;
    coverage.histogram_count_width = input.histogram_count_width;
    coverage.histogram_depth_factor = input.histogram_depth_factor;
    return coverage;
}

// Total-dependent short-deck differences. See Validation.md for the chart
// references. User overlays still take precedence over these base cells.
void short_deck_chart(bj::StrategyDefinition& chart, int decks, const bj::Rules& rules) {
    if (decks > 2) return;
    using enum bj::Action;
    using enum bj::StrategyGrid;
    bj::StrategyVariant variant;
    variant.priority = 2;
    auto set = [&](bj::StrategyGrid grid, int row, int up, std::vector<bj::Action> actions) {
        bj::StrategyEntry e;
        e.source_id = 500000 + static_cast<unsigned>(variant.cells.size());
        e.grid = grid; e.row = row; e.upcard = up; e.actions = std::move(actions);
        variant.cells.push_back(std::move(e));
    };
    set(hard, 9, 2, {double_down, hit});
    set(hard, 11, 1, {double_down, hit});
    set(hard, 16, 9, {hit});
    if (rules.double_after_split) {
        set(pair, 7, 8, {split});
        if (decks == 2 || !rules.soft17) set(pair, 6, 7, {split});
    } else {
        set(pair, 6, 2, {split});
    }
    if (decks == 1) {
        for (int up : {5, 6}) set(hard, 8, up, {double_down, hit});
        set(hard, 15, 10, {hit});
        for (int total : {13, 14}) set(soft, total, 4, {double_down, hit});
        set(soft, 17, 2, {double_down, hit});
        set(soft, 18, 2, {stand});
        set(soft, 18, 1, {stand});
        set(soft, 19, 6, {double_down, stand});
        set(pair, 7, 10, {surrender, stand});
        if (rules.double_after_split) {
            set(pair, 3, 8, {split});
            set(pair, 4, 4, {split});
        } else {
            set(pair, 2, 3, {split});
            set(pair, 3, 3, {split});
        }
    } else if (rules.soft17) {
        set(soft, 14, 4, {double_down, hit});
    }
    chart.variants.push_back(std::move(variant));
}

std::pair<bj::TableConfig, bj::CollectionPlan> lower_config(const bj_config_v2& input) {
    if (input.rng_version != bj::Stream::version ||
        input.shuffle_version != bj::Shoe::shuffle_version ||
        input.template_version != bj::Shoe::template_version)
        throw VersionError{"Unsupported RNG, shuffle or shoe template version"};

    require(input.decks >= 1 && input.decks <= 8, "Deck count must be one to eight");
    const int shoe_size = input.decks * bj::Card::face_count;
    require(input.fixed_rounds >= 0, "fixed_rounds must be nonnegative");
    require(input.max_shoes > 0, "max_shoes must be positive");
    require(input.budget_bytes > 0 && input.budget_bytes <= std::numeric_limits<std::size_t>::max(),
            "budget_bytes must be positive and addressable");
    require(input.player_count && input.player_count <= input.seat_count &&
            valid_array(input.players, input.player_count), "invalid players array");
    require(input.seat_count <= (shoe_size - 2) / 2 &&
            valid_array(input.seats, input.seat_count), "invalid seats array");
    require(input.coverage_count && input.coverage_count <= input.player_count &&
            valid_array(input.coverage, input.coverage_count), "invalid coverage array");

    bj::TableConfig table;
    table.decks = input.decks;
    if (input.fixed_rounds)
        table.stop = bj::FixedRounds{input.fixed_rounds};
    else
        table.stop = bj::Cut{input.cut};
    table.burns = input.burns;
    table.rules.soft17 = boolean(input.h17, "h17 must be 0 or 1");
    table.rules.double_after_split = boolean(input.das, "das must be 0 or 1");
    table.rules.resplit_aces = boolean(input.rsa, "rsa must be 0 or 1");
    table.rules.insurance = static_cast<bj::Insurance>(input.insurance);
    table.rules.max_hands_per_spot = input.max_hands;
    table.rules.pair_mode = static_cast<bj::PairMode>(input.pair_mode);
    table.rules.late_upcards = input.late_upcards;
    table.rules.natural_num = input.natural_num;
    table.rules.natural_den = input.natural_den;

    table.players.clear();
    table.players.reserve(static_cast<std::size_t>(input.player_count));
    for (std::uint64_t i = 0; i < input.player_count; ++i) {
        auto player = lower_player(input.players[i], shoe_size);
        short_deck_chart(player.strategy, input.decks, table.rules);
        player.strategy.first_deck = 1;
        player.strategy.american_peek_only = false;
        player.strategy.last_deck = 8;
        table.players.push_back(std::move(player));
    }
    table.seats.clear();
    table.seats.reserve(static_cast<std::size_t>(input.seat_count));
    for (std::uint64_t i = 0; i < input.seat_count; ++i)
        table.seats.push_back({static_cast<int>(i), {input.seats[i].player, input.seats[i].slot}});

    bj::CollectionPlan collection;
    collection.max_shoes = input.max_shoes;
    collection.budget_bytes = static_cast<std::size_t>(input.budget_bytes);
    collection.players.reserve(static_cast<std::size_t>(input.coverage_count));
    for (std::uint64_t i = 0; i < input.coverage_count; ++i)
        collection.players.push_back(lower_coverage(input.coverage[i]));
    return {std::move(table), std::move(collection)};
}

std::string_view trim_integer_space(std::string_view value) {
    while (!value.empty() && (value.front() == ' ' || value.front() == '\t' || value.front() == '\r')) value.remove_prefix(1);
    while (!value.empty() && (value.back() == ' ' || value.back() == '\t' || value.back() == '\r')) value.remove_suffix(1);
    return value;
}

int integer(std::string_view value) {
    value = trim_integer_space(value);
    require(!value.empty(), "invalid profile integer");
    int result{};
    const auto parsed = std::from_chars(value.data(), value.data() + value.size(), result);
    require(parsed.ec == std::errc{} && parsed.ptr == value.data() + value.size(), "invalid profile integer");
    return result;
}

bool digits(std::string_view value) {
    return !value.empty() && value.find_first_not_of("0123456789") == value.npos;
}

std::int64_t number_integer(std::string_view value) {
    require(!value.empty(), "missing profile number");
    std::int64_t result{};
    const auto parsed = std::from_chars(value.data(), value.data() + value.size(), result);
    require(parsed.ec != std::errc::result_out_of_range, "profile number exceeds signed 64-bit precision");
    require(parsed.ec == std::errc{} && parsed.ptr == value.data() + value.size(), "invalid profile number");
    return result;
}

bj::Rational number(std::string_view value) {
    value = trim_integer_space(value);
    require(!value.empty(), "missing profile number");
    if (value.front() == '+') {
        value.remove_prefix(1);
        require(!value.empty() && value.front() != '-', "invalid profile number sign");
    }
    if (const auto slash = value.find('/'); slash != value.npos) {
        const auto denominator = value.substr(slash + 1);
        require(digits(denominator), "profile fraction denominator must be a positive integer");
        const auto divisor = number_integer(denominator);
        require(divisor >= 1 && divisor <= 1000000, "profile fraction denominator must be 1 to 1000000");
        return {number_integer(value.substr(0, slash)), divisor};
    }
    if (const auto point = value.find('.'); point != value.npos) {
        auto whole = value.substr(0, point);
        const auto fraction = value.substr(point + 1);
        const bool negative = !whole.empty() && whole.front() == '-';
        if (negative) whole.remove_prefix(1);
        require((whole.empty() || digits(whole)) && digits(fraction), "invalid profile decimal");
        require(fraction.size() <= 6, "profile decimal may have at most six decimal places");
        std::int64_t divisor = 1;
        for (std::size_t i = 0; i < fraction.size(); ++i) divisor *= 10;
        const auto fractional = number_integer(fraction);
        const auto common = std::gcd(fractional, divisor);
        divisor /= common;
        const auto remainder = (negative ? -fractional : fractional) / common;
        const auto units = whole.empty() ? 0 : number_integer(value.substr(0, point));
        using Bounds = std::numeric_limits<std::int64_t>;
        require(negative ? units >= (Bounds::min() - remainder) / divisor
                         : units <= (Bounds::max() - remainder) / divisor,
                "profile number exceeds signed 64-bit precision");
        return {units * divisor + remainder, divisor};
    }
    return {number_integer(value)};
}

constexpr std::string_view rank_symbols = "A23456789TJQK";
constexpr std::string_view suit_symbols = "cdhs";

using Faces = std::bitset<bj::Card::face_count>;

struct CardValue {
    Faces faces;
    bj::Rational value;
};

// SPEC:NUMBER,SPEC:NUMBER...
std::vector<CardValue> card_values(std::string_view text) {
    std::vector<CardValue> result;
    for (;;) {
        const auto comma = text.find(',');
        const auto field = text.substr(0, comma);
        const auto colon = field.find(':');
        require(colon == 1 || colon == 2, "count card override requires SPEC:NUMBER");
        const auto symbol = field.front();
        const auto rank = rank_symbols.find(symbol);
        require(rank != rank_symbols.npos || symbol == 'X', "invalid count card rank");
        const char suffix = colon == 2 ? field[1] : '\0';
        require(colon == 1 || suit_symbols.find(suffix) != suit_symbols.npos || suffix == 'R' || suffix == 'B',
                "invalid count card suit or color");
        CardValue item{{}, number(field.substr(colon + 1))};
        const int first = symbol == 'X' ? 9 : static_cast<int>(rank);
        const int last = symbol == 'X' ? 12 : first;
        for (int r = first; r <= last; ++r) {
            for (int s = 0; s < 4; ++s) {
                if (colon == 2 && suffix != suit_symbols[s] &&
                    !(suffix == 'R' && (s == 1 || s == 2)) &&
                    !(suffix == 'B' && (s == 0 || s == 3))) continue;
                item.faces.set(4 * r + s);
            }
        }
        result.push_back(item);
        if (comma == text.npos) return result;
        text.remove_prefix(comma + 1);
    }
}

void override_tags(bj::CountTags& tags, std::string_view text) {
    Faces seen;
    for (const auto& item : card_values(text)) {
        require((seen & item.faces).none(), "count card overrides set the same face twice");
        seen |= item.faces;
        for (int face = 0; face < bj::Card::face_count; ++face)
            if (item.faces.test(face)) tags[face] = item.value;
    }
}

bj::CountTags ten_tags(std::string_view text) {
    std::array<bj::Rational, 10> tags;
    for (int i = 0; i < 10; ++i) {
        const auto comma = text.find(',');
        require((i == 9) == (comma == text.npos), "count must contain ten tags");
        tags[i] = number(text.substr(0, comma));
        if (comma != text.npos) text.remove_prefix(comma + 1);
    }
    bj::CountTags result;
    for (int face = 0; face < bj::Card::face_count; ++face) result[face] = tags[std::min(face / 4, 9)];
    return result;
}

// Ten replacement tags, or surplus weights added to the primary tags.
bj::CountTags alternative_tags(const bj::CountTags& primary, std::string_view text) {
    if (text.find(':') == text.npos) return ten_tags(text);
    auto tags = primary;
    for (const auto& item : card_values(text)) tags = bj::with_surplus(tags, item.faces, item.value);
    return tags;
}

bj::CountRounding count_rounding(std::string_view value) {
    if (value == "floor") return bj::CountRounding::floor;
    if (value == "truncate") return bj::CountRounding::truncate;
    if (value == "up") return bj::CountRounding::nearest_up;
    if (value == "even") return bj::CountRounding::nearest_even;
    throw std::invalid_argument("invalid count rounding setting");
}

// FIRST-LAST, FIRST-LAST/NUMBER or FIRST-LAST*NUMBER, in cards remaining.
std::vector<bj::CountSegment> count_segments(std::string_view text) {
    std::vector<bj::CountSegment> result;
    for (;;) {
        const auto comma = text.find(',');
        const auto field = text.substr(0, comma);
        const auto method = field.find_first_of("/*");
        const auto range = field.substr(0, method);
        const auto dash = range.find('-');
        require(dash != range.npos, "count segment requires FIRST-LAST cards remaining");
        bj::CountSegment segment;
        segment.first_remaining_card = integer(range.substr(0, dash));
        segment.last_remaining_card = integer(range.substr(dash + 1));
        if (method != field.npos) {
            segment.conversion = field[method] == '/' ? bj::CountConversion::divide : bj::CountConversion::multiply;
            segment.coefficient = number(field.substr(method + 1));
        }
        result.push_back(std::move(segment));
        if (comma == text.npos) return result;
        text.remove_prefix(comma + 1);
    }
}

bool count_settings(bj::Player& player, bj::CountDefinition& count, std::string_view text) {
    std::set<std::string_view> seen;
    std::optional<std::string_view> bet, insurance;
    std::optional<int> minimum;
    std::optional<bj::CountRounding> depth;
    while (!text.empty()) {
        const auto end = text.find(';');
        const auto field = text.substr(0, end);
        text = end == text.npos ? std::string_view{} : text.substr(end + 1);
        const auto equals = field.find('=');
        require(equals != field.npos, "invalid count setting");
        const auto key = field.substr(0, equals), value = field.substr(equals + 1);
        require(seen.insert(key).second, "duplicate count setting");
        if (key == "mode") {
            require(value == "running" || value == "true", "invalid count mode");
            count.mode = value == "running" ? bj::CountMode::running : bj::CountMode::true_count;
        } else if (key == "round") {
            count.final_rounding = count_rounding(value);
        } else if (key == "estimate") {
            const int cards = integer(value);
            require(cards >= 1 && cards <= bj::Card::face_count, "count estimate must be 1 to 52 cards");
            count.estimation_cards = count.minimum_remaining_cards = cards;
            if (cards > 1) count.estimation_rounding = bj::CountRounding::nearest_up;
        } else if (key == "start") {
            count.initial.fill(number(value));
        } else if (key == "cards") {
            override_tags(count.tags, value);
        } else if (key == "depth") {
            depth = count_rounding(value);
        } else if (key == "min") {
            minimum = integer(value);
        } else if (key == "unit") {
            count.divisor_unit_cards = integer(value);
            require(count.divisor_unit_cards >= 1 && count.divisor_unit_cards <= bj::Card::face_count,
                    "count unit must be 1 to 52 cards");
        } else if (key == "basis") {
            if (value == "seen") count.basis = bj::CountBasis::seen;
            else if (value == "dealt") count.basis = bj::CountBasis::dealt;
            else if (value == "discarded") count.basis = bj::CountBasis::discarded;
            else throw std::invalid_argument("count basis must be seen, dealt or discarded");
        } else if (key == "segments") {
            count.segments = count_segments(value);
        } else if (key == "shift") {
            count.shift = number(value);
        } else if (key == "bet") {
            bet = value;
        } else if (key == "insurance") {
            insurance = value;
        } else throw std::invalid_argument("unknown count setting");
    }
    if (count.mode == bj::CountMode::running)
        for (std::string_view key : {"depth", "min", "unit", "basis", "segments", "shift"})
            require(!seen.contains(key), "count conversion settings require a true-count system");
    // These override the defaults set by estimate= in either order.
    if (minimum) count.minimum_remaining_cards = *minimum;
    if (depth) count.estimation_rounding = *depth;
    // After the loop, so a later cards= setting is part of the adjusted tags.
    if (bet) player.bet_tags = alternative_tags(count.tags, *bet);
    if (insurance) player.insurance_tags = alternative_tags(count.tags, *insurance);
    return seen.contains("start");
}

bj::StrategyGrid strategy_grid(const std::string& grid) {
    require(grid.size() == 1, "invalid strategy grid or action");
    switch (grid[0]) {
    case 'H': return bj::StrategyGrid::hard;
    case 'S': return bj::StrategyGrid::soft;
    case 'P': return bj::StrategyGrid::pair;
    default: throw std::invalid_argument("invalid strategy grid");
    }
}

bj::Action strategy_action(char action) {
    switch (action) {
    case 'H': return bj::Action::hit;
    case 'S': return bj::Action::stand;
    case 'D': return bj::Action::double_down;
    case 'P': return bj::Action::split;
    case 'R': return bj::Action::surrender;
    default: throw std::invalid_argument("invalid strategy action");
    }
}

bj::CountPredicate strategy_limit(const bj::Player& player, std::string_view limit, bool allow_bare) {
    require(player.count.has_value(), "count-based strategy requires a counting player");
    auto predicate = threshold(player, bj::CountComparison::at_least, 0);
    bool prefixed = false;
    if (limit.starts_with("raw")) {
        require(player.count->mode == bj::CountMode::true_count, "raw strategy limit requires a true-count system");
        predicate.signal = bj::CountSignal::raw;
        limit.remove_prefix(3);
        prefixed = true;
    } else if (limit.starts_with("rc")) {
        predicate.signal = bj::CountSignal::running;
        limit.remove_prefix(2);
        prefixed = true;
    }

    if (limit.starts_with("<=")) predicate.comparison = bj::CountComparison::at_most;
    else if (!limit.starts_with(">=")) {
        require(allow_bare && !prefixed, "count limit requires >= or <=");
        predicate.threshold = {integer(limit)};
        return predicate;
    }
    predicate.threshold = number(limit.substr(2));
    require(predicate.signal != bj::CountSignal::rounded ||
            predicate.threshold.numerator % predicate.threshold.denominator == 0,
            "rounded true-count strategy limit must be an integer; use raw for fractional true counts");
    return predicate;
}

unsigned strategy_source_id(unsigned& next) {
    require(next < insurance_option_source_id, "strategy text expands to too many entries");
    return next++;
}

void append_strategy_entries(bj::StrategyDefinition& strategy, bj::StrategyEntry entry,
                             std::string_view composition, bj::PairMode pair_mode, unsigned& id) {
    if (entry.composition == bj::CompositionKind::none) {
        entry.source_id = strategy_source_id(id);
        strategy.entries.push_back(std::move(entry));
        return;
    }

    const bool faces = entry.composition == bj::CompositionKind::faces;
    const std::size_t width = faces ? 2 : 1;
    require(composition.size() == 2 * width || composition.size() == 3 * width,
            "strategy composition requires two or three cards");
    entry.card_count = static_cast<int>(composition.size() / width);
    std::array<std::vector<int>, 3> choices{{{0}, {0}, {0}}};
    bool wildcard = false;
    for (int i = 0; i < entry.card_count; ++i) {
        const char symbol = composition[i * width];
        if (!faces && symbol == 'X') {
            choices[i] = {10, 11, 12, 13};
            wildcard = true;
            continue;
        }
        const auto rank = rank_symbols.find(symbol);
        require(rank != rank_symbols.npos, "invalid strategy composition rank");
        if (faces) {
            const auto suit = suit_symbols.find(composition[i * width + 1]);
            require(suit != suit_symbols.npos, "invalid strategy composition suit");
            choices[i] = {static_cast<int>(4 * rank + suit)};
        } else {
            choices[i] = {static_cast<int>(rank + 1)};
        }
    }

    const bool same_rank_pair = wildcard && entry.card_count == 2 && pair_mode == bj::PairMode::same_rank &&
        (entry.grid == bj::StrategyGrid::pair || entry.actions.front() == bj::Action::split);
    std::set<std::array<int, 3>> keys;
    for (int a : choices[0]) {
        for (int b : choices[1]) {
            if (same_rank_pair && a != b) continue;
            for (int c : choices[2]) {
                std::array cards{a, b, c};
                std::sort(cards.begin(), cards.begin() + entry.card_count);
                keys.insert(cards);
            }
        }
    }
    require(!keys.empty(), "strategy composition cannot match the pair rule");
    for (const auto& cards : keys) {
        entry.source_id = strategy_source_id(id);
        entry.cards = cards;
        strategy.entries.push_back(entry);
    }
}

void strategy_modifiers(const bj::Player& player, bj::StrategyEntry& entry,
                        std::istringstream& tokens, std::string& composition) {
    const bool insurance = entry.phase == bj::Phase::insurance;
    std::string limit;
    for (std::string token; tokens >> token;) {
        if (token.starts_with("cards=") || token.starts_with("faces=")) {
            require(entry.composition == bj::CompositionKind::none, "use cards or faces at most once per strategy entry");
            entry.composition = token[0] == 'c' ? bj::CompositionKind::ranks : bj::CompositionKind::faces;
            composition = token.substr(6);
        } else if (token.starts_with("hand=")) {
            require(!insurance, "insurance strategy cannot use hand=");
            require(entry.origin == bj::StrategyOrigin::any, "duplicate strategy hand modifier");
            if (token == "hand=original") entry.origin = bj::StrategyOrigin::original;
            else if (token == "hand=split") entry.origin = bj::StrategyOrigin::split;
            else throw std::invalid_argument("strategy hand must be original or split");
        } else {
            require(limit.empty(), "duplicate strategy limit");
            limit = std::move(token);
        }
    }
    const bool no_specialization = entry.composition == bj::CompositionKind::none &&
        entry.origin == bj::StrategyOrigin::any;
    require(insurance || !no_specialization || !limit.empty(), "deviation needs a limit, composition, or hand");
    if (!limit.empty()) entry.predicate = strategy_limit(player, limit, !insurance && no_specialization);
}

bool apply_strategy(bj::Player& player, std::string text, bj::PairMode pair_mode) {
    player.strategy.basic_only = false;
    std::istringstream lines(std::move(text));
    std::set<std::tuple<char, int, int>> overlays, bases;
    bj::StrategyVariant edited;
    edited.priority = 100; // Above every built-in rule variant.
    std::string line;
    unsigned id = 1000000;
    bool has_insurance = false;
    while (std::getline(lines, line)) {
        std::istringstream tokens(line);
        std::string grid, row, up, action, extra, composition;
        if (!(tokens >> grid)) continue;
        const char kind = grid == "=" || grid == "+" ? grid[0] : ' ';
        if (kind != ' ') require(bool(tokens >> grid), "invalid strategy line");
        require(bool(tokens >> row >> up >> action), "invalid strategy line");
        bj::StrategyEntry entry;
        entry.upcard = integer(up);
        if (grid == "I") {
            require(kind == '+' && entry.upcard == 1, "insurance strategy requires + I ROW 1");
            require(action == "Y" || action == "N", "insurance strategy action must be Y or N");
            entry.phase = bj::Phase::insurance;
            entry.grid = bj::StrategyGrid::offer;
            if (row != "*") {
                require(row.size() >= 2 && (row[0] == 'H' || row[0] == 'S'), "insurance row must be *, Hn or Sn");
                entry.grid = strategy_grid(row.substr(0, 1));
                entry.row = integer(std::string_view(row).substr(1));
            }
            entry.overlay = true;
            entry.actions = {action == "Y" ? bj::Action::accept : bj::Action::decline};
            strategy_modifiers(player, entry, tokens, composition);
            append_strategy_entries(player.strategy, std::move(entry), composition, pair_mode, id);
            has_insurance = true;
            continue;
        }

        entry.grid = strategy_grid(grid);
        entry.row = integer(row);
        const std::tuple cell{grid[0], entry.row, entry.upcard};
        if (kind == '=') {
            require(!(tokens >> extra), "base strategy cell cannot have modifiers");
            require(bases.insert(cell).second, "duplicate strategy cell");
            entry.source_id = strategy_source_id(id);
            if (action != "-") for (char value : action) entry.actions.push_back(strategy_action(value));
            edited.cells.push_back(std::move(entry));
            continue;
        }
        require(action.size() == 1, "invalid strategy grid or action");
        entry.overlay = true;
        entry.actions = {strategy_action(action[0])};
        if (kind == '+') {
            strategy_modifiers(player, entry, tokens, composition);
        } else {
            require(overlays.insert(cell).second, "duplicate strategy cell");
            if (std::string limit; tokens >> limit) {
                require(!(tokens >> extra), "invalid strategy line");
                entry.predicate = strategy_limit(player, limit, true);
            }
        }
        append_strategy_entries(player.strategy, std::move(entry), composition, pair_mode, id);
    }
    if (!edited.cells.empty()) player.strategy.variants.push_back(std::move(edited));
    return has_insurance;
}

struct ProfileFeatures {
    bool has_start{}, has_insurance{};
};

// Grammar documented beside bj_profile_v2.
ProfileFeatures apply_profile(bj::Player& player, const bj_profile_v2& profile, bj::PairMode pair_mode) {
    require(profile.count_length <= 4096 && valid_array(profile.count_tags, profile.count_length) &&
            profile.strategy_length <= 65536 && valid_array(profile.strategy, profile.strategy_length), "invalid profile text");
    ProfileFeatures features;
    if (profile.count_tags) {
        require(player.count.has_value(), "custom count requires a counting player");
        std::string_view text(profile.count_tags, static_cast<std::size_t>(profile.count_length));
        std::string_view settings;
        if (const auto split = text.find(';'); split != text.npos) {
            settings = text.substr(split + 1);
            text = text.substr(0, split);
            require(!settings.empty(), "invalid count setting");
        }
        auto count = bj::CountDefinition::hi_lo();
        count.name = "Custom count";
        count.tags = ten_tags(text);
        features.has_start = count_settings(player, count, settings);
        player.count = std::move(count);
        // Participation was lowered before the count scale was known.
        for (auto& band : player.participation.bands)
            for (auto* gate : {&band.enter, &band.leave, &band.second})
                if (auto* test = std::get_if<bj::CountPredicate>(gate))
                    *test = threshold(player, test->comparison, static_cast<std::int32_t>(test->threshold.numerator));
    }
    if (profile.strategy)
        features.has_insurance = apply_strategy(player, {profile.strategy, static_cast<std::size_t>(profile.strategy_length)}, pair_mode);
    return features;
}

bool yes_no(std::string_view value) {
    require(value == "yes" || value == "no", "participation switch must be yes or no");
    return value == "yes";
}

bj::Gate participation_gate(const bj::Player& player, std::string_view value) {
    if (value == "always") return true;
    if (value == "never") return false;
    require(player.count.has_value(), "count-based participation requires a counting player");
    return strategy_limit(player, value, false);
}

// Grammar documented beside bj_policy_v2. Run after the count definition is final.
void apply_policy(bj::Player& player, const bj_player_v2& input, const bj_policy_v2& policy, int shoe_size) {
    if (!policy.text) {
        require(!policy.length, "invalid participation text");
        return;
    }
    require(policy.length <= 4096, "invalid participation text");
    require(input.initial_play == 1 && !input.second_enabled && input.enter_at == INT32_MIN &&
            input.leave_at == INT32_MIN, "participation text conflicts with player entry settings");
    constexpr int longest_delay = 1000000;
    const auto delay = [](std::string_view value) {
        const int rounds = integer(value);
        require(rounds >= 0 && rounds <= longest_delay, "participation delay must be 0 to 1000000 rounds");
        return rounds;
    };

    bj::Participation result;
    std::istringstream lines(std::string(policy.text, static_cast<std::size_t>(policy.length)));
    std::set<std::string> settings;
    for (std::string line; std::getline(lines, line);) {
        std::istringstream tokens(line);
        std::string token;
        if (!(tokens >> token)) continue;
        const bool band = token == "band";
        std::set<std::string> gates;
        if (band) {
            require(bool(tokens >> token), "participation band needs a starting depth");
            const int begin = integer(token);
            require(result.bands.empty() ? begin == 0 : begin > result.bands.back().begin,
                    "participation bands must start at 0 and increase");
            require(begin < shoe_size, "participation band starts beyond the shoe");
            if (!result.bands.empty()) result.bands.back().end = begin;
            result.bands.push_back({begin, shoe_size});
            if (!(tokens >> token)) continue;
        }
        do {
            const auto equals = token.find('=');
            require(equals != token.npos, "participation setting requires key=value");
            const auto key = token.substr(0, equals);
            const auto value = std::string_view(token).substr(equals + 1);
            require((band ? gates : settings).insert(key).second, "duplicate participation setting");
            if (band) {
                auto& current = result.bands.back();
                if (key == "enter") current.enter = participation_gate(player, value);
                else if (key == "leave") current.leave = participation_gate(player, value);
                else if (key == "away") current.abandon = participation_gate(player, value);
                else if (key == "second") current.second = participation_gate(player, value);
                else throw std::invalid_argument("unknown participation band setting");
            } else if (key == "start") {
                require(value == "play" || value == "watch", "participation start must be play or watch");
                result.initially_playing = value == "play";
            } else if (key == "last") {
                result.last_entry = integer(value);
                require(result.last_entry >= 0 && result.last_entry < shoe_size, "last entry must be a depth within the shoe");
            } else if (key == "return") {
                result.allow_return = yes_no(value);
            } else if (key == "wait") {
                result.wait_rounds = delay(value);
            } else if (key == "search") {
                result.search_rounds = delay(value);
            } else if (key == "shuffle") {
                result.shuffle_on_exit = yes_no(value);
            } else if (key == "stay") {
                if (value == "push") result.blocked_outcomes = bj::push;
                else if (value == "push,loss") result.blocked_outcomes = bj::push | bj::loss;
                else if (value == "push,win") result.blocked_outcomes = bj::push | bj::win;
                else throw std::invalid_argument("participation stay must be push, push,loss or push,win");
            } else throw std::invalid_argument("unknown participation setting");
        } while (tokens >> token);
    }
    player.participation = std::move(result);
}

} // namespace

struct bj_plan_v2 {
    struct Worker {
        Worker(const bj::TableConfig& table, const bj::CollectionPlan& collection)
            : collector(table, collection) {}
        explicit Worker(const bj::Collector& source) : collector(source.new_worker()) {}

        bj::Collector collector;
        Worker* next_free = nullptr;
    };

    struct ReturnWorker {
        bj_plan_v2* plan;
        void operator()(Worker* worker) const {
            std::lock_guard lock(plan->mutex);
            worker->next_free = plan->free;
            plan->free = worker;
        }
    };

    using Lease = std::unique_ptr<Worker, ReturnWorker>;

    // A batch that did not fit the caller's buffers waits here for the larger ones.
    struct Waiting {
        bj::Batch batch;
        std::vector<std::uint8_t> faces;
        bj::BatchResult result;
    };
    static constexpr std::size_t max_waiting = 64;

    const bj::TableConfig table;
    const bj::CollectionPlan collection;
    Worker first;
    std::mutex mutex;
    // Stable worker addresses allow recycling without allocating in lease destruction.
    std::vector<std::unique_ptr<Worker>> workers;
    Worker* free = nullptr;
    std::vector<Waiting> waiting;

    bj_plan_v2(bj::TableConfig config, bj::CollectionPlan coverage)
        : table(std::move(config)), collection(std::move(coverage)), first(table, collection) {
        free = &first;
    }

    std::optional<bj::BatchResult> resume(const bj::Batch& batch, std::span<const std::uint8_t> faces) {
        const std::lock_guard lock(mutex);
        const auto found = std::find_if(waiting.begin(), waiting.end(), [&](const Waiting& entry) {
            return entry.batch == batch && std::ranges::equal(entry.faces, faces);
        });
        if (found == waiting.end()) return std::nullopt;
        auto result = std::move(found->result);
        waiting.erase(found);
        return result;
    }

    void hold(const bj::Batch& batch, std::span<const std::uint8_t> faces, bj::BatchResult result) {
        Waiting entry{batch, {faces.begin(), faces.end()}, std::move(result)};
        const std::lock_guard lock(mutex);
        // A caller may never come back. Dropping its result only costs a repeat run.
        if (waiting.size() == max_waiting) waiting.erase(waiting.begin());
        waiting.push_back(std::move(entry));
    }

    Lease checkout() {
        {
            std::lock_guard lock(mutex);
            if (free) {
                auto* worker = free;
                free = worker->next_free;
                return Lease(worker, ReturnWorker{this});
            }
        }

        // Worker setup can be expensive. An unrelated batch can return its worker while this runs.
        auto worker = std::make_unique<Worker>(first.collector);
        const std::lock_guard lock(mutex);
        if (free) {
            auto* available = free;
            free = available->next_free;
            return Lease(available, ReturnWorker{this});
        }
        auto* leased = worker.get();
        workers.push_back(std::move(worker));
        return Lease(leased, ReturnWorker{this});
    }
};

namespace {

bj_info_v2 describe(const bj::CollectionInfo& info) {
    std::uint32_t wide_mask = 0;
    for (std::size_t i = 0; i < info.widths.size(); ++i) {
        if (info.widths[i] == 128) wide_mask |= std::uint32_t{1} << i;
    }
    return {info.coverage.player, static_cast<std::int32_t>(info.widths.size()),
            wide_mask, info.coverage.flags, info.slots, info.bytes};
}

void validate_buffers(const bj_buffers_v2& buffers) {
    require(valid_array(buffers.rows, buffers.row_capacity), "invalid rows buffer");
    require(valid_array(buffers.narrow, buffers.narrow_capacity), "invalid narrow buffer");
    require(valid_array(buffers.wide, buffers.wide_capacity), "invalid wide buffer");
    require(valid_array(buffers.extras, buffers.extra_capacity), "invalid extras buffer");
    require(valid_array(buffers.joint, buffers.joint_capacity), "invalid joint buffer");
}

bj::BatchResult run(bj_plan_v2& plan, const bj_batch_v2& input) {
    require(input.shoes > 0 && input.shoes <= plan.collection.max_shoes,
            "shoe count outside compiled batch cap");
    require(input.stream <= INT64_MAX, "stream ID must be less than 2^63");
    require(valid_array(input.faces, input.face_count), "invalid script faces array");
    const bj::Batch batch{input.seed, input.stream, input.batch_id, input.group_id, input.shoes};

    if (auto held = plan.resume(batch, {input.faces, static_cast<std::size_t>(input.face_count)}))
        return std::move(*held);

    if (!input.faces) {
        auto worker = plan.checkout();
        return worker->collector.run(batch);
    }

    require(input.shoes == 1, "A script supplies one shoe prefix");
    require(input.face_count <= static_cast<std::uint64_t>(plan.table.decks * bj::Card::face_count),
            "script exceeds the physical shoe size");
    std::vector<std::vector<int>> scripts(1);
    auto& faces = scripts.front();
    faces.reserve(static_cast<std::size_t>(input.face_count));
    for (std::uint64_t i = 0; i < input.face_count; ++i) {
        require(input.faces[i] < bj::Card::face_count, "script face must be between 0 and 51");
        faces.push_back(input.faces[i]);
    }
    auto worker = plan.checkout();
    return worker->collector.scripted(batch, scripts);
}

void add_size(std::uint64_t& total, std::size_t size) {
    if (size > UINT64_MAX - total) throw std::overflow_error("transfer capacity exceeds 64 bits");
    total += size;
}

bool has_extras(const bj::PlayerRows& player) {
    return (player.coverage.flags & (bj::signs | bj::actions)) != 0;
}

bj_totals_v2 totals_for(const bj::BatchResult& result) {
    bj_totals_v2 totals{};
    for (const auto& player : result.players) {
        add_size(totals.rows, player.rows.size());
        if (has_extras(player)) add_size(totals.extras, player.rows.size());
        add_size(totals.joint, player.histogram.size());
        for (const auto& column : player.moments)
            add_size(column.width == 64 ? totals.narrow : totals.wide, player.rows.size());
    }
    totals.batch_id = result.identity.batch;
    totals.shoes = result.identity.shoes;
    totals.dealer_rounds = result.dealer_rounds;
    totals.scale = result.scale;
    return totals;
}

bool fits(const bj_totals_v2& totals, const bj_buffers_v2& buffers) {
    return totals.rows <= buffers.row_capacity && totals.narrow <= buffers.narrow_capacity &&
           totals.wide <= buffers.wide_capacity && totals.extras <= buffers.extra_capacity &&
           totals.joint <= buffers.joint_capacity;
}

void copy_results(const bj::BatchResult& result, const bj_buffers_v2& buffers) {
    std::uint64_t row_offset = 0, narrow_offset = 0, wide_offset = 0, extra_offset = 0, joint_offset = 0;
    for (const auto& player : result.players) {
        const auto player_id = player.coverage.player;
        for (std::size_t i = 0; i < player.rows.size(); ++i) {
            const auto& row = player.rows[i];
            buffers.rows[row_offset++] = {player_id, row.key.activity, row.key.count.has_value(),
                                          row.key.count.value_or(0), row.key.depth, 0,
                                          row.rounds, row.original_hands, row.split_hands};
            if (has_extras(player)) {
                const auto signs = player.sign_counts.empty() ? bj::Signs{} : player.sign_counts[i];
                const auto actions = player.action_counts.empty() ? bj::Actions{} : player.action_counts[i];
                buffers.extras[extra_offset++] = {signs[0], signs[1], signs[2],
                    actions[0], actions[1], actions[2], actions[3], actions[4], actions[5]};
            }
        }
        for (const auto& column : player.moments) {
            if (column.width == 64) {
                for (auto value : std::get<0>(column.sums)) buffers.narrow[narrow_offset++] = value;
            } else {
                for (auto value : std::get<1>(column.sums)) buffers.wide[wide_offset++] = {value.low, value.high};
            }
        }
        for (const auto& row : player.histogram) {
            buffers.joint[joint_offset++] = {player_id, row.key.activity, row.key.count.has_value(),
                row.key.count.value_or(0), row.key.depth, 0, row.x, row.y, row.frequency};
        }
    }
}

} // namespace

static_assert(sizeof(bj_wide_v2) == 16);
static_assert(offsetof(bj_wide_v2, low) == 0);
static_assert(offsetof(bj_wide_v2, high) == 8);

uint32_t blackjack_abi_version(void) {
    return abi_version;
}

int32_t bj_compile_v2(const bj_config_v2* config, bj_plan_v2** out_plan, bj_info_v2* info,
                      uint64_t info_capacity, char* error, uint64_t error_capacity) {
    if (valid_array(out_plan, 1)) *out_plan = nullptr;
    return boundary(error, error_capacity, invalid_input, invalid_input, [&] {
        require(valid_array(out_plan, 1), "invalid plan output");
        validate_header(config, "invalid config header", "unsupported config version");
        require(valid_array(info, info_capacity), "invalid compile info buffer");
        auto [table, collection] = lower_config(*config);
        if (info_capacity < collection.players.size()) {
            write_error(error, error_capacity, "compile info buffer requires one entry per coverage player");
            return short_buffer;
        }
        auto plan = std::make_unique<bj_plan_v2>(std::move(table), std::move(collection));
        const auto& metadata = plan->first.collector.info();
        for (std::size_t i = 0; i < metadata.size(); ++i) info[i] = describe(metadata[i]);
        *out_plan = plan.release();
        return ok;
    });
}

int32_t bj_compile_profiles_v2(const bj_config_v2* config, const bj_profile_v2* profiles,
                              uint64_t profile_count, bj_plan_v2** out_plan, bj_info_v2* info,
                              uint64_t info_capacity, char* error, uint64_t error_capacity) {
    if (valid_array(out_plan, 1)) *out_plan = nullptr;
    return boundary(error, error_capacity, invalid_input, invalid_input, [&] {
        require(valid_array(out_plan, 1), "invalid plan output");
        validate_header(config, "invalid config header", "unsupported config version");
        require(valid_array(info, info_capacity), "invalid compile info buffer");
        auto [table, collection] = lower_config(*config);
        require(profile_count == table.players.size() && valid_array(profiles, profile_count), "invalid profiles array");
        for (std::size_t i = 0; i < table.players.size(); ++i)
            apply_profile(table.players[i], profiles[i], table.rules.pair_mode);
        if (info_capacity < collection.players.size()) {
            write_error(error, error_capacity, "compile info buffer requires one entry per coverage player");
            return short_buffer;
        }
        auto plan = std::make_unique<bj_plan_v2>(std::move(table), std::move(collection));
        const auto& metadata = plan->first.collector.info();
        for (std::size_t i = 0; i < metadata.size(); ++i) info[i] = describe(metadata[i]);
        *out_plan = plan.release();
        return ok;
    }, invalid_input);
}

int32_t bj_compile_options_v2(const bj_config_v2* config, const bj_profile_v2* profiles,
    uint64_t profile_count, const bj_options_v2* options, bj_plan_v2** out_plan,
    bj_info_v2* info, uint64_t info_capacity, char* error, uint64_t error_capacity) {
    return bj_compile_policies_v2(config, profiles, profile_count, options, nullptr, 0, out_plan,
                                  info, info_capacity, error, error_capacity);
}

int32_t bj_compile_policies_v2(const bj_config_v2* config, const bj_profile_v2* profiles,
    uint64_t profile_count, const bj_options_v2* options, const bj_policy_v2* policies,
    uint64_t policy_count, bj_plan_v2** out_plan, bj_info_v2* info, uint64_t info_capacity,
    char* error, uint64_t error_capacity) {
    if (valid_array(out_plan, 1)) *out_plan = nullptr;
    return boundary(error, error_capacity, invalid_input, invalid_input, [&] {
        require(valid_array(out_plan, 1), "invalid plan output");
        validate_header(config, "invalid config header", "unsupported config version");
        validate_header(options, "invalid options header", "unsupported options version");
        require(valid_array(info, info_capacity), "invalid compile info buffer");
        auto [table, collection] = lower_config(*config);
        require(profile_count == table.players.size() && valid_array(profiles, profile_count), "invalid profiles array");
        require(options->player_count == table.players.size() && valid_array(options->players, options->player_count), "invalid player options");
        require(!policy_count || (policy_count == table.players.size() && valid_array(policies, policy_count)),
                "invalid participation array");
        table.rules.double_hard = options->double_hard; table.rules.double_soft = options->double_soft;
        table.rules.early_upcards = options->early_upcards;
        table.rules.surrender_after_split = boolean(options->surrender_after_split, "invalid surrender_after_split");
        table.rules.surrender_multi = boolean(options->surrender_multi, "invalid surrender_multi");
        table.rules.hit_split_aces = boolean(options->hit_split_aces, "invalid hit_split_aces");
        require(options->dealer_sequence >= 0 && options->dealer_sequence <= 1, "invalid dealer sequence");
        require(options->liability >= 0 && options->liability <= 3, "invalid liability");
        table.rules.dealer_sequence = static_cast<bj::DealerSequence>(options->dealer_sequence);
        table.rules.liability = static_cast<bj::Liability>(options->liability);
        for (std::size_t i = 0; i < table.players.size(); ++i) {
            auto& player = table.players[i];
            const auto features = apply_profile(player, profiles[i], table.rules.pair_mode);
            // Early surrender follows the published four to eight deck list at every
            // deck count: https://wizardofodds.com/games/blackjack/surrender/
            // Other offers are declined.
            unsigned early_id = 3000000;
            for (int up = 1; up <= 10; ++up) {
                if (!(table.rules.early_upcards & (1u << up))) continue;
                bj::StrategyEntry fallback;
                fallback.source_id = early_id++; fallback.phase = bj::Phase::early;
                fallback.grid = bj::StrategyGrid::offer; fallback.upcard = up;
                fallback.actions = {bj::Action::decline};
                player.strategy.entries.push_back(fallback);
                for (int total = 4; total <= 17; ++total) {
                    // Against 2 through 9 no dealer blackjack is possible, so it matches late surrender.
                    const bool surrender = up == 1 ? (total >= 5 && total <= 7) || total >= 12 || (total == 4 && table.rules.soft17)
                        : up == 10 ? total >= 14 && total <= 16
                        : up == 9 && total == 16;
                    if (!surrender) continue;
                    auto entry = fallback; entry.source_id = early_id++;
                    entry.grid = bj::StrategyGrid::hard; entry.row = total;
                    entry.actions = {bj::Action::accept};
                    player.strategy.entries.push_back(std::move(entry));
                }
                // A pair of eights splits against a 9 when the rules allow it.
                if (up == 9 && table.rules.max_hands_per_spot > 1) {
                    auto entry = fallback; entry.source_id = early_id++;
                    entry.grid = bj::StrategyGrid::hard; entry.row = 16;
                    entry.composition = bj::CompositionKind::ranks;
                    entry.card_count = 2; entry.cards = {8, 8, 0};
                    player.strategy.entries.push_back(std::move(entry));
                }
            }
            const auto& option = options->players[i];
            const bool insure = boolean(option.insurance_enabled, "invalid insurance threshold flag");
            require(player.count || (!option.initial_running_count && !insure), "count settings require a counting player");
            require(!features.has_start || !option.initial_running_count,
                    "count start conflicts with nonzero initial_running_count");
            require(!features.has_insurance || !insure, "insurance strategy conflicts with insurance_enabled");
            if (player.count && !features.has_start)
                player.count->initial[table.decks - 1] = bj::Rational{option.initial_running_count};
            if (insure) {
                player.strategy.basic_only = false;
                bj::StrategyEntry entry;
                entry.source_id = insurance_option_source_id; entry.overlay = true;
                entry.phase = bj::Phase::insurance; entry.grid = bj::StrategyGrid::offer; entry.upcard = 1;
                entry.actions = {bj::Action::accept};
                entry.predicate = threshold(player, bj::CountComparison::at_least, option.insurance_threshold);
                player.strategy.entries.push_back(std::move(entry));
            }
            if (policy_count)
                apply_policy(player, config->players[i], policies[i], table.decks * bj::Card::face_count);
        }
        if (info_capacity < collection.players.size()) {
            write_error(error, error_capacity, "compile info buffer requires one entry per coverage player"); return short_buffer;
        }
        auto plan = std::make_unique<bj_plan_v2>(std::move(table), std::move(collection));
        const auto& metadata = plan->first.collector.info();
        for (std::size_t i = 0; i < metadata.size(); ++i) info[i] = describe(metadata[i]);
        *out_plan = plan.release(); return ok;
    }, invalid_input);
}

int32_t bj_builtin_chart_v2(int32_t decks, int32_t h17, int32_t das, uint8_t* actions,
    uint64_t capacity, char* error, uint64_t error_capacity) {
    return boundary(error, error_capacity, invalid_input, invalid_input, [&] {
        constexpr std::size_t slots = 5;
        require(decks >= 1 && decks <= 8, "Deck count must be one to eight");
        require(valid_array(actions, capacity), "invalid chart buffer");
        if (capacity < 36 * 10 * slots) {
            write_error(error, error_capacity, "chart buffer requires 1800 bytes");
            return short_buffer;
        }
        bj::Rules rules;
        rules.soft17 = boolean(h17, "h17 must be 0 or 1");
        rules.double_after_split = boolean(das, "das must be 0 or 1");
        auto chart = bj::StrategyDefinition::six_deck_basic();
        short_deck_chart(chart, decks, rules);
        std::fill_n(actions, 36 * 10 * slots, std::uint8_t{});
        const auto write = [&](const bj::StrategyEntry& entry) {
            if (entry.phase != bj::Phase::play) return;
            const int row = entry.grid == bj::StrategyGrid::hard ? entry.row - 4
                : entry.grid == bj::StrategyGrid::soft ? entry.row - 12 + 17 : entry.row - 1 + 26;
            auto* cell = actions + (static_cast<std::size_t>(row) * 10 + entry.upcard - 1) * slots;
            std::fill_n(cell, slots, std::uint8_t{});
            for (std::size_t i = 0; i < entry.actions.size(); ++i) cell[i] = static_cast<std::uint8_t>(entry.actions[i]);
        };
        for (const auto& entry : chart.entries) write(entry);
        // Same selection as CompiledStrategy: applicable variants, lowest priority first.
        std::stable_sort(chart.variants.begin(), chart.variants.end(),
            [](const auto& a, const auto& b) { return a.priority < b.priority; });
        for (const auto& variant : chart.variants) {
            if (decks < variant.first_deck || decks > variant.last_deck ||
                (variant.soft17 && *variant.soft17 != rules.soft17) ||
                (variant.double_after_split && *variant.double_after_split != rules.double_after_split)) continue;
            for (const auto& entry : variant.cells) write(entry);
        }
        return ok;
    });
}

void bj_release_v2(bj_plan_v2* plan) {
    delete plan;
}

int32_t bj_run_batch_v2(bj_plan_v2* plan, const bj_batch_v2* batch, const bj_buffers_v2* buffers,
                       bj_totals_v2* totals, char* error, uint64_t error_capacity) {
    return boundary(error, error_capacity, exhausted_shoe, internal_failure, [&] {
        require(valid_array(plan, 1), "invalid plan handle");
        require(valid_array(totals, 1), "invalid batch totals output");
        validate_header(batch, "invalid batch header", "unsupported batch version");
        validate_header(buffers, "invalid buffers header", "unsupported buffers version");
        validate_buffers(*buffers);

        auto result = run(*plan, *batch);
        const auto required = totals_for(result);
        if (!fits(required, *buffers)) {
            totals->rows = required.rows;
            totals->narrow = required.narrow;
            totals->wide = required.wide;
            totals->extras = required.extras;
            totals->joint = required.joint;
            plan->hold(result.identity, {batch->faces, static_cast<std::size_t>(batch->face_count)}, std::move(result));
            return short_buffer;
        }
        copy_results(result, *buffers);
        *totals = required;
        return ok;
    });
}
