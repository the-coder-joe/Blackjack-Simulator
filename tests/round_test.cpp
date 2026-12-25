#include "round.hpp"

#include <array>
#include <initializer_list>
#include <iostream>
#include <limits>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {
using namespace bj;

constexpr std::array heads_up{Seat{0, 1}};
constexpr int mask(Action action) { return static_cast<int>(action); }

void check(bool ok, std::string_view reason) {
    if (!ok)
        throw std::runtime_error(std::string(reason));
}

template<class Error, class Function>
void expect_failure(Function run) {
    try {
        run();
    } catch (const Error&) {
        return;
    }
    throw std::runtime_error("Expected the invalid round or rule profile to fail");
}

Shoe script(std::initializer_list<int> ranks) {
    std::array<int, 14> used{};
    std::vector<int> faces;
    for (int rank : ranks)
        faces.push_back((rank - 1) * 4 + (used[rank]++ % 4));
    return Shoe::scripted(6, std::move(faces));
}

struct Step {
    Action action;
    int hand = 0;
    Seat seat{0, 1};
    Phase phase = Phase::play;
    int required = 0;
    int forbidden = 0;
};

void reconcile(const RoundResult& result, const Shoe& shoe) {
    check(result.events.back().kind == EventKind::commit, "Successful round has a terminal commit event");
    std::vector<int> exposures;
    for (std::size_t index = 0; index < result.events.size(); ++index) {
        const auto& event = result.events[index];
        check(event.sequence == index, "Trace has contiguous event sequence numbers");
        if (event.kind == EventKind::reveal) {
            check(event.face >= 0 && event.source_id >= 0, "A public reveal identifies the card and its source");
            for (int previous : exposures)
                check(previous != event.source_id, "Each card is exposed at most once");
            exposures.push_back(event.source_id);
        }
    }
    for (const auto& spot : result.spots) {
        std::int64_t net = 0;
        int totals = 0;
        std::int64_t stake = spot.insurance_stake_ticks;
        std::int64_t main = spot.liability_ticks;
        for (const auto& hand : spot.hands) {
            check(hand.status != HandStatus::live, "A committed hand has a resolved status");
            stake += hand.base_ticks + hand.double_ticks;
            main += hand.net_ticks;
        }
        std::int64_t trace_stake = 0;
        for (const auto& event : result.events) {
            if (event.seat != spot.seat)
                continue;
            if (event.kind == EventKind::net_component)
                net += event.ticks;
            if (event.kind == EventKind::stake) {
                check(event.ticks > 0, "Committed stake is positive");
                trace_stake += event.ticks;
            }
            if (event.kind == EventKind::spot_total) {
                check(event.ticks == spot.net_ticks, "Traced spot total matches returned ledger");
                ++totals;
            }
        }
        check(stake == trace_stake, "Trace and spot ledger reconcile their committed exposure");
        check(main == spot.main_ticks && spot.main_ticks + spot.insurance_ticks == net && net == spot.net_ticks && totals == 1,
              "Hand and spot components reconcile to one spot result");
    }
    for (int source = 0; source < shoe.dealt(); ++source)
        check(shoe.location(source).zone == CardZone::discard, "All dealt cards were discarded at round end");
}

RoundResult run(Shoe& shoe, const Rules& rules, std::initializer_list<Step> steps,
                std::span<const Seat> seats = heads_up, const RoundCallbacks& inspect = {}) {
    auto next = steps.begin();
    auto result = play_round(shoe, rules, seats, {
        .decide = [&](const Decision& decision) {
            check(next != steps.end(), "Unexpected extra decision");
            check(decision.seat == next->seat && decision.hand_index == next->hand && decision.phase == next->phase,
                  "Decision belongs to the expected seat, stable hand index and phase");
            check((decision.legal & next->required) == next->required && (decision.legal & next->forbidden) == 0,
                  "Decision exposes the expected legal action mask");
            if (inspect.decide)
                inspect.decide(decision);
            return (next++)->action;
        },
        .trace = true,
        .exposure = inspect.exposure
    });
    check(next == steps.end(), "Round completed every scripted decision");
    reconcile(result, shoe);
    return result;
}

