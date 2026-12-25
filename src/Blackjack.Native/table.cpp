#include "table.hpp"

#include <stdexcept>
#include <utility>

namespace bj {

ObserverHistory::ObserverHistory(const CompiledCount& count, const CompiledCount* bet,
                                 const CompiledCount* insurance) : count_(count) {
    if (bet) bet_.emplace(*bet);
    if (insurance) insurance_.emplace(*insurance);
}

void ObserverHistory::expose(int position, Card card) {
    if (seen_.test(position)) return;
    count_.observe(card);
    if (bet_) bet_->observe(card);
    if (insurance_) insurance_->observe(card);
    seen_.set(position);
    ++visible_;
}

CountSnapshot ObserverHistory::snapshot(const CountObserver& count, const Shoe& shoe) const {
    return count.snapshot({visible_, shoe.dealt(), shoe.discarded()});
}

CountSnapshot ObserverHistory::snapshot(const Shoe& shoe) const { return snapshot(count_, shoe); }
CountSnapshot ObserverHistory::bet_snapshot(const Shoe& shoe) const { return snapshot(bet_ ? *bet_ : count_, shoe); }
CountSnapshot ObserverHistory::insurance_snapshot(const Shoe& shoe) const {
    return snapshot(insurance_ ? *insurance_ : count_, shoe);
}

namespace {

void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}

bool passes(const Gate& gate, const std::optional<CountSnapshot>& count) {
    if (auto constant = std::get_if<bool>(&gate)) return *constant;
    return matches(std::get<CountPredicate>(gate), count.value());
}

std::vector<int> compile_bands(Participation& p, int size, const CompiledCount* count, bool secondary) {
    require(p.last_entry >= -1 && p.last_entry < size, "invalid last entry depth");
    require(p.wait_rounds >= 0 && p.search_rounds >= 0, "negative participation delay");
    require(p.blocked_outcomes == 0 || p.blocked_outcomes == push ||
            p.blocked_outcomes == (push | loss) || p.blocked_outcomes == (push | win),
            "unsupported blocked outcome mask");

    if (p.bands.empty()) p.bands.push_back({0, size});
    std::vector<int> by_depth;
    for (size_t i = 0; i < p.bands.size(); ++i) {
        const auto& band = p.bands[i];
        require(band.begin == static_cast<int>(by_depth.size()) &&
                band.end > band.begin && band.end <= size, "invalid participation band");
        for (const Gate* gate : {&band.enter, &band.leave, &band.abandon, &band.second}) {
            if (auto predicate = std::get_if<CountPredicate>(gate)) {
                require(count != nullptr, "count gate requires a counting player");
                count->validate_predicate(*predicate);
            }
        }
        require(secondary || (std::holds_alternative<bool>(band.second) && !std::get<bool>(band.second)),
                "second spot gate requires a reserved Y seat");
        by_depth.resize(band.end, static_cast<int>(i));
    }
    require(static_cast<int>(by_depth.size()) == size, "incomplete participation bands");
    return by_depth;
}

struct State {
    Mode mode;
    int wait = 0, search = 0;
    bool exited = false;
    unsigned prior = 0;
    std::optional<ObserverHistory> observer;

    std::optional<CountSnapshot> prebet(const Shoe& shoe) const {
        if (!observer || mode == Mode::away) return std::nullopt;
        return observer->bet_snapshot(shoe);
    }
    std::optional<CountSnapshot> decision(const Shoe& shoe, Phase phase) const {
        if (!observer || mode == Mode::away) return std::nullopt;
        return phase == Phase::insurance ? observer->insurance_snapshot(shoe) : observer->snapshot(shoe);
    }
};

Opening propose(const State& s, const Participation& p, const DepthBand& band,
                const Shoe& shoe) {
    Opening o{s.mode, s.mode, 0, s.wait, s.prior, false, s.prebet(shoe)};
    if (s.mode == Mode::away) return o;

    if (s.mode == Mode::watching) {
        if (passes(band.abandon, o.prebet)) {
            o.after = Mode::away;
            return o;
        }
        if (s.wait || (s.exited && !p.allow_return) ||
            (p.last_entry >= 0 && shoe.dealt() > p.last_entry) ||
            !passes(band.enter, o.prebet)) return o;
    } else if (s.prior && !(s.prior & p.blocked_outcomes) && passes(band.leave, o.prebet)) {
        o.after = passes(band.abandon, o.prebet) ? Mode::away : Mode::watching;
        o.wait = p.wait_rounds;
        o.force_shuffle = p.shuffle_on_exit;
        return o;
    }
    o.after = Mode::playing;
    o.spots = passes(band.second, o.prebet) ? 2 : 1;
    return o;
}

} // namespace

