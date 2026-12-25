// x64 MSVC: cl /std:c++20 /EHsc /W4 /WX round_fixture.cpp
// Scripted one-spot reference. Values 1..10, equal-value pairs, unrestricted DAS.
// Commands: P split, D double, H hit, S stand, R late surrender.
#include <algorithm>
#include <array>
#include <cstdio>
#include <cstdlib>
#include <initializer_list>
#include <string_view>

namespace {
void check(bool ok) { if(!ok) std::abort(); }
enum class Liability { all, original, originalAndBustedSplits, bustedPlusOne };
struct Rules {
    bool delayed=false, h17=false, insure=false, early=false;
    int natural=15; // tenths of one original unit
    Liability liability=Liability::all;
};
struct Hand {
    int low=0, aces=0, count=0, first=0, stake=10;
    bool split=false, late=false;
    void add(int v) {
        if(!count) first=v;
        ++count; low+=v; aces+=(v==1);
    }
    bool soft() const {return aces && low<=11;}
    int total() const {return low+10*soft();}
    bool natural() const {return !split && count==2 && total()==21;}
};
struct Result {
    int used=0, visible=0, rc=0, dealer=0, splits=0, doubles=0;
    int main=0, insurance=0, actions=0;
    int net() const {return main+insurance;}
};
enum class Failure { exhausted, illegal };
Result deal(Rules r,std::initializer_list<int> cards,std::string_view commands) {
    Result out;
    auto expose=[&](int v) {
        ++out.visible; out.rc+=(v>=2 && v<=6)-(v==1 || v==10);
    };
    auto draw=[&](bool show=true) {
        if(std::size_t(out.used)==cards.size()) throw Failure::exhausted;
        int v=cards.begin()[out.used++];
        check(v>=1 && v<=10);
        if(show) expose(v);
        return v;
    };
    std::array<Hand,4> hands{};
    int size=1;
    Hand dealer;
    hands[0].add(draw());
    int up=draw();
    dealer.add(up);
    hands[0].add(draw());
    int hole=0;
    if(!r.delayed) {hole=draw(false); dealer.add(hole);}
    const bool insured=r.insure && up==1;
    const bool early=r.early && !hands[0].natural();
    const bool peekNatural=!r.delayed && dealer.natural();
    if(!early && !peekNatural) {
        for(int i=0;i<size;++i) {
            Hand& h=hands[i];
            for(;;) {
                if(h.count==1) h.add(draw());
                if(h.total()>=21 || (h.split && h.first==1)) break;
                if(commands.empty()) throw Failure::illegal;
                char c=commands.front(); commands.remove_prefix(1); ++out.actions;
                if(c=='S') break;
                if(c=='H') {h.add(draw()); continue;}
                if(c=='D' && h.count==2) {
                    h.stake+=10; ++out.doubles; h.add(draw()); break;
                }
                if(c=='R' && !h.split && h.count==2) {h.late=true; break;}
                if(c=='P' && h.count==2 && h.low==2*h.first && size<4) {
                    // Reference uses physical play order. Index zero retains original stake.
                    for(int j=size;j>i+1;--j) hands[j]=hands[j-1];
                    ++size; ++out.splits;
                    int v=h.first; h=Hand{}; h.split=true; h.add(v);
                    hands[i+1]=h; continue;
                }
                throw Failure::illegal;
            }
        }
    }
    bool compare=false;
    for(int i=0;i<size;++i) {
        auto& h=hands[i];
        compare |= !early && !h.late && !h.natural() && h.total()<=21;
    }
    // This profile draws a delayed second card for any pending natural liability.
    bool needNatural=(up==1 || up==10) && (!early || insured);
    if(r.delayed && (compare || needNatural)) dealer.add(draw());
    if(!r.delayed && (peekNatural || compare)) expose(hole);
    if(compare && !dealer.natural()) {
        while(dealer.total()<17 || (r.h17 && dealer.soft() && dealer.total()==17))
            dealer.add(draw());
    }
    out.dealer=dealer.total(); // test-only oracle, never sent to an observer
    out.insurance=insured ? (dealer.natural()?10:-5) : 0;
    if(early) out.main=-5;
    else if(hands[0].natural()) out.main=dealer.natural()?0:r.natural;
    else if(dealer.natural()) {
        int all=0,busted=0,bustedSplits=0;
        for(int i=0;i<size;++i) {
            all+=hands[i].stake;
            if(hands[i].total()>21) {
                busted+=hands[i].stake;
                if(i>0) ++bustedSplits;
            }
        }
        switch(r.liability) {
            case Liability::all: out.main=-all; break;
            case Liability::original: out.main=-10; break;
            case Liability::originalAndBustedSplits: out.main=-10*(1+bustedSplits); break;
            case Liability::bustedPlusOne: out.main=-std::min(all,busted+10); break;
        }
    } else {
        for(int i=0;i<size;++i) {
            auto& h=hands[i];
            if(h.late) out.main-=5;
            else if(h.total()>21) out.main-=h.stake;
            else if(out.dealer>21 || h.total()>out.dealer) out.main+=h.stake;
            else if(h.total()<out.dealer) out.main-=h.stake;
        }
    }
    return out;
}
}
int main() {
    auto peek=deal({},{8,1,8,10},"P");
    check(peek.actions==0 && peek.used==4 && peek.net()==-10);
    auto insured=deal({.insure=true},{1,1,10,10},"");
    check(insured.main==0 && insured.insurance==10);
    auto even=deal({.insure=true},{1,1,10,9},"");
    check(even.main==15 && even.net()==10 && even.visible==3);
    check(deal({.natural=12},{1,10,10,9},"").net()==12);
    check(deal({},{1,10,1,9,10,10},"P").net()==20);
    check(deal({.early=true},{10,1,6,10},"").net()==-5);
    check(deal({},{10,1,6,10},"R").net()==-10);
    check(deal({},{10,1,6,9},"R").net()==-5);
    check(deal({.delayed=true},{10,1,6,10},"R").net()==-10);
    check(deal({},{10,1,8,6,3},"S").net()==10);
    check(deal({.h17=true},{10,1,8,6,3},"S").net()==-10);
    check(deal({.h17=true},{10,10,7,7},"S").net()==0);
    auto bust=deal({},{10,6,6,5,10},"H");
    check(bust.net()==-10 && bust.used==5 && bust.visible==4 && bust.rc==0);
    check(deal({},{8,6,8,10,3,10,10,8},"PDS").net()==30);
    // Original 8+5+10 busts doubled. First sibling 8+3+10 doubles to 21.
    // Last sibling 8+10 stands. Dealer shows ace and draws ten last.
    for(auto policy:{Liability::all,Liability::original,Liability::originalAndBustedSplits,Liability::bustedPlusOne}) {
        Rules r{.delayed=true,.liability=policy};
        auto x=deal(r,{8,1,8,8,5,10,3,10,10,10},"PPDDS");
        check(x.net()==std::array{-50,-10,-10,-30}[int(policy)]);
        check(x.splits==2 && x.doubles==2 && x.used==10);
        auto y=deal(r,{8,1,8,8,3,10,5,10,10,10},"PPDDS");
        check(y.net()==std::array{-50,-10,-20,-30}[int(policy)]);
        std::printf("Policy %d: original bust %+d, sibling bust %+d (tenths)\n",int(policy),x.net(),y.net());
    }
    check(deal({.delayed=true,.liability=Liability::bustedPlusOne},{8,1,8,5,10,6,10,10},"PHH").net()==-20);
    try { deal({},{10,6,6,5},"H"); check(false); }
    catch(Failure f) {check(f==Failure::exhausted);}
    try { deal({},{10,6,5,5},"P"); check(false); }
    catch(Failure f) {check(f==Failure::illegal);}
    std::puts("Round checks passed");
}