void split_and_double() {
    auto shoe = script({8, 6, 8, 10, 3, 10, 10, 8});
    std::vector<int> revealed;
    std::vector<int> callback_sources;
    const auto result = run(shoe, {}, {
        {Action::split, 0, {0, 1}, Phase::play, mask(Action::split)},
        {Action::double_down, 0, {0, 1}, Phase::play, mask(Action::double_down)},
        {Action::stand, 1}}, heads_up, {
            .decide = [&](const Decision& decision) {
                if (decision.from_split) {
                    check(shoe.location(2) == CardLocation{CardZone::player, 0, 1}, "Split moves the second card to its sibling");
                    check(decision.hand[0].rank() == 8, "Split descendants retain their original eights");
                }
                return Action::stand;
            },
            .exposure = [&](int source, Card card) {
                callback_sources.push_back(source);
                revealed.push_back(card.rank());
            }
        });
    check(revealed == std::vector{8, 6, 8, 3, 10, 10, 10, 8}, "Reveal callback follows deal order and only later reveals the hole card");
    std::vector<int> reveal_sources;
    for (const auto& event : result.events) {
        if (event.kind == EventKind::draw && event.source_id == 3)
            check(event.face == -1, "Dealer hole draw is redacted");
        if (event.kind == EventKind::reveal)
            reveal_sources.push_back(event.source_id);
    }
    check(reveal_sources == std::vector{0, 1, 2, 4, 5, 6, 3, 7} && reveal_sources == callback_sources,
          "Reveal trace and callbacks match physical card identities");
    const auto& spot = result.spots.front();
    check(shoe.dealt() == 8 && result.dealer_total == 24 && spot.net_ticks == 6 && spot.hands.size() == 2,
          "A winning double and sibling win produce three units against a dealer bust");
    check(spot.hands[0].origin == StakeOrigin::original && spot.hands[0].double_ticks == 2 && spot.hands[0].net_ticks == 4 &&
          spot.hands[1].origin == StakeOrigin::split && spot.hands[1].double_ticks == 0 && spot.hands[1].net_ticks == 2,
          "Split and double stakes keep original attribution through settlement");

    auto no_das = script({8, 6, 8, 10, 3, 10, 10, 8});
    const auto fallback = run(no_das, {.double_after_split = false}, {
        {Action::split}, {Action::hit, 0, {0, 1}, Phase::play, 0, mask(Action::double_down)}, {Action::stand, 1}
    });
    check(fallback.spots.front().net_ticks == 4, "DAS off permits hitting and settles two single stakes");

    const Rules hard_10_11{.double_hard = (1u << 10) | (1u << 11), .double_soft = 0};
    auto hard_shoe = script({5, 6, 6, 10, 10, 8});
    auto soft_shoe = script({1, 6, 8, 10, 8});
    run(hard_shoe, hard_10_11, {{Action::double_down, 0, {0, 1}, Phase::play, mask(Action::double_down)}});
    run(soft_shoe, hard_10_11, {{Action::stand, 0, {0, 1}, Phase::play, 0, mask(Action::double_down)}});
}

