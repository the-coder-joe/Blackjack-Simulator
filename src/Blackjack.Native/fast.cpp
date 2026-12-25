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
static_assert(int(Mode::watching) == int(bj::Mode::watching) && int(Mode::playing) == int(bj::Mode::playing) &&
              int(Mode::away) == int(bj::Mode::away) && lost == int(bj::loss) && pushed == int(bj::push) && won == int(bj::win));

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
    return policy.initially_playing && std::all_of(policy.bands.begin(), policy.bands.end(), [](const DepthBand& band) {
        return std::holds_alternative<bool>(band.leave) && !std::get<bool>(band.leave);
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

    // Answers to insurance or early surrender by soft and total.
    void offers(std::vector<std::uint16_t>& result, Phase phase, int upcard, const CompiledStrategy& strategy,
                const CompiledCount& definition, Limits& known) {
        const auto first = result.size();
        result.resize(first + offer_cells);
        for (int soft = 0; soft < 2; ++soft)
            for (int total = soft ? 12 : 4; total <= (soft ? 21 : 20); ++total)
                result[first + soft * 22 + total] = code(strategy.choices(phase, false, 0, soft != 0, total, upcard,
                    int(Action::accept) | int(Action::decline)), definition, known);
    }

    std::uint16_t gate(const bj::Gate& value, const CompiledCount& definition, Limits& known) {
        if (const auto* constant = std::get_if<bool>(&value)) return *constant ? yes : no;
        return code({{std::get<CountPredicate>(value), static_cast<Action>(yes)}, {{}, static_cast<Action>(no)}},
                    definition, known);
    }

    Policy policy(const Participation& input, const std::vector<int>& band_at, const CompiledCount& definition,
                  Builder& builder) {
        Policy result{};
        result.last_entry = input.last_entry;
        result.wait_rounds = input.wait_rounds;
        result.search_rounds = input.search_rounds;
        result.initially_playing = input.initially_playing;
        result.allow_return = input.allow_return;
        result.blocked_outcomes = static_cast<std::uint8_t>(input.blocked_outcomes);
        result.shuffle_on_exit = input.shuffle_on_exit;
        Limits known;
        bool counts_cards = false;
        std::vector<std::uint16_t> gates;
        for (const auto& band : input.bands)
            for (const auto* value : {&band.enter, &band.leave, &band.abandon, &band.second}) {
                counts_cards |= std::holds_alternative<CountPredicate>(*value);
                gates.push_back(gate(*value, definition, known));
            }
        if (counts_cards) result.count = count(definition);
        result.gates = builder.append(gates);
        result.bands = builder.append(std::vector<std::uint16_t>(band_at.begin(), band_at.end()));
        return result;
    }

    std::shared_ptr<const Block> build(const std::vector<RecordPlan>& records) {
        const auto& rules = table.rules_.value();
        const auto* cut = std::get_if<Cut>(&table.stop_);
        const auto seats = table.seats_.size(), players = table.players_.size();
        // Every player has a seat, so the seat limit also bounds players and records.
        if (rules.dealer_sequence != DealerSequence::american_peek ||
            rules.max_hands_per_spot > max_hands || seats > max_seats || table.rules_.spot_bound_ticks() > max_ticks) throw Unsupported{};

        Builder builder;
        Game game{};
        game.size = size;
        game.stop = cut ? size - cut->remaining : size;
        game.fixed_rounds = cut ? 0 : std::get<FixedRounds>(table.stop_).rounds;
        game.burns = table.burns_;
        game.expose_burns = table.expose_burns_;
        game.seats = static_cast<int>(seats);
        game.players = static_cast<int>(players);
        game.records = static_cast<int>(records.size());
        game.scale = static_cast<std::int32_t>(table.rules_.scale());
        game.natural = static_cast<std::int32_t>(table.rules_.natural_ticks());
        game.hands = rules.max_hands_per_spot;
        game.double_hard = rules.double_hard;
        game.double_soft = rules.double_soft;
        game.early_upcards = rules.early_upcards;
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

        game.full = seats != players;
        for (std::size_t i = 0; i < seats; ++i) game.seat[i] = {table.seats_[i].seat.player, table.seats_[i].seat.slot};
        for (std::size_t i = 0; i < players; ++i) {
            const auto& player = table.players_[i];
            if (player.strategy.has_exact()) throw Unsupported{};
            const auto& insuring = player.insurance ? *player.insurance : player.count;
            Limits play_limits, insurance_limits;
            auto& output = game.player[i];
            const bool counts_cards = player.strategy.requires_count();
            output.play_count = counts_cards ? count(player.count) : 0;
            output.insurance_count = counts_cards ? count(insuring) : 0;
            output.plays = builder.append(plays(player.strategy, player.count, play_limits));
            if (game.insurance) {
                std::vector<std::uint16_t> answers;
                offers(answers, Phase::insurance, 1, player.strategy, insuring, insurance_limits);
                output.insurance = builder.append(answers);
            }
            if (game.early_upcards) {
                std::vector<std::uint16_t> answers;
                for (int upcard = 0; upcard <= 10; ++upcard) {
                    if (game.early_upcards >> upcard & 1)
                        offers(answers, Phase::early, upcard, player.strategy, player.count, play_limits);
                    else answers.resize(answers.size() + offer_cells);
                }
                output.early = builder.append(answers);
            }
            if (!always_plays(player.policy)) game.full = 1;
            game.policy[i] = policy(player.policy, player.band_at, player.bet ? *player.bet : player.count, builder);
        }

        std::uint32_t first = 0;
        for (std::size_t i = 0; i < records.size(); ++i) {
            const auto& plan = records[i];
            const auto& player = table.players_[plan.player];
            const auto& definition = player.bet ? *player.bet : player.count;
            if (plan.slots > UINT16_MAX) throw Unsupported{};
            if (plan.two_spots || plan.higher || plan.signs || plan.actions) game.full = 1;
            auto& record = game.record[i];
            record.player = plan.player;
            record.second_seat = -1;
            for (std::size_t seat = 0; seat < seats; ++seat)
                if (game.seat[seat].player == plan.player)
                    (game.seat[seat].slot == 1 ? record.first_seat : record.second_seat) = static_cast<std::int32_t>(seat);
            record.stride = plan.slots;
            record.away_row = plan.slots * (plan.two_spots ? 3 : 2);
            record.rows = record.away_row + 2;
            record.fields = plan.two_spots ? xy_field + 1 : xx_field + 1;
            const auto extend = [&](bool wanted, std::uint32_t size) {
                if (!wanted) return 0u;
                const auto position = record.fields;
                record.fields += size;
                return position;
            };
            record.higher = extend(plan.higher, plan.two_spots ? 9 : 2);
            record.signs = extend(plan.signs, 3);
            record.actions = extend(plan.actions, 6);
            record.first = first;
            first += record.rows * record.fields;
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
                    slots.push_back(static_cast<std::uint16_t>(plan.slot(depth, snapshot)));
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
    if (status == Status::empty_table) throw std::runtime_error("no active seat at shoe opening");
    throw std::logic_error("strategy produced no legal action");
}

Tally::Tally(std::shared_ptr<const Block> block) : block_(std::move(block)) {
    const auto& game = block_->game();
    std::size_t values = 0;
    for (int i = 0; i < game.records; ++i) {
        const auto& record = game.record[i];
        values += std::size_t{record.rows} * record.fields;
        used_.emplace_back((record.rows + 63) / 64);
    }
    values_.resize(values);
}

template<bool Full>
struct Tally::Recorder {
    Tally& tally;
    const Game& game;
    std::int64_t* const totals;
    const int records;
    std::uint64_t rounds = 0;

    std::int64_t* row(int index, std::uint32_t row, std::int64_t count) {
        const auto& record = game.record[index];
        auto* values = totals + record.first + std::size_t{row} * (Full ? record.fields : std::uint32_t{xx_field + 1});
        if (!values[rounds_field]) tally.used_[index][row / 64] |= std::uint64_t{1} << (row % 64);
        values[rounds_field] += count;
        return values;
    }

    void round(int depth, const std::int32_t* running, const Participant* players, const Spot* spots) {
        ++rounds;
        for (int i = 0; i < records; ++i) {
            const auto& r = game.record[i];
            if (Full && players[r.player].mode == Mode::away) {
                row(i, r.away_row, 1);
                continue;
            }
            const std::uint32_t slot = at<std::uint16_t>(game, r.slots)[
                depth * r.width + (running[r.count] - r.minimum) * r.scale];
            const int bets = Full ? players[r.player].spots : 1;
            auto* values = row(i, bets * r.stride + slot, 1);
            if (!bets) continue;
            const auto& first = spots[r.first_seat];
            const std::int64_t x = first.net;
            values[splits_field] += first.splits;
            values[x_field] += x;
            values[xx_field] += x * x;
            if constexpr (Full) extras(r, values, x, first, bets == 2 ? &spots[r.second_seat] : nullptr);
        }
    }

    void extras(const Record& r, std::int64_t* values, std::int64_t x, const Spot& first, const Spot* second) {
        const std::int64_t y = second ? second->net : 0;
        if (second) {
            values[splits_field] += second->splits;
            values[y_field] += y;
            values[yy_field] += y * y;
            values[xy_field] += x * y;
        }
        if (r.higher) {
            auto* sums = values + r.higher;
            if (r.second_seat < 0) {
                sums[0] += x * x * x;
                sums[1] += x * x * x * x;
            } else {
                // Descending powers of x, as in the exported columns.
                const std::int64_t xx = x * x, xy = x * y, yy = y * y;
                const std::int64_t terms[]{xx * x, xx * y, x * yy, yy * y, xx * xx, xx * xy, xx * yy, xy * yy, yy * yy};
                for (int i = 0; i < 9; ++i) sums[i] += terms[i];
            }
        }
        if (r.signs) ++values[r.signs + 1 + (x + y > 0) - (x + y < 0)];
        if (r.actions)
            for (int i = 0; i < 6; ++i) values[r.actions + i] += first.actions[i] + (second ? second->actions[i] : 0);
    }

    void finish(const Participant* players) {
        for (int i = 0; i < game.records; ++i) {
            const auto search = players[game.record[i].player].search;
            if (search) row(i, game.record[i].away_row + 1, search);
        }
    }
};

std::uint64_t Tally::run(Stream& stream, std::uint64_t shoes) {
    const Game& game = block_->game();
    return dispatch(game, [&]<int Counts, bool Full>() {
        // Local copies let the compiler keep the hot state in registers.
        auto local = stream;
        Deck deck(game, local);
        Recorder<Full> recorder{*this, game, values_.data(), game.records};
        for (std::uint64_t i = 0; i < shoes; ++i) {
            deck.shuffle();
            const auto status = play_shoe<Counts, Full>(game, deck, recorder);
            if (status != Status::ok) fail(status);
        }
        stream = local;
        return recorder.rounds;
    });
}

} // namespace bj::fast
