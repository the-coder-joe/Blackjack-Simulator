// x64 MSVC: cl /std:c++20 /EHsc /W4 /WX participation_fixture.cpp
// Executable design fixture. Inputs are pre-bet signals, not a card simulation.
#include <array>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <vector>

namespace {
void check(bool v) { if(!v) std::abort(); }
enum class Mode { watch, play, away };
enum Outcome : unsigned { loss=1, push=2, win=4 };
struct Band { int enter=2, leave=0, abandon=-3, two=3; };
struct Policy {
    Band shallow{}, deep{};
    int boundary=156, lastEntry=200, delay=0, search=0;
    unsigned block=0;
    bool reenter=true, shuffle=false;
};
struct State {
    Mode mode=Mode::watch;
    int wait=0;
    bool exited=false;
    unsigned prior=0;
};
struct Choice {State next; int spots=0; bool reset=false;};
Choice decide(State s,const Policy& p,int depth,int signal) {
    const auto& b=depth<p.boundary?p.shallow:p.deep;
    if(s.mode==Mode::away) return {s};
    if(s.mode==Mode::play) {
        if(s.prior && signal<=b.leave && !(p.block&s.prior)) {
            s={Mode::watch,p.delay,true,0};
            if(signal<=b.abandon) s.mode=Mode::away;
            return {s,0,p.shuffle};
        }
    } else {
        if(signal<=b.abandon) return {{Mode::away}};
        if(s.wait || (s.exited && !p.reenter) || depth>p.lastEntry || signal<b.enter)
            return {s};
        s.mode=Mode::play;
    }
    return {s,signal>=b.two?2:1};
}
struct Seat {unsigned owner, slot;};
enum class Result { deal, shuffle, noOpening };
struct Stats {
    int watched=0, played=0, missed=0, residual=0, hands=0, searchLeft=0;
    int idle() const {return missed+residual;}
};
struct Table {
    std::array<Policy,2> policy{};
    std::array<State,2> state{};
    std::array<Seat,4> seats{{{0,1},{1,1},{0,2},{1,2}}};
    std::vector<unsigned> active;
    int rounds=0;
    std::array<Stats,2> stats{};
    Result finish() {
        for(auto& s:stats) {
            s.residual+=s.searchLeft; s.searchLeft=0;
            check(s.watched+s.played+s.missed==rounds);
        }
        return Result::shuffle;
    }
    Result step(int depth,std::array<int,2> signal,std::array<unsigned,2> outcome={win,win}) {
        std::array<Choice,2> choices{};
        bool reset=false;
        for(unsigned i=0;i<2;++i) {
            choices[i]=decide(state[i],policy[i],depth,signal[i]);
            reset|=choices[i].reset;
            if(state[i].mode!=Mode::away && choices[i].next.mode==Mode::away)
                stats[i].searchLeft=policy[i].search;
        }
        active.clear();
        if(!reset) for(unsigned j=0;j<seats.size();++j) {
            auto seat=seats[j];
            if(unsigned(choices[seat.owner].spots)>=seat.slot) active.push_back(j);
        }
        if(active.empty()) {
            if(!rounds) return Result::noOpening;
            return finish();
        }
        ++rounds;
        for(unsigned i=0;i<2;++i) {
            state[i]=choices[i].next;
            if(state[i].wait>0) --state[i].wait;
            if(choices[i].spots) state[i].prior=outcome[i];
            auto& s=stats[i];
            if(choices[i].spots) {++s.played; s.hands+=choices[i].spots;}
            else if(state[i].mode==Mode::watch) ++s.watched;
            else { ++s.missed; if(s.searchLeft) --s.searchLeft; }
        }
        return Result::deal;
    }
};
}
int main() {
    Table t;

    t.policy[0].delay=2;
    check(t.step(0,{2,1})==Result::deal && t.active==std::vector<unsigned>{0});
    check(t.step(8,{0,3})==Result::deal && t.active==std::vector<unsigned>({1,3}));
    check(t.step(20,{4,2})==Result::deal && t.active==std::vector<unsigned>{1});
    check(t.step(28,{3,3})==Result::deal && t.active==std::vector<unsigned>({0,1,2,3}));
    check(t.rounds==4 && t.stats[0].watched==2 && t.stats[0].played==2 && t.stats[0].hands==3);
    check(t.stats[1].watched==1 && t.stats[1].played==3 && t.stats[1].hands==5);
    std::puts("Simultaneous exit/entry, two-round wait, both players on two spots: passed");
    Policy p;
    p.deep.enter=4;
    check(decide({},p,155,3).spots==2 && decide({},p,156,3).spots==0);
    check(decide({},p,200,4).spots==2 && decide({},p,201,4).spots==0);
    State live{Mode::play,0,false,push};
    check(decide(live,p,201,4).spots==2);
    p.reenter=false;
    check(decide({Mode::watch,0,true},p,50,5).spots==0);
    for(unsigned mask:{0u,push+0u,win|push,loss|push})
        for(unsigned prev:{1u,2u,4u,win|loss}) {
            p.block=mask; live.prior=prev;
            check(decide(live,p,40,-4).spots==int(bool(mask&prev)));
        }
    Table empty;
    check(empty.step(0,{0,0})==Result::noOpening);
    Table last;
    check(last.step(0,{2,2})==Result::deal);
    check(last.step(12,{0,0})==Result::shuffle && last.rounds==1);
    Table force;
    force.policy[1].shuffle=true;
    check(force.step(0,{2,2})==Result::deal);
    check(force.step(10,{3,0})==Result::shuffle && force.rounds==1);
    Table away;
    away.policy[0].search=10;
    check(away.step(0,{2,2})==Result::deal);
    check(away.step(12,{-4,2})==Result::deal);
    check(away.step(20,{5,2})==Result::deal && away.active==std::vector<unsigned>{1});
    check(away.step(30,{5,0})==Result::shuffle);
    check(away.stats[0].idle()==10 && away.rounds==3 && away.stats[0].watched==0);
    check(away.stats[0].missed==2 && away.stats[0].residual==8 && away.stats[1].idle()==0);
    Table cut;
    cut.policy[1].search=4;
    cut.step(0,{2,2}); cut.step(12,{2,-4}); cut.finish();
    check(cut.stats[1].missed==1 && cut.stats[1].residual==3 && cut.stats[0].idle()==0);
    std::puts("Depth, reentry, exit masks, empty table, forced shuffle and search accounting: passed");
}