void natural_and_surrender() {
    constexpr std::array seats{Seat{0, 1}, Seat{1, 1}};
    auto shoe = script({10, 1, 1, 6, 13, 10});
    const Rules rules{.insurance = Insurance::all, .early_upcards = 1u << 1};
    const auto result = run(shoe, rules, {
        {Action::accept, 0, seats[0], Phase::insurance},
        {Action::accept, 0, seats[1], Phase::insurance},
        {Action::accept, 0, seats[0], Phase::early}
    }, seats);
    check(result.dealer_natural && result.dealer_total == 21, "American peek reveals a dealer natural");
    check(result.spots[0].main_ticks == -1 && result.spots[0].insurance_ticks == 2 && result.spots[0].net_ticks == 1,
          "Early loss stays at half a unit and insurance settles separately");
    check(result.spots[1].main_ticks == 0 && result.spots[1].net_ticks == 2, "Natural pushes while insurance wins");

    auto limited = script({10, 1, 1, 6, 13, 10});
    const auto selective = run(limited, {.insurance = Insurance::naturals_only}, {
        {Action::accept, 0, seats[1], Phase::insurance}
    }, seats);
    check(selective.spots[0].insurance_stake_ticks == 0 && selective.spots[0].net_ticks == -2,
          "Natural-only insurance is withheld from the non-natural spot and play ends at the peek");

    auto payout = script({1, 1, 13, 9});
    const auto premium = run(payout, {.insurance = Insurance::all, .natural_num = 6, .natural_den = 5}, {
        {Action::accept, 0, heads_up[0], Phase::insurance}
    });
    check(premium.scale == 10 && premium.spots[0].main_ticks == 12 && premium.spots[0].insurance_ticks == -5 &&
          !premium.dealer_total, "6:5 natural payout and losing insurance settle exactly with the hole unrevealed");

    const Rules late{.late_upcards = 1u << 1};
    auto late_positive = script({10, 1, 6, 10});
    check(run(late_positive, late, {}).spots[0].net_ticks == -2, "Late surrender is unavailable after a positive peek");
    auto late_negative = script({10, 1, 6, 9});
    const auto late_result = run(late_negative, late, {{Action::surrender}});
    check(late_result.spots[0].net_ticks == -1 && !late_result.dealer_total, "Late surrender after a negative peek leaves the hole hidden");

    auto delayed = script({10, 1, 6, 10});
    check(run(delayed, {.dealer_sequence = DealerSequence::delayed, .late_upcards = 1u << 1},
              {{Action::surrender}}).spots[0].net_ticks == -2, "Delayed natural overrides provisional late surrender");
    auto delayed_early = script({10, 1, 6, 10});
    const auto no_pending_natural = run(delayed_early, {.dealer_sequence = DealerSequence::delayed, .early_upcards = 1u << 1},
                                         {{Action::accept, 0, heads_up[0], Phase::early}});
    check(no_pending_natural.spots[0].net_ticks == -1 && delayed_early.dealt() == 3,
          "Delayed dealer skips the second card when early surrender settles every stake");
    auto delayed_bust = script({10, 1, 6, 10});
    run(delayed_bust, {.dealer_sequence = DealerSequence::delayed}, {{Action::hit}});
    check(delayed_bust.dealt() == 4, "Delayed dealer skips the second card when a bust loses all bets either way");
    // A doubled 12 busts. Only an original-bet rule makes a dealer blackjack worth knowing about.
    auto delayed_double = script({10, 1, 2, 10, 10});
    check(run(delayed_double, {.dealer_sequence = DealerSequence::delayed, .liability = Liability::original},
              {{Action::double_down}}).spots[0].net_ticks == -2 && delayed_double.dealt() == 5,
          "Delayed dealer draws when a blackjack would save a doubled bet");

    auto three_cards = script({10, 6, 2, 10, 4});
    check(run(three_cards, {.late_upcards = 1u << 6, .surrender_multi = true}, {{Action::hit}, {Action::surrender}})
              .spots[0].net_ticks == -1, "Multi-card surrender can be enabled independently");
    auto surrender_child = script({8, 6, 8, 10, 2, 10, 8});
    const auto split_late = run(surrender_child, {.late_upcards = 1u << 6, .surrender_after_split = true},
                                {{Action::split}, {Action::surrender}, {Action::stand, 1}});
    check(split_late.spots[0].hands[0].net_ticks == -1 && split_late.spots[0].net_ticks == 1, "Split surrender affects only the selected descendant");
}

