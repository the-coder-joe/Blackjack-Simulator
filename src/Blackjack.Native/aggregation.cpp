#include "aggregation.hpp"
#include "fast.hpp"
#include "histogram.hpp"

#include <algorithm>
#include <stdexcept>
#include <type_traits>
#include <utility>

namespace bj {
namespace {
using U = std::uint64_t;
using I = std::int64_t;
using Index = std::uint32_t;
constexpr std::pair<int,int> powers[] = {
    {1,0}, {0,1}, {2,0}, {0,2}, {1,1},
    {3,0}, {2,1}, {1,2}, {0,3},
    {4,0}, {3,1}, {2,2}, {1,3}, {0,4}
};

void require(bool valid, const char* message) {
    if (!valid) throw std::invalid_argument(message);
}

U product(U a, U b) {
    if (b && a > UINT64_MAX / b) throw std::overflow_error("collection size or counter exceeds 64 bits");
    return a * b;
}

void add(U& counter, U amount) {
    if (amount > UINT64_MAX - counter) throw std::overflow_error("collection counter overflow");
    counter += amount;
}

struct Tallies {
    U rounds{}, original{}, splits{};
};

struct Observation {
    I x{}, y{};
    U splits{};
    Actions decisions{};
};

Moment column(int a, int b, int width, size_t size) {
    Moment result{a,b,width,{}};
    if (width == 64) result.sums.emplace<0>(size);
    else result.sums.emplace<1>(size);
    return result;
}

void update(Moment& m, Index slot, I x, I y) {
    if (m.width == 64) {
        auto& sum = std::get<0>(m.sums)[slot];
        I term = 1;
        for (int i = 0; i < m.a; ++i) term = checked_mul(term, x);
        for (int i = 0; i < m.b; ++i) term = checked_mul(term, y);
        sum = checked_add(sum, term);
    } else {
        auto& sum = std::get<1>(m.sums)[slot];
        Wide term = widen(1);
        for (int i = 0; i < m.a; ++i) term = checked_mul(term, x);
        for (int i = 0; i < m.b; ++i) term = checked_mul(term, y);
        sum = checked_add(sum, term);
    }
}

// Dense ordering is (activity, count, depth), followed by two idle slots.
// A histogram key uses the first dense slot of its coarser band.
struct Layout {
    Coverage coverage;
    bool two;
    Index depths, counts, observed;
    std::vector<Index> depth_at;

    Layout(Coverage c, const TableConfig& table) : coverage(c), two(false) {
        const auto& player = table.players.at(c.player);
        const int size = table.decks * Card::face_count;
        const auto cut = std::get_if<Cut>(&table.stop);
        const int limit = size - (cut ? cut->remaining : 0);
        require(!(c.flags & ~15u), "unknown collection flag");
        require(c.depth_width > 0 && c.depth_width <= size, "invalid depth width");
        require(c.minimum <= c.maximum && c.steps > 0, "invalid count keys");
        if (c.signal) {
            require(player.count.has_value(), "count coverage requires an observer");
            require(*c.signal == CountSignal::running ||
                    ((*c.signal == CountSignal::raw || *c.signal == CountSignal::rounded) &&
                     player.count->mode == CountMode::true_count), "incompatible count signal");
            require(*c.signal != CountSignal::rounded || c.steps == 1,
                    "use raw true count for fractional resolution");
            quantize({0}, c.steps, c.rounding);
            if (*c.signal == CountSignal::rounded) coverage.rounding = player.count->final_rounding;
        }
        const U count_size = c.signal ? I(c.maximum) - c.minimum + 1 : 1;
        depths = (limit - 1) / c.depth_width + 1;
        require(c.histogram_count_width > 0 && c.histogram_depth_factor > 0 &&
                U(c.histogram_count_width) <= count_size && U(c.histogram_depth_factor) <= depths,
                "invalid histogram grouping");
        require((c.flags & distribution) ||
                (c.histogram_count_width == 1 && c.histogram_depth_factor == 1),
                "histogram grouping requires distribution coverage");
        for (const auto& reservation : table.seats)
            if (reservation.seat == Seat{c.player, 2}) two = true;
        const U cells = product(product(depths, count_size), two ? 3 : 2);
        if (cells > UINT32_MAX - 2) throw std::length_error("too many dense collection slots");
        counts = static_cast<Index>(count_size);
        observed = static_cast<Index>(cells);
        for (int i = 0; i < limit; ++i) depth_at.push_back(i / c.depth_width);
    }

