#include "fast.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <map>
#include <stdexcept>
#include <tuple>
#include <type_traits>

namespace bj::fast {
namespace {

static_assert(std::is_trivially_copyable_v<Game> && std::is_standard_layout_v<Game>);
static_assert(hit == int(Action::hit) && stand == int(Action::stand) && double_down == int(Action::double_down) &&
              split == int(Action::split) && surrender == int(Action::surrender) && accept == int(Action::accept));

constexpr std::int64_t max_ticks = 1 << 20;
constexpr std::int64_t max_slot_entries = 1 << 20;
constexpr int max_choices = UINT16_MAX - first_choice;

// Collects the tables behind the header, each aligned to eight bytes.
class Builder {
public:
    Builder() : words_(words(sizeof(Game))) {}

    template<class T>
    std::uint32_t append(const std::vector<T>& values) {
        const auto offset = words_.size() * sizeof(std::uint64_t);
        words_.resize(words_.size() + words(values.size() * sizeof(T)));
        if (!values.empty())
            std::memcpy(reinterpret_cast<unsigned char*>(words_.data()) + offset, values.data(), values.size() * sizeof(T));
        return static_cast<std::uint32_t>(offset);
    }
    std::shared_ptr<const Block> finish(const Game& game) {
        std::memcpy(words_.data(), &game, sizeof(Game));
        return std::make_shared<const Block>(std::move(words_));
    }

private:
    static std::size_t words(std::size_t bytes) { return (bytes + 7) / 8; }
    std::vector<std::uint64_t> words_;
};

bool always_plays(const Participation& policy) {
    if (!policy.initially_playing) return false;
    const auto never = [](const Gate& gate) { return std::holds_alternative<bool>(gate) && !std::get<bool>(gate); };
    return std::all_of(policy.bands.begin(), policy.bands.end(), [&](const DepthBand& band) {
        return never(band.leave) && never(band.second);
    });
}

struct Unsupported {};

} // namespace

// Reads the frozen tables that the general engine plays from.
struct Compiler {
    explicit Compiler(const TablePlan& plan) : table(plan), size(plan.decks_ * Card::face_count) {}

    const TablePlan& table;
    int size;
    std::vector<const CompiledCount*> counts;
    std::vector<Choice> choices;
    std::vector<std::int32_t> limits;
    std::map<std::vector<std::tuple<std::int32_t, int, int>>, int> known_choices;

    using Predicate = std::tuple<int, int, std::int64_t, std::int64_t, int>;
    using Limits = std::map<Predicate, std::int32_t>;

    int count(const CompiledCount& definition) {
        const auto& grid = definition.primary_;
        if (definition.basis_ != CountBasis::dealt || grid.minimum < -max_ticks || grid.maximum > max_ticks)
            throw Unsupported{};
        for (const auto& conversion : definition.conversions_)
            if (conversion.lookup_index >= 0 || conversion.factor.numerator <= 0) throw Unsupported{};
        for (std::size_t i = 0; i < counts.size(); ++i)
            if (counts[i]->primary_.tags == grid.tags && counts[i]->primary_.initial == grid.initial &&
                counts[i]->primary_.minimum == grid.minimum && counts[i]->primary_.maximum == grid.maximum)
                return static_cast<int>(i);
        if (counts.size() == max_counts) throw Unsupported{};
        counts.push_back(&definition);
        return static_cast<int>(counts.size()) - 1;
    }

    // Conversions rise with the running count, so each predicate changes once per depth.
    std::int32_t limit(const CompiledCount& definition, const CountPredicate& predicate, bool below, Limits& known) {
        const Predicate key{int(predicate.signal), int(predicate.comparison), predicate.threshold.numerator,
                            predicate.threshold.denominator, int(predicate.rounding_override)};
        const auto [found, inserted] = known.emplace(key, static_cast<std::int32_t>(limits.size()));
        if (!inserted) return found->second;
        for (int dealt = 0; dealt <= size; ++dealt) {
            std::int64_t low = definition.primary_.minimum, high = definition.primary_.maximum + 1;
            while (low < high) {
                const auto middle = low + (high - low) / 2;
                if (matches(predicate, definition.snapshot(middle, dealt)) != below) high = middle;
                else low = middle + 1;
            }
            limits.push_back(static_cast<std::int32_t>(low));
        }
        return found->second;
    }