void dealer_procedures() {
    auto s17 = script({10, 1, 8, 6, 3});
    auto h17 = script({10, 1, 8, 6, 3});
    auto hard17 = script({10, 10, 7, 7});
    check(run(s17, {}, {{Action::stand}}).spots[0].net_ticks == 2 && s17.dealt() == 4, "S17 stands on soft 17");
    check(run(h17, {.soft17 = true}, {{Action::stand}}).spots[0].net_ticks == -2 && h17.dealt() == 5, "H17 hits soft 17 and then stands on 20");
    check(run(hard17, {.soft17 = true}, {{Action::stand}}).spots[0].net_ticks == 0 && hard17.dealt() == 4, "H17 stands on hard 17");

    auto bust = script({10, 6, 6, 5, 10});
    std::vector<int> exposed;
    const auto no_comparison = run(bust, {}, {{Action::hit}}, heads_up, {
        .decide = {},
        .exposure = [&](int, Card card) { exposed.push_back(card.rank()); }
    });
    check(no_comparison.spots[0].net_ticks == -2 && !no_comparison.dealer_total && bust.dealt() == 5 &&
          exposed == std::vector{10, 6, 6, 10}, "An all-bust round discards the unexposed American hole card");

    constexpr std::array first_bust{ -10, -2, -2, -6 };
    constexpr std::array sibling_bust{ -10, -2, -4, -6 };
    constexpr std::array commands{Action::split, Action::split, Action::double_down, Action::double_down, Action::stand};
    for (const auto policy : {Liability::all, Liability::original, Liability::original_and_busted_split_bases, Liability::busted_plus_one}) {
        const Rules rule{.dealer_sequence = DealerSequence::delayed, .liability = policy};
        auto original = script({8, 1, 8, 8, 5, 10, 3, 10, 10, 10});
        auto sibling = script({8, 1, 8, 8, 3, 10, 5, 10, 10, 10});
        const auto steps = {Step{commands[0]}, Step{commands[1]}, Step{commands[2]}, Step{commands[3], 2}, Step{commands[4], 1}};
        const auto a = run(original, rule, steps);
        const auto b = run(sibling, rule, steps);
        check(a.dealer_natural && b.dealer_natural && original.dealt() == 10 && sibling.dealt() == 10,
              "Delayed dealer takes its second card after completing the descendants");
        check(a.spots[0].liability_ticks == first_bust[static_cast<int>(policy)] &&
              b.spots[0].liability_ticks == sibling_bust[static_cast<int>(policy)],
              "Each declared liability policy resolves busted original and split double stakes distinctly");
    }
    auto all_busted = script({8, 1, 8, 5, 10, 6, 10, 10});
    const auto capped = run(all_busted, {.dealer_sequence = DealerSequence::delayed, .liability = Liability::busted_plus_one},
                            {{Action::split}, {Action::hit}, {Action::hit, 1}});
    check(capped.spots[0].net_ticks == -4, "Busted-plus-one cannot exceed committed exposure");
}

void pair_rules() {
    auto exact_ranks = script({10, 6, 13, 9, 10});
    run(exact_ranks, {}, {{Action::stand, 0, heads_up[0], Phase::play, 0, mask(Action::split)}});
    auto mixed_tens = script({10, 6, 13, 10, 5, 6, 10});
    check(run(mixed_tens, {.pair_mode = PairMode::equal_value}, {{Action::split}, {Action::stand}, {Action::stand, 1}})
              .spots[0].hands.size() == 2, "Equal-value pairing permits splitting mixed ten ranks");

    auto resplit = script({1, 10, 1, 9, 1, 10, 10, 9});
    const auto aces = run(resplit, {.resplit_aces = true}, {
        {Action::split},
        {Action::split, 0, heads_up[0], Phase::play, mask(Action::stand) | mask(Action::split),
         mask(Action::hit) | mask(Action::double_down) | mask(Action::surrender)}
    });
    check(aces.spots[0].hands.size() == 3 && aces.spots[0].hands[0].net_ticks == 2 && aces.spots[0].net_ticks == 6,
          "Split aces get one draw and ace-ten pays as an ordinary win");

    auto hand_cap = script({1, 10, 1, 9, 1, 10});
    auto no_rsa = script({1, 10, 1, 9, 1, 10});
    check(run(hand_cap, {.max_hands_per_spot = 2, .resplit_aces = true}, {{Action::split}}).spots[0].hands.size() == 2,
          "A repeat ace at the hand cap receives no extra action callback");
    check(run(no_rsa, {}, {{Action::split}}).spots[0].hands.size() == 2, "RSA can be disabled separately from the cap");

    auto hit_aces = script({1, 10, 1, 8, 2, 6, 9});
    const auto hit_result = run(hit_aces, {.hit_split_aces = true}, {{Action::split}, {Action::hit}, {Action::stand}, {Action::stand, 1}});
    check(hit_result.spots[0].hands[0].hand.total() == 19 && hit_result.spots[0].hands[0].hand.size() == 3,
          "Hitting split aces is independently configurable");
}

