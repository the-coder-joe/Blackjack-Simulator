// MSVC x64: cl /O2 /std:c++20 /EHsc strategy.cpp
// Synthetic strategy kernel only. No game strategy or payout estimates.
#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <random>
#include <vector>

namespace {
using Byte = std::uint8_t;
enum Action : Byte { none=0, hit=1, stand=2, dbl=4, split=8, surrender=16 };
using Order = std::array<Byte,5>;
using Row = std::array<Byte,32>;
void require(bool ok) { if (!ok) std::abort(); }

Byte scan(const Order& order, Byte mask) {
    for (Byte a : order) if (a & mask) return a;
    return none;
}
Row compile(const Order& order) {
    Row row{};
    // Overlay higher-priority actions last.
    for (auto it=order.rbegin(); it!=order.rend(); ++it)
        for (unsigned mask=0; mask<32; ++mask)
            if (mask & *it) row[mask]=*it;
    return row;
}

// TC = RC * 52 / remaining. Threshold is expressed in half steps.
// Normalize >= and < to a single lower boundary, then invert for <.
int boundary(int remaining, int halves, bool floored) {
    // floor(TC) >= h/2 iff TC >= ceil(h/2).
    int num = floored ? (halves/2 + (halves%2>0)) * remaining
                      : halves*remaining;
    int den = floored ? 52 : 104;
    return num/den + (num%den>0);
}
bool reference(int rc,int remaining,int halves,bool floored) {
    int x=rc*52;
    if (!floored) return 2*x >= halves*remaining;
    int q=x/remaining;
    if(x%remaining<0) --q;
    return q*2 >= halves;
}

void verify() {
    Order p{hit,stand,dbl,split,surrender};
    int orders=0;
    do {
        // Only count the permutation with sorted unused suffix.
        for(int n=1;n<=5;++n) {
            if(!std::is_sorted(p.begin()+n,p.end())) continue;
            Order order{};
            std::copy_n(p.begin(),n,order.begin());
            Row row=compile(order);
            for(Byte m=0;m<32;++m) require(row[m]==scan(order,m));
            ++orders;
        }
    } while(std::next_permutation(p.begin(),p.end()));
    require(orders==325);
    auto pair=compile({split});
    auto hard16=compile({surrender,hit});
    require(pair[hit|stand]==none && hard16[hit|stand]==hit);
    require(compile({dbl,hit})[hit|stand]==hit);
    require(compile({dbl,hit})[hit|stand|dbl]==dbl);
    int checks=0;
    for(int d=1;d<=416;++d) for(int h=-21;h<=21;++h)
        for(bool floor : {false,true}) {
            int b=boundary(d,h,floor);
            for(int rc=-100;rc<=100;++rc) {
                require((rc>=b)==reference(rc,d,h,floor));
                ++checks;
            }
        }
    std::printf("%d mask checks, %d boundary checks passed\n",orders*32,checks);
}

constexpr int cells=400;
constexpr Order choices[]={{hit},{stand},{dbl,hit},{dbl,stand},{split,hit},
    {surrender,hit},{split,dbl,hit},{surrender,stand}};
struct Cell {Byte base,alternate; int halfIndex;};
struct Query {std::uint16_t cell,remaining; std::int16_t rc; Byte legal;};
struct Plan {
    std::array<Cell,cells> grid{};
    std::array<Row,std::size(choices)> shared{};
    std::array<std::array<Row,2>,cells> direct{};
    std::array<std::array<std::int16_t,417>,21> limits{};
    explicit Plan(bool simple) {
        for(unsigned i=0;i<shared.size();++i) shared[i]=compile(choices[i]);
        for(int i=0;i<cells;++i) {
            auto& c=grid[i];
            c.base=Byte(simple && i%5 ? i%2 : i%shared.size());
            c.alternate=Byte((i+3)%shared.size());
            c.halfIndex=i%21-10;
            direct[i]={shared[c.base],shared[c.alternate]};
        }
        for(int h=-10;h<=10;++h) for(int d=1;d<=416;++d)
            limits[h+10][d]=std::int16_t(boundary(d,h,true));
    }
};
enum Mode { interpret, compareScan, shared, direct };
template<Mode M>
Byte choose(const Plan& p, Query q) {
    const Cell& c=p.grid[q.cell];
    bool use=false;
    if(q.cell%10==0) {
        if constexpr(M==interpret) use=reference(q.rc,q.remaining,c.halfIndex,true);
        else use=q.rc>=p.limits[c.halfIndex+10][q.remaining];
    }
    if constexpr(M==direct) return p.direct[q.cell][use][q.legal];
    Byte id=use ? c.alternate : c.base;
    if constexpr(M==shared) return p.shared[id][q.legal];
    return scan(choices[id],q.legal);
}
template<Mode M>
std::uint64_t run(const Plan& p,const std::vector<Query>& data) {
    std::uint64_t sum=0;
    for(auto q:data) sum+=choose<M>(p,q);
    return sum;
}
}
void benchmark(bool simple) {
    std::puts(simple ? "Mostly hit/stand" : "Mixed");
    Plan plan(simple);
    std::mt19937 rng(42);
    std::vector<Query> data(2000000);
    for(auto& q:data) {
        q.cell=rng()%cells; q.remaining=78+rng()%235;
        q.rc=int(rng()%41)-20; q.legal=Byte(3|(rng()&28));
        auto expected=choose<interpret>(plan,q);
        require(expected==choose<compareScan>(plan,q) &&
                expected==choose<shared>(plan,q) && expected==choose<direct>(plan,q));
    }
    struct Test {const char* name; decltype(&run<interpret>) fn; double ms[12]{};};
    Test tests[]={{"reference",run<interpret>},{"boundary + scan",run<compareScan>},
                  {"shared rows",run<shared>},{"direct rows",run<direct>}};
    std::uint64_t sum=0;
    for(int t=0;t<12;++t) for(int i=0;i<4;++i) {
        auto& test=tests[(i+t)%4];
        using Clock=std::chrono::steady_clock;
        auto start=Clock::now();
        sum+=test.fn(plan,data);
        test.ms[t]=std::chrono::duration<double,std::milli>(Clock::now()-start).count();
    }
    for(auto& test:tests) {
        std::sort(test.ms,test.ms+12);
        std::printf("%s %.3f ms\n",test.name,(test.ms[5]+test.ms[6])/2);
    }
    std::printf("checksum %llu\n",static_cast<unsigned long long>(sum));
}
int main() {
    verify();
    benchmark(false);
    benchmark(true);
}