    std::uint16_t code(const std::vector<StrategyChoice>& options, const CompiledCount& definition, Limits& known) {
        if (options.empty()) return 0;
        if (options.front().predicate.signal == CountSignal::always)
            return static_cast<std::uint16_t>(options.front().action);
        std::vector<std::tuple<std::int32_t, int, int>> list;
        for (const auto& option : options) {
            const auto comparison = option.predicate.comparison;
            const bool below = comparison == CountComparison::at_most || comparison == CountComparison::less;
            const bool always = option.predicate.signal == CountSignal::always;
            list.emplace_back(always ? -1 : limit(definition, option.predicate, below, known), int(option.action),
                              !always && below);
            if (always) break;
        }
        if (std::get<0>(list.back()) >= 0) list.emplace_back(-1, 0, 0);
        const auto [found, inserted] = known_choices.emplace(list, static_cast<int>(choices.size()));
        if (inserted) {
            if (choices.size() + list.size() > max_choices) throw Unsupported{};
            for (const auto& [first, action, below] : list)
                choices.push_back({first, static_cast<std::uint8_t>(action), static_cast<std::uint8_t>(below)});
        }
        return static_cast<std::uint16_t>(first_choice + found->second);
    }

    std::vector<std::uint16_t> plays(const CompiledStrategy& strategy, const CompiledCount& definition, Limits& known) {
        std::vector<std::uint16_t> result(play_cells);
        const auto fill = [&](int row, int pair, bool soft, int total) {
            for (int from_split = 0; from_split < 2; ++from_split)
                for (int upcard = 1; upcard <= 10; ++upcard)
                    for (int legal = 1; legal < legal_stride; ++legal) {
                        const int mask = int(Action::stand) | (legal & may_hit ? hit : 0) |
                            (legal & may_double ? double_down : 0) | (legal & may_split ? split : 0) |
                            (legal & may_surrender ? surrender : 0);
                        result[play_cell(from_split != 0, row, upcard, legal)] = code(
                            strategy.choices(Phase::play, from_split != 0, pair, soft, total, upcard, mask), definition, known);
                    }
        };
        for (int total = 4; total <= 20; ++total) fill(total + hard_row, 0, false, total);
        for (int total = 12; total <= 20; ++total) fill(total + soft_row, 0, true, total);
        for (int value = 1; value <= 10; ++value) fill(pair_row + value, value, value == 1, value == 1 ? 12 : 2 * value);
        return result;
    }

    std::vector<std::uint16_t> insurance(const CompiledStrategy& strategy, const CompiledCount& definition, Limits& known) {
        std::vector<std::uint16_t> result(insurance_cells);
        for (int soft = 0; soft < 2; ++soft)
            for (int total = soft ? 12 : 4; total <= (soft ? 21 : 20); ++total)
                result[soft * 22 + total] = code(strategy.choices(Phase::insurance, false, 0, soft != 0, total, 1,
                    int(Action::accept) | int(Action::decline)), definition, known);
        return result;
    }