void multiplayer() {
    constexpr std::array seats{Seat{0, 1}, Seat{1, 1}, Seat{0, 2}};
    auto shoe = script({8, 9, 10, 6, 8, 7, 8, 10, 8, 3, 10, 10, 9, 8});
    const auto result = run(shoe, {}, {
        {Action::split}, {Action::split}, {Action::double_down}, {Action::stand, 2}, {Action::stand, 1},
        {Action::stand, 0, seats[1]}, {Action::stand, 0, seats[2]}
    }, seats);
    check(shoe.dealt() == 14 && result.dealer_total == 24 && result.spots.size() == 3, "Three ordered spots share a single dealer outcome");
    check(result.spots[0].net_ticks == 8 && result.spots[1].net_ticks == 2 && result.spots[2].net_ticks == 2,
          "A player's separated X and Y spots retain their own returns");
    check(result.spots[0].hands[0].next_hand == 2 && result.spots[0].hands[2].next_hand == 1 &&
          result.spots[0].hands[1].next_hand == -1, "Resplit play order keeps stable creation indices 0, 2, 1");

    auto no_trace = script({10, 6, 8, 10, 8});
    int visible = 0;
    const auto plain = play_round(no_trace, Rules{}, heads_up, {.exposure = [&](int, Card) { ++visible; }});
    check(plain.events.empty() && visible == 5 && plain.spots[0].net_ticks == 2,
          "Disabling diagnostics preserves exposure callbacks and settlement");
}

void recycled_spots() {
    std::vector<SpotLedger> old(2);
    auto& first = old.front();
    first.seat = {7, 2};
    first.hands.resize(4);
    first.insurance_stake_ticks = first.main_ticks = first.insurance_ticks =
        first.net_ticks = first.liability_ticks = 99;
    auto shoe = script({10, 10, 8, 8});
    const auto result = play_round(shoe, CompiledRules(Rules{}), heads_up, {}, std::move(old));
    const auto& spot = result.spots.at(0);
    check(result.spots.size() == 1 && spot.seat == heads_up[0] && spot.hands.size() == 1,
          "Recycling resets seat and split state");
    check(spot.insurance_stake_ticks == 0 && spot.main_ticks == 0 && spot.insurance_ticks == 0 &&
          spot.net_ticks == 0 && spot.liability_ticks == 0, "Push inherits no stale money");
}

void invalid_inputs() {
    expect_failure<std::invalid_argument>([] { CompiledRules rules({.soft17 = true, .liability = Liability::original}); });
    expect_failure<std::invalid_argument>([] { CompiledRules rules({.double_hard = 1}); });
    expect_failure<std::invalid_argument>([] { CompiledRules rules({.early_upcards = 2, .late_upcards = 2}); });
    expect_failure<std::invalid_argument>([] { CompiledRules rules({.late_upcards = 1}); });
    expect_failure<std::invalid_argument>([] { CompiledRules rules({.surrender_after_split = true}); });
    expect_failure<std::invalid_argument>([] { CompiledRules rules({.max_hands_per_spot = 0}); });
    expect_failure<std::invalid_argument>([] { CompiledRules rules({.natural_den = 0}); });
    expect_failure<std::invalid_argument>([] { CompiledRules rules({.natural_num = 6, .natural_den = 4}); });
    expect_failure<std::invalid_argument>([] { CompiledRules rules({.bonus_count = 1}); });
    expect_failure<std::invalid_argument>([] {
        CompiledRules rules({.max_hands_per_spot = std::numeric_limits<int>::max(),
                             .natural_num = 1, .natural_den = std::numeric_limits<std::uint32_t>::max()});
    });
    auto shoe = script({10, 6, 6, 5});
    constexpr std::array duplicate{Seat{0, 1}, Seat{0, 1}};
    expect_failure<std::invalid_argument>([&] { play_round(shoe, Rules{}, duplicate); });
    check(shoe.dealt() == 0, "Seat validation precedes any draw");
    expect_failure<std::invalid_argument>([&] { run(shoe, {}, {{Action::split}}); });
    check(shoe.dealt() == 4 && shoe.discarded() == 4, "Illegal split consumes no replacement cards and discards the failed round");

    auto mask_as_action = script({10, 6, 6, 5});
    expect_failure<std::invalid_argument>([&] { run(mask_as_action, {}, {{static_cast<Action>(3)}}); });
    auto exhausted = script({10, 6, 6, 5});
    expect_failure<std::out_of_range>([&] { run(exhausted, {}, {{Action::hit}}); });
    check(exhausted.dealt() == 4 && exhausted.discarded() == 4, "Exhaustion fails without consuming invented cards or leaving stakes active");
}

} // namespace

int main() {
    try {
        split_and_double();
        natural_and_surrender();
        dealer_procedures();
        pair_rules();
        multiplayer();
        recycled_spots();
        invalid_inputs();
        std::cout << "Native round checks passed\n";
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