    Index index(int depth, const Opening& opening) const {
        if (opening.after == Mode::away) return observed;
        Index bin = 0;
        const auto& c = coverage;
        if (c.signal) {
            const auto& snapshot = opening.prebet.value();
            const I value = *c.signal == CountSignal::rounded ? snapshot.rounded :
                quantize(*c.signal == CountSignal::raw ? snapshot.raw : snapshot.running,
                         c.steps, c.rounding);
            bin = static_cast<Index>(std::clamp<I>(value, c.minimum, c.maximum) - c.minimum);
        }
        return (opening.spots * counts + bin) * depths + depth_at.at(depth);
    }

    Index coarsen(Index id) const {
        const Index depth = id % depths, count = (id / depths) % counts;
        return id - depth % coverage.histogram_depth_factor -
               (count % coverage.histogram_count_width) * depths;
    }

    Bucket key(Index id) const {
        if (id >= observed) return {id == observed ? 3 : 4, std::nullopt, 0};
        Bucket result{int(id / depths / counts), std::nullopt, int(id % depths) * coverage.depth_width};
        if (coverage.signal) result.count = int(I(coverage.minimum) + (id / depths) % counts);
        return result;
    }
};

CollectionInfo describe(const Layout& layout, const CompiledRules& rules, U rounds) {
    CollectionInfo info{layout.coverage, {}, U(layout.observed) + 2, 0};
    U stride = sizeof(Tallies) + sizeof(Index);
    const auto flags = layout.coverage.flags;
    if (flags & signs) stride += sizeof(Signs);
    if (flags & actions) stride += sizeof(Actions);
    for (auto [a,b] : powers) {
        if (a + b > 2 && !(flags & higher)) break;
        const int width = moment_width(rules.spot_bound_ticks(), rounds, a+b);
        info.widths.push_back(width);
        if (layout.two || !b) stride += width / 8;
    }
    info.bytes = product(info.slots, stride);
    add(info.bytes, layout.depth_at.capacity() * sizeof(Index));
    return info;
}

struct Accumulator {
    Layout layout;
    std::vector<Tallies> tallies;
    std::vector<Index> occupied;
    std::vector<Moment> columns;
    std::vector<Signs> outcomes;
    std::vector<Actions> decisions;
    std::unique_ptr<Histogram> histogram;
    Observation pending;

    Accumulator(Layout mapping, const CollectionInfo& info, size_t histogram_budget)
        : layout(std::move(mapping)), tallies(info.slots) {
        occupied.reserve(info.slots);
        for (size_t i = 0; i < info.widths.size(); ++i) {
            const auto [a,b] = powers[i];
            columns.push_back(column(a,b,info.widths[i], layout.two || !b ? info.slots : 0));
        }
        if (info.coverage.flags & signs) outcomes.resize(info.slots);
        if (info.coverage.flags & actions) decisions.resize(info.slots);
        if (info.coverage.flags & distribution) histogram = std::make_unique<Histogram>(histogram_budget);
    }

    void reset() {
        for (Index id : occupied) {
            tallies[id] = {};
            if (!outcomes.empty()) outcomes[id] = {};
            if (!decisions.empty()) decisions[id] = {};
            for (auto& m : columns) {
                if (layout.two || !m.b) std::visit([id](auto& cells) { cells[id] = {}; }, m.sums);
            }
        }
        pending = {};
        if (histogram && !occupied.empty()) histogram->reset();
        occupied.clear();
    }

