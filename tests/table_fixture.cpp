// x64 MSVC: cl /EHsc /std:c++20 /W4 table_fixture.cpp
// Executable design fixture. Fixed actions, public player cards, American hole card.
#include <array>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <utility>
#include <vector>

namespace {
void check(bool ok) { if (!ok) std::abort(); }
using Id = std::uint16_t;
constexpr Id cap=3, end=UINT16_MAX;
struct Hand {
    std::array<int,21> cards{};
    int count=0, stake=1;
    Id next=end;
    void add(int value) {check(count<21); cards[count++]=value;}
    int hardTotal() const {
        int total=0;
        for(int i=0;i<count;i++) total+=cards[i];
        return total; // no aces in these fixtures
    }
};
struct Spot {
    std::array<Hand,cap> hands{};
    Id used=1;
    bool splitEights(Id current) {
        if(current>=used || used==cap) return false;
        auto& h=hands[current];
        if(h.count!=2 || h.cards[0]!=8 || h.cards[1]!=8) return false;
        auto& sibling=hands[used];
        sibling.add(h.cards[--h.count]);
        sibling.next=std::exchange(h.next,used++);
        return true;
    }
};
struct Observer {
    std::array<int,11> tags{0,-1,1,1,1,1,1,0,0,0,-1};
    std::array<bool,32> seen{};
    int rc=0;
    void expose(int pos,int value) {
        if(std::exchange(seen[pos],true)) return;
        rc+=tags[value];
    }
};
struct Player {
    Observer observer{};
    int standAt16=0; // synthetic RC threshold against dealer 10 only
    bool stands() const {return observer.rc>=standAt16;}
};
struct Table {
    // Position 0 and 2 belong to observer 0. Position 1 belongs to observer 1.
    std::vector<Spot> spots;
    std::vector<Player> players;
    std::vector<Id> owners;
    Table(std::vector<Id> seats={0,1,0},std::size_t count=2)
        : spots(seats.size()),players(count),owners(std::move(seats)) {
        for(auto id:owners) check(id<players.size());
    }
    Player& atSeat(Id seat) {return players[owners[seat]];}
    int dealt=0, dealer=0;
    void reveal(int position,int value) {
        check(position>=0 && position<dealt);
        for(auto& p:players) p.observer.expose(position,value);
    }
    template<std::size_t N>
    int draw(const std::array<int,N>& shoe,bool faceUp=true) {
        check(std::size_t(dealt)<N && dealt<32);
        int pos=dealt++;
        if(faceUp) reveal(pos,shoe[pos]);
        return shoe[pos];
    }
};
void twoSpots() {
    Table t;
    constexpr std::array shoe{8,10,9,6, 8,7,8,10, 8,3,10,2,10,9,8};
    for(auto& s:t.spots) s.hands[0].add(t.draw(shoe));
    t.dealer=t.draw(shoe);
    for(auto& s:t.spots) s.hands[0].add(t.draw(shoe));
    int hole=t.dealt;
    int hidden=t.draw(shoe,false);
    auto& focal=t.atSeat(0).observer;
    check(&focal==&t.atSeat(2).observer && focal.rc==0 && !focal.seen[hole]);
    auto& x=t.spots[0];
    check(x.splitEights(0));
    x.hands[0].add(t.draw(shoe));
    check(x.splitEights(0));
    check(!x.splitEights(0) && x.used==3);
    check(x.hands[0].next==2 && x.hands[2].next==1 && x.hands[1].next==end);
    int profitX=0, played=0;
    for(Id i=0;i!=end;i=x.hands[i].next) {
        auto& h=x.hands[i];
        h.add(t.draw(shoe));
        if(i==0) {
            check(h.hardTotal()==11);
            h.stake=2;
            h.add(t.draw(shoe));
        } else if(i==2) h.add(t.draw(shoe));
        check(h.hardTotal()==std::array{21,20,17}[played++]);
    }
    auto& y=t.spots[2];
    check(t.spots[1].hands[0].hardTotal()==17 && y.hands[0].hardTotal()==17);
    check(played==3 && y.used==1 && t.dealt==14 && focal.rc==0);
    t.reveal(hole,hidden);
    t.reveal(hole,hidden);
    check(focal.rc==-1 && t.atSeat(1).observer.rc==-1);
    t.dealer+=hidden;
    t.dealer+=t.draw(shoe);
    check(t.dealer==24);
    for(Id i=0;i<x.used;i++) profitX+=x.hands[i].stake;
    int profitY=y.hands[0].stake;
    check(profitX==4 && profitY==1 && profitX*profitY==4);
    std::puts("2 original spots, 2 added split hands, order 0/2/1, dealer 24, x=4 y=1 xy=4");
}
void seatOrder(bool first) {
    Table t(first ? std::vector<Id>{0,1} : std::vector<Id>{1,0});
    constexpr std::array shoe{10,10,6,5,5,10,2};
    auto& left=t.spots[0].hands[0];
    auto& right=t.spots[1].hands[0];
    left.add(t.draw(shoe)); right.add(t.draw(shoe)); t.dealer=t.draw(shoe);
    left.add(t.draw(shoe)); right.add(t.draw(shoe)); t.draw(shoe,false);
    check(left.hardTotal()==15 && right.hardTotal()==15);
    if(!first) left.add(t.draw(shoe)); // other player hits before focal seat
    int rc=t.atSeat(first?0:1).observer.rc;
    check(rc==(first?1:2));
    std::printf("Focal decision in seat %d: RC %+d\n",first?1:2,rc);
}
void divergence() {
    Table t({0,1});
    auto& a=t.atSeat(0);
    auto& b=t.atSeat(1);
    b.observer.tags[7]=1;
    b.standAt16=1;
    constexpr std::array shoe{9,9,10,7,7,6,4};
    for(auto& s:t.spots) s.hands[0].add(t.draw(shoe));
    t.dealer=t.draw(shoe);
    for(auto& s:t.spots) s.hands[0].add(t.draw(shoe));
    t.draw(shoe,false);
    for(auto& s:t.spots) check(s.hands[0].hardTotal()==16);
    check(t.dealer==10 && a.observer.rc==-1 && b.observer.rc==1);
    check(!a.stands() && b.stands() && t.dealt==6);
    std::puts("Same snapshot: hard 16 vs 10, A -1 hit, B +1 stand (preview)");
    t.spots[0].hands[0].add(t.draw(shoe));
    check(a.observer.rc==0 && b.observer.rc==2 && b.stands());
    std::puts("After A draws 4: A 20, B +2 stand (actual)");
    // Same count, different decision thresholds.
    Player copy=a;
    copy.standAt16=1;
    check(a.stands() && !copy.stands());
}
void privateThenPublic() {
    Table t({0,1,2,3,4,5,6,7},8);
    constexpr std::array shoe{5,10};
    t.draw(shoe,false);
    t.atSeat(7).observer.expose(0,5);
    check(t.atSeat(7).observer.rc==1 && t.atSeat(0).observer.rc==0);
    t.reveal(0,5);
    for(auto& p:t.players) check(p.observer.rc==1);
}
}
int main() {
    divergence();
    privateThenPublic();
    twoSpots();
    seatOrder(true);
    seatOrder(false);
    Spot s;
    for(int i=0;i<2;i++) s.hands[0].add(8);
    check(s.splitEights(0));
    s.hands[0].add(8);
    check(s.splitEights(0));
    s.hands[0].add(8);
    check(!s.splitEights(0) && s.hands[0].count==2 && s.used==cap);
}