TablePlan::TablePlan(TableConfig config)
    : decks_(config.decks), burns_(config.burns), focal_(config.focal_player),
      expose_burns_(config.expose_burns), stop_(config.stop), rules_(config.rules),
      seats_(std::move(config.seats)) {
    require(decks_ >= 1 && decks_ <= 8, "invalid deck count");
    const int size = decks_ * 52;
    const int dealer_cards = config.rules.dealer_sequence == DealerSequence::american_peek ? 2 : 1;
    require(burns_ >= 0 && burns_ <= size - 2 - dealer_cards, "invalid burn count");
    if (auto cut = std::get_if<Cut>(&stop_)) {
        require(cut->remaining >= 0 && cut->remaining < size - burns_, "unreachable cut");
    } else {
        const int rounds = std::get<FixedRounds>(stop_).rounds;
        require(rounds > 0 && rounds <= (size - burns_) / (2 + dealer_cards), "impossible round target");
    }

    const auto n = config.players.size();
    require(focal_ >= 0 && static_cast<size_t>(focal_) < n, "invalid focal player");
    require(seats_.size() <= static_cast<size_t>((size - burns_ - dealer_cards) / 2),
            "too many reserved seats for the shoe");
    std::vector<unsigned> slots(n);
    int last = -1;
    for (auto [position, seat] : seats_) {
        require(position > last, "seat positions must be unique, sorted and nonnegative");
        last = position;
        require(seat.player >= 0 && static_cast<size_t>(seat.player) < n &&
                (seat.slot == 1 || seat.slot == 2), "invalid seat binding");
        unsigned bit = 1u << (seat.slot - 1);
        require(!(slots[seat.player] & bit), "duplicate player slot");
        slots[seat.player] |= bit;
    }
    players_.reserve(n);
    for (size_t i = 0; i < n; ++i) {
        require(slots[i] & 1, "missing primary seat");
        auto& player = config.players[i];
        auto count = CompiledCount::compile(player.count.value_or(CountDefinition::hi_lo()), decks_);
        const auto variant = [&](const std::optional<CountTags>& tags) -> std::optional<CompiledCount> {
            if (!tags) return std::nullopt;
            require(player.count.has_value(), "betting and insurance tags require a counting player");
            auto definition = *player.count;
            definition.tags = *tags;
            definition.side_counts.clear();
            return CompiledCount::compile(definition, decks_);
        };
        auto bet = variant(player.bet_tags), insurance = variant(player.insurance_tags);
        auto bands = compile_bands(player.participation, size, player.count ? &count : nullptr, slots[i] & 2);
        auto strategy = CompiledStrategy::compile(player.strategy, config.rules, count);
        require(player.count || !strategy.requires_count(), "strategy requires a count");
        players_.push_back({player.count.has_value(), std::move(count), std::move(bet), std::move(insurance), std::move(strategy),
                            std::move(player.participation), std::move(bands)});
    }
}

ShoeResult TablePlan::run(Stream& stream, const RunOptions& options) const {
    const auto cut = std::get_if<Cut>(&stop_);
    // Publish the next stream position only for a successfully completed shoe.
    auto next = stream;
    auto shoe = Shoe::seeded(decks_, next, cut ? decks_ * 52 - cut->remaining : 0);
    auto result = run(shoe, options);
    stream = next;
    return result;
}