    void record(Index id, int spots, U repetitions = 1) {
        auto& t = tallies.at(id);
        if (!t.rounds) occupied.push_back(id);
        add(t.rounds, repetitions);
        if (!spots) return;
        const auto [x,y,splits,events] = pending;
        pending = {};
        add(t.original, spots);
        add(t.splits, splits);
        for (auto& m : columns) {
            if (spots == 2 || !m.b) update(m, id, x, y);
        }
        if (!outcomes.empty()) {
            // Compare x against -y without evaluating a potentially overflowing x+y.
            int sign = y == INT64_MIN ? 0 : 1 + (x > -y) - (x < -y);
            add(outcomes[id][sign], 1);
        }
        if (!decisions.empty()) {
            for (size_t i = 0; i < events.size(); ++i) add(decisions[id][i], events[i]);
        }
        if (histogram) histogram->add(layout.coarsen(id), x, y);
    }

    PlayerRows export_rows() {
        std::sort(occupied.begin(), occupied.end());
        PlayerRows out;
        out.coverage = layout.coverage;
        out.rows.reserve(occupied.size());
        for (Index id : occupied) {
            const auto& t = tallies[id];
            out.rows.push_back({layout.key(id), t.rounds, t.original, t.splits});
            if (!outcomes.empty()) out.sign_counts.push_back(outcomes[id]);
            if (!decisions.empty()) out.action_counts.push_back(decisions[id]);
        }
        for (const auto& m : columns) {
            auto exported = column(m.a, m.b, m.width, occupied.size());
            if (layout.two || !m.b) {
                std::visit([&](const auto& cells) {
                    auto& dest = std::get<std::decay_t<decltype(cells)>>(exported.sums);
                    for (size_t i = 0; i < occupied.size(); ++i) dest[i] = cells[occupied[i]];
                }, m.sums);
            }
            out.moments.push_back(std::move(exported));
        }
        if (histogram) {
            for (const auto& entry : histogram->entries())
                out.histogram.push_back({layout.key(entry.bucket), entry.x, entry.y, entry.frequency});
        }
        return out;
    }
};
} // namespace

Wide Moment::at(size_t row) const {
    return width == 64 ? widen(std::get<0>(sums).at(row)) : std::get<1>(sums).at(row);
}

// The fast engine records everything except histograms when every total fits in 64 bits.
std::shared_ptr<const fast::Block> compile_fast(const TablePlan& table, const std::vector<Layout>& layouts,
                                                const std::vector<CollectionInfo>& metadata) {
    std::vector<fast::RecordPlan> records;
    for (size_t i = 0; i < layouts.size(); ++i) {
        const auto& layout = layouts[i];
        const auto flags = layout.coverage.flags;
        const U slots = U(layout.counts) * layout.depths;
        if ((flags & distribution) || slots > UINT16_MAX ||
            std::ranges::any_of(metadata[i].widths, [](int width) { return width != 64; })) return nullptr;
        records.push_back({layout.coverage.player, layout.coverage.signal.has_value(), layout.two,
            (flags & higher) != 0, (flags & signs) != 0, (flags & actions) != 0, static_cast<Index>(slots),
            [&layout](int depth, const std::optional<CountSnapshot>& count) {
                return layout.index(depth, {Mode::watching, Mode::watching, 0, 0, 0, false, count});
            }});
    }
    return fast::compile(table, records);
}

struct Collector::Impl final : TableSink {
    std::shared_ptr<const TablePlan> table;
    int decks;
    I scale;
    U cap;
    size_t dense_bytes{};
    size_t share{};
    std::vector<CollectionInfo> metadata;
    std::vector<Layout> layouts;
    std::vector<Accumulator> workers; // general engine only, created on first use
    std::shared_ptr<const fast::Block> game;
    std::optional<fast::Tally> tally;
    std::vector<int> mapping;
    RunOptions options;