    std::shared_ptr<const Block> build(const std::vector<RecordPlan>& records) {
        const auto& rules = table.rules_.value();
        const auto* cut = std::get_if<Cut>(&table.stop_);
        const auto seats = table.seats_.size();
        if (!cut || rules.dealer_sequence != DealerSequence::american_peek || rules.early_upcards ||
            rules.max_hands_per_spot > max_hands || seats > max_seats || seats != table.players_.size() ||
            records.size() > max_seats || table.rules_.spot_bound_ticks() > max_ticks) throw Unsupported{};

        Builder builder;
        Game game{};
        game.size = size;
        game.stop = size - cut->remaining;
        game.burns = table.burns_;
        game.expose_burns = table.expose_burns_;
        game.seats = static_cast<int>(seats);
        game.records = static_cast<int>(records.size());
        game.scale = static_cast<std::int32_t>(table.rules_.scale());
        game.natural = static_cast<std::int32_t>(table.rules_.natural_ticks());
        game.hands = rules.max_hands_per_spot;
        game.double_hard = rules.double_hard;
        game.double_soft = rules.double_soft;
        game.late_upcards = rules.late_upcards;
        game.soft17 = rules.soft17;
        game.double_after_split = rules.double_after_split;
        game.resplit_aces = rules.resplit_aces;
        game.hit_split_aces = rules.hit_split_aces;
        game.surrender_after_split = rules.surrender_after_split;
        game.surrender_multi = rules.surrender_multi;
        game.insurance = rules.insurance != Insurance::disabled;
        game.naturals_only = rules.insurance == Insurance::naturals_only;
        // Card bits hold the value in the low four bits and the extra rank in the top two.
        game.pair_mask = rules.pair_mode == PairMode::equal_value ? 0x0f : 0xcf;

        std::vector<int> seat_of(seats);
        for (std::size_t seat = 0; seat < seats; ++seat) {
            const auto id = table.seats_[seat].seat.player;
            seat_of[id] = static_cast<int>(seat);
            const auto& player = table.players_[id];
            if (!always_plays(player.policy) || player.strategy.has_exact()) throw Unsupported{};
            const auto& insuring = player.insurance ? *player.insurance : player.count;
            Limits play_limits, insurance_limits;
            auto& output = game.players[seat];
            const bool counts_cards = player.strategy.requires_count();
            output.play_count = counts_cards ? count(player.count) : 0;
            output.insurance_count = counts_cards ? count(insuring) : 0;
            output.plays = builder.append(plays(player.strategy, player.count, play_limits));
            if (game.insurance)
                output.insurance = builder.append(insurance(player.strategy, insuring, insurance_limits));
        }

        std::uint32_t first_row = 0;
        for (std::size_t i = 0; i < records.size(); ++i) {
            const auto& plan = records[i];
            const auto& player = table.players_[plan.player];
            const auto& definition = player.bet ? *player.bet : player.count;
            if (plan.rows > UINT16_MAX) throw Unsupported{};
            auto& record = game.record[i];
            record.seat = seat_of[plan.player];
            record.rows = plan.rows;
            record.first_row = first_row;
            first_row += plan.rows;
            std::int64_t width = 1;
            if (plan.counting) {
                record.count = count(definition);
                record.minimum = static_cast<std::int32_t>(definition.primary_.minimum);
                record.scale = 1;
                width = definition.primary_.maximum - definition.primary_.minimum + 1;
            }
            if (width * game.stop > max_slot_entries) throw Unsupported{};
            record.width = static_cast<std::int32_t>(width);
            std::vector<std::uint16_t> slots;
            slots.reserve(static_cast<std::size_t>(width * game.stop));
            for (int depth = 0; depth < game.stop; ++depth)
                for (std::int64_t running = 0; running < width; ++running) {
                    std::optional<CountSnapshot> snapshot;
                    if (plan.counting) snapshot = definition.snapshot(definition.primary_.minimum + running, depth);
                    slots.push_back(static_cast<std::uint16_t>(plan.row(depth, snapshot)));
                }
            record.slots = builder.append(slots);
        }

        // Round up so the round loop is compiled for a few fixed widths.
        game.counts = 1;
        while (game.counts < static_cast<int>(counts.size())) game.counts *= 2;
        std::vector<std::int32_t> tags(256 * static_cast<std::size_t>(game.counts));
        for (std::size_t i = 0; i < counts.size(); ++i) {
            const auto& grid = counts[i]->primary_;
            game.initial[i] = static_cast<std::int32_t>(grid.initial);
            for (int face = 0; face < Card::face_count; ++face) {
                const auto card = Card::from_face(face).bits();
                tags[card * static_cast<std::size_t>(game.counts) + i] = static_cast<std::int32_t>(grid.tags[card]);
            }
        }
        game.tags = builder.append(tags);
        game.choices = builder.append(choices);
        game.limits = builder.append(limits);
        std::vector<std::uint8_t> cards;
        for (int i = 0; i < size; ++i) cards.push_back(Card::from_face(i % Card::face_count).bits());
        game.template_cards = builder.append(cards);
        return builder.finish(game);
    }
};

std::shared_ptr<const Block> compile(const TablePlan& table, const std::vector<RecordPlan>& records) {
    try {
        return Compiler{table}.build(records);
    } catch (const Unsupported&) {
        return nullptr;
    }
}

void fail(Status status) {
    if (status == Status::exhausted) throw std::out_of_range("shoe exhausted");
    throw std::logic_error("strategy produced no legal action");
}

Tally::Tally(std::shared_ptr<const Block> block) : block_(std::move(block)) {
    const auto& game = block_->game();
    std::size_t rows = 0;
    for (int i = 0; i < game.records; ++i) rows += game.record[i].rows;
    rows_.resize(rows);
}

template<int Counts>
std::uint64_t Tally::run(Stream& stream, std::uint64_t shoes) {
    // Local copies let the compiler keep the hot state in registers.
    const Game& game = block_->game();
    auto local = stream;
    Deck deck(game, local);
    std::uint64_t rounds = 0;
    const int records = game.records;
    const auto record = [&](int depth, const std::int32_t* running, const Spot* spots) {
        ++rounds;
        for (int i = 0; i < records; ++i) {
            const auto& r = game.record[i];
            const auto slot = at<std::uint16_t>(game, r.slots)[
                depth * r.width + (running[r.count] - r.minimum) * r.scale];
            auto& row = rows_[r.first_row + slot];
            const auto& spot = spots[r.seat];
            ++row.rounds;
            row.splits += spot.splits;
            row.x += spot.net;
            row.xx += std::int64_t{spot.net} * spot.net;
        }
    };
    for (std::uint64_t i = 0; i < shoes; ++i) {
        deck.shuffle();
        const auto status = play_shoe<Counts>(game, deck, record);
        if (status != Status::ok) fail(status);
    }
    stream = local;
    return rounds;
}

std::uint64_t Tally::run(Stream& stream, std::uint64_t shoes) {
    switch (block_->game().counts) {
    case 1: return run<1>(stream, shoes);
    case 2: return run<2>(stream, shoes);
    case 4: return run<4>(stream, shoes);
    default: return run<8>(stream, shoes);
    }
}

} // namespace bj::fast