ShoeResult TablePlan::run(Shoe& shoe, const RunOptions& options) const {
    require(shoe.decks() == decks_ && shoe.dealt() == 0, "expected a fresh shoe matching plan");
    const auto n = players_.size();
    ShoeResult result;
    std::vector<int> selected(n, -1);
    auto select = [&](int id) {
        require(id >= 0 && static_cast<size_t>(id) < n && selected[id] == -1,
                "invalid or duplicate collection player");
        selected[id] = static_cast<int>(result.selected.size());
        result.selected.push_back({id});
    };
    if (options.collect) {
        require(!options.collect->empty(), "empty collection selection");
        for (int id : *options.collect) select(id);
    } else select(focal_);

    std::vector<State> states;
    states.reserve(n);
    for (const auto& player : players_) {
        auto& s = states.emplace_back();
        s.mode = player.policy.initially_playing ? Mode::playing : Mode::watching;
        if (player.counting)
            s.observer.emplace(player.count, player.bet ? &*player.bet : nullptr,
                               player.insurance ? &*player.insurance : nullptr);
    }
    auto reveal = [&](int position, Card card) {
        for (auto& s : states) {
            if (s.mode != Mode::away && s.observer) s.observer->expose(position, card);
        }
    };
    for (int i = 0; i < burns_; ++i) {
        Card card = shoe.draw({CardZone::burn});
        if (expose_burns_) reveal(i, card);
    }
    shoe.discard_all();

    std::vector<Opening> proposals;
    std::vector<Seat> active;
    std::vector<SpotLedger> recycled;
    proposals.reserve(n);
    active.reserve(seats_.size());
    for (;;) {
        if (auto cut = std::get_if<Cut>(&stop_)) {
            if (shoe.remaining() <= cut->remaining) break;
        } else if (result.rounds == std::get<FixedRounds>(stop_).rounds) {
            result.end = ShoeEnd::round_limit;
            break;
        }
        if (!shoe.remaining()) throw std::out_of_range("shoe exhausted before round target");

        // Do not publish any state change until all proposals use the same boundary.
        proposals.clear();
        bool shuffle = false;
        for (size_t i = 0; i < n; ++i) {
            const auto& b = players_[i];
            const auto& band = b.policy.bands[b.band_at[shoe.dealt()]];
            proposals.push_back(propose(states[i], b.policy, band, shoe));
            shuffle |= proposals.back().force_shuffle;
        }
        for (size_t i = 0; i < n; ++i) {
            auto& s = states[i];
            const auto& o = proposals[i];
            if (o.before != Mode::away && o.after == Mode::away)
                s.search = players_[i].policy.search_rounds;
            if (o.before == Mode::playing && !o.spots) s.exited = true;
            s.mode = o.after;
            s.wait = o.wait;
            s.prior = 0;
        }
        active.clear();
        if (!shuffle) {
            for (auto [position, seat] : seats_)
                if (proposals[seat.player].spots >= seat.slot) active.push_back(seat);
        }
        if (options.trace) result.trace.push_back({shoe.dealt(), proposals, active, {}, {}});
        if (active.empty()) {
            if (!result.rounds) throw std::runtime_error("no active seat at shoe opening");
            result.end = shuffle ? ShoeEnd::forced_shuffle : ShoeEnd::empty_table;
            break;
        }

        RoundCallbacks callbacks;
        callbacks.trace = options.trace;
        callbacks.exposure = reveal;
        callbacks.decide = [&](const Decision& d) {
            const auto id = d.seat.player;
            const auto& strategy = players_[id].strategy;
            std::optional<CountSnapshot> snapshot;
            if (options.trace || strategy.requires_count()) snapshot = states[id].decision(shoe, d.phase);
            unsigned source = 0;
            auto action = strategy.choose(d, snapshot.value_or(CountSnapshot{}),
                                          options.trace ? &source : nullptr);
            if (options.trace) result.trace.back().decisions.push_back({d, snapshot, action, source});
            if (options.sink) options.sink->decision(d, action);
            return action;
        };
        const int depth = shoe.dealt();
        auto round = play_round(shoe, rules_, active, callbacks, std::move(recycled));
        if (options.sink) options.sink->settled(depth, proposals, round);
        ++result.rounds;
        for (const auto& spot : round.spots) {
            const auto id = spot.seat.player;
            states[id].prior |= spot.net_ticks < 0 ? loss : spot.net_ticks > 0 ? win : push;
            if (selected[id] >= 0) {
                auto& stats = result.selected[selected[id]];
                ++stats.initial_hands;
                stats.split_hands += static_cast<int>(spot.hands.size()) - 1;
            }
        }
        for (auto& s : states) {
            if (s.mode == Mode::watching && s.wait) --s.wait;
            if (s.mode == Mode::away && s.search) --s.search;
        }
        for (auto& stats : result.selected) {
            switch (states[stats.player].mode) {
            case Mode::playing: ++stats.played; break;
            case Mode::watching: ++stats.watched; break;
            case Mode::away: ++stats.missed; break;
            }
        }
        if (options.trace) result.trace.back().settlement = std::move(round);
        else recycled = std::move(round.spots);
    }
    for (auto& stats : result.selected) stats.residual = states[stats.player].search;
    return result;
}

} // namespace bj