    Impl(const TableConfig& config, CollectionPlan plan)
        : table(std::make_shared<const TablePlan>(config)), decks(config.decks),
          cap(plan.max_shoes), mapping(config.players.size(), -1) {
        require(cap > 0, "batch cap must be positive");
        const CompiledRules rules(config.rules);
        scale = rules.scale();
        if (plan.players.empty()) {
            Coverage focal;
            focal.player = config.focal_player;
            const auto& count = config.players.at(focal.player).count;
            if (!count) focal.signal.reset();
            else if (count->mode == CountMode::running) focal.signal = CountSignal::running;
            plan.players.push_back(focal);
        }
        const auto fixed = std::get_if<FixedRounds>(&config.stop);
        const U rounds = product(cap, fixed ? fixed->rounds : decks * 52);
        product(rounds, 2);
        product(rounds, 2ull * (config.rules.max_hands_per_spot - 1));
        options.collect.emplace();
        options.sink = this;
        size_t distributions = 0;
        for (const auto& c : plan.players) {
            require(c.player >= 0 && size_t(c.player) < mapping.size() && mapping[c.player] < 0,
                    "invalid or duplicate collection player");
            mapping[c.player] = static_cast<int>(layouts.size());
            options.collect->push_back(c.player);
            auto opportunities = rounds;
            add(opportunities, product(cap, config.players[c.player].participation.search_rounds));
            // Hits, doubles and splits consume cards. Stand/surrender and insurance
            // are bounded by created hands and original spots respectively.
            if (c.flags & actions) product(cap, U(decks) * 52 * 3);
            if (c.flags & distribution) ++distributions;
            auto& layout = layouts.emplace_back(c, config);
            auto& info = metadata.emplace_back(describe(layout, rules, rounds));
            if (info.bytes > plan.budget_bytes - dense_bytes)
                throw std::length_error("dense collection exceeds worker budget");
            dense_bytes += info.bytes;
        }
        share = distributions ? (plan.budget_bytes - dense_bytes) / distributions : 0;
        if (distributions && share < Histogram::minimum_budget_bytes())
            throw std::length_error("insufficient worker budget for histogram pages");
        if (plan.engine != Engine::general) game = compile_fast(*table, layouts, metadata);
        require(game || plan.engine != Engine::fast, "the fast engine does not cover this setup");
        prepare();
    }

    void prepare() {
        if (game) tally.emplace(game);
        else create_workers();
    }

    void create_workers() {
        if (!workers.empty()) return;
        workers.reserve(layouts.size());
        for (size_t i = 0; i < layouts.size(); ++i)
            workers.emplace_back(layouts[i], metadata[i], share);
    }

    // Copy only immutable coverage and layout data, even if the original is running.
    Impl(const Impl& source)
        : table(source.table), decks(source.decks), scale(source.scale), cap(source.cap),
          dense_bytes(source.dense_bytes), share(source.share), metadata(source.metadata),
          mapping(source.mapping), options(source.options), layouts(source.layouts), game(source.game) {
        options.sink = this;
        prepare();
    }

    void decision(const Decision& d, Action action) override {
        const int worker = mapping[d.seat.player];
        if (worker < 0 || workers[worker].decisions.empty()) return;
        auto& counts = workers[worker].pending.decisions;
        switch (action) {
        case Action::hit: ++counts[0]; break;
        case Action::stand: ++counts[1]; break;
        case Action::double_down: ++counts[2]; break;
        case Action::split: ++counts[3]; break;
        case Action::surrender: ++counts[4]; break;
        case Action::accept: ++counts[d.phase == Phase::insurance ? 5 : 4]; break;
        case Action::decline: break;
        }
    }

    void settled(int depth, std::span<const Opening> openings, const RoundResult& round) override {
        for (const auto& spot : round.spots) {
            const int worker = mapping[spot.seat.player];
            if (worker < 0) continue;
            auto& observation = workers[worker].pending;
            (spot.seat.slot == 1 ? observation.x : observation.y) = spot.net_ticks;
            observation.splits += spot.hands.size() - 1;
        }
        for (auto& worker : workers) {
            const auto& opening = openings[worker.layout.coverage.player];
            worker.record(worker.layout.index(depth, opening), opening.spots);
        }
    }

    void reset() {
        for (auto& worker : workers) worker.reset();
        if (tally) tally->reset();
    }

    BatchResult execute_fast(Batch batch) {
        Stream stream(batch.seed, batch.stream);
        BatchResult result{batch, 0, scale, {}, false};
        try {
            result.dealer_rounds = tally->run(stream, batch.shoes);
        } catch (...) {
            tally->reset();
            throw;
        }
        for (size_t i = 0; i < layouts.size(); ++i) {
            const auto& layout = layouts[i];
            const auto& record = game->game().record[i];
            PlayerRows out;
            out.coverage = layout.coverage;
            std::vector<std::vector<I>> sums(metadata[i].widths.size());
            tally->take(static_cast<int>(i), [&](Index row, const I* values) {
                const auto key = layout.key(row);
                const U rounds = values[fast::rounds_field];
                const U hands = key.activity == 1 || key.activity == 2 ? key.activity * rounds : 0;
                out.rows.push_back({key, rounds, hands, U(values[fast::splits_field])});
                constexpr int standard[]{fast::x_field, fast::y_field, fast::xx_field, fast::yy_field, fast::xy_field};
                Index next = record.higher;
                for (size_t m = 0; m < sums.size(); ++m) {
                    if (powers[m].second && !layout.two) sums[m].push_back(0);
                    else sums[m].push_back(values[m < std::size(standard) ? standard[m] : next++]);
                }
                if (record.signs) {
                    auto& counts = out.sign_counts.emplace_back();
                    std::copy_n(values + record.signs, counts.size(), counts.begin());
                }
                if (record.actions) {
                    auto& counts = out.action_counts.emplace_back();
                    std::copy_n(values + record.actions, counts.size(), counts.begin());
                }
            });
            for (size_t m = 0; m < sums.size(); ++m)
                out.moments.push_back({powers[m].first, powers[m].second, 64, std::move(sums[m])});
            result.players.push_back(std::move(out));
        }
        return result;
    }

    BatchResult execute(Batch batch, const std::vector<std::vector<int>>* scripts) {
        require(batch.shoes && batch.shoes <= cap, "shoe count outside compiled batch cap");
        require(!scripts || scripts->size() == batch.shoes, "script count must match batch");
        if (tally && !scripts) return execute_fast(batch);
        create_workers();
        Stream stream(batch.seed, batch.stream);
        reset();
        BatchResult result{batch, 0, scale, {}, scripts != nullptr};
        for (U i = 0; i < batch.shoes; ++i) {
            ShoeResult shoe;
            if (scripts) {
                auto source = Shoe::scripted(decks, scripts->at(i));
                shoe = table->run(source, options);
            } else shoe = table->run(stream, options);
            add(result.dealer_rounds, shoe.rounds);
            for (const auto& player : shoe.selected) {
                if (player.residual) {
                    auto& worker = workers[mapping[player.player]];
                    worker.record(worker.layout.observed + 1, 0, player.residual);
                }
            }
        }
        for (auto& worker : workers) result.players.push_back(worker.export_rows());
        return result;
    }
};

Collector::Collector(const TableConfig& table, CollectionPlan plan)
    : impl_(std::make_unique<Impl>(table, std::move(plan))) {}
Collector::~Collector() = default;
Collector::Collector(std::unique_ptr<Impl> impl) : impl_(std::move(impl)) {}
Collector Collector::new_worker() const { return Collector(std::make_unique<Impl>(*impl_)); }

const std::vector<CollectionInfo>& Collector::info() const { return impl_->metadata; }

bool Collector::fast() const { return impl_->game != nullptr; }

size_t Collector::bytes() const {
    auto bytes = impl_->dense_bytes;
    for (const auto& worker : impl_->workers)
        if (worker.histogram) bytes += worker.histogram->bytes();
    return bytes;
}

BatchResult Collector::run(Batch batch) { return impl_->execute(batch, nullptr); }

void Collector::reset() { impl_->reset(); }

BatchResult Collector::scripted(Batch batch, const std::vector<std::vector<int>>& shoes) {
    return impl_->execute(batch, &shoes);
}

} // namespace bj
