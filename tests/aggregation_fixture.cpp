// MSVC x64: cl /std:c++20 /EHsc /W4 /WX /O2 aggregation_fixture.cpp
// Exact small-sample oracle: returns in tenths, wagers and profits in cents.
#include <array>
#include <cmath>
#include <compare>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <map>
#include <vector>

namespace {
using I=std::int64_t;
using U=std::uint64_t;
void check(bool ok) {if(!ok) std::abort();}
enum Activity { watch, one, two, missed, search };
struct Key {
    int batch, player, halfCount, depth;
    Activity activity;
    auto operator<=>(const Key&) const = default;
};
struct Round { Key key; I x=0,y=0; };
struct Moments {
    U n=0;
    I x=0,y=0,xx=0,yy=0,xy=0;
    void add(I a,I b) {
        ++n; x+=a; y+=b; xx+=a*a; yy+=b*b; xy+=a*b;
    }
};
struct Result {
    U n=0,hands=0,played=0,deals=0;
    I profit=0,squares=0,initial=0;
    bool operator==(const Result&) const = default;
    void record(Activity s,U count,I stake,I net,I squared) {
        n+=count;
        if(s!=search) deals+=count;
        if(s==one || s==two) {played+=count; hands+=count*(s==two?2:1);}
        initial+=stake*I(count); profit+=net; squares+=squared;
    }
};
struct Bet { I a,b; };
Bet wager(Key k,I high) {
    if(k.activity!=one && k.activity!=two) return {0,0};
    I x=k.halfCount>=6?high:(k.halfCount<0?500:1000);
    return {x+(k.depth>=156?500:0),k.activity==two?2500:0};
}
using Sample=std::array<std::array<Result,2>,3>;
using Groups=std::map<Key,Moments>;
Sample replay(const std::vector<Round>& rounds,I high) {
    Sample s{};
    for(auto r:rounds) {
        auto k=r.key;
        auto [a,b]=wager(k,high);
        I p=(a*r.x+b*r.y)/10;
        s[k.batch][k.player].record(k.activity,1,a+b,p,p*p);
    }
    return s;
}
Sample reprice(const Groups& groups,I high) {
    Sample s{};
    for(auto& [k,m]:groups) {
        auto [a,b]=wager(k,high);
        I p=(a*m.x+b*m.y)/10;
        I q=(a*a*m.xx+2*a*b*m.xy+b*b*m.yy)/100;
        s[k.batch][k.player].record(k.activity,m.n,a+b,p,q);
    }
    return s;
}
// Delete the same batch from both ramps to keep their samples paired.
double differenceSE(const Sample& a,const Sample& b) {
    std::array<double,3> differences{};
    double mean=0;
    for(int omit=0;omit<3;++omit) {
        I delta=0; U count=0;
        for(int j=0;j<3;++j) if(j!=omit) {
            check(a[j][0].n==b[j][0].n);
            delta+=b[j][0].profit-a[j][0].profit;
            count+=a[j][0].n;
        }
        check(count>0);
        differences[omit]=double(delta)/double(count);
        mean+=differences[omit]/3;
    }
    double sum=0;
    for(double d:differences) sum+=(d-mean)*(d-mean);
    return std::sqrt(2*sum/3);
}
}
int main() {
    const std::vector<Round> rounds{
        {{0,0,6,90,one},20}, {{0,0,6,90,one},-5}, {{0,0,0,110,watch}},
        {{0,1,0,90,two},10,10}, {{0,1,0,90,two},-10,-10}, {{0,1,0,110,one},0},
        {{1,0,6,170,two},10,-10}, {{1,0,6,170,two},-10,10},
        {{1,0,0,0,missed}}, {{1,0,0,0,search}},
        {{1,1,0,170,one},-10}, {{1,1,0,170,one},10}, {{1,1,0,180,one},15},
        {{2,0,-1,110,one},12}, {{2,0,6,150,one},-10},
        {{2,1,0,110,watch}}, {{2,1,0,150,two},40,10}
    };
    Groups groups;
    for(auto r:rounds) groups[r.key].add(r.x,r.y);
    auto a=reprice(groups,5000), b=reprice(groups,7500);
    check(a==replay(rounds,5000) && b==replay(rounds,7500));
    check(a[0][0].profit==7500 && a[0][0].squares==106250000);
    check(b[0][0].profit==11250 && b[0][0].squares==239062500);
    check(a[0][1].squares==24500000 && a[1][0].squares==18000000);
    check(a[1][0].n==4 && a[1][0].deals==3 && a[1][0].hands==4 && a[1][0].played==2);
    check(a[2][1].profit==6500);
    for(auto& batch:a) check(batch[0].deals==batch[1].deals);
    for(I high=1000;high<=10000;high+=100) check(reprice(groups,high)==replay(rounds,high));
    check(differenceSE(a,a)==0 && differenceSE(a,b)>0);
    // Independent hand calculation: group profit changes in cents are +3750, 0, -2500.
    const double u=-2500.0/6, v=1250.0/5, w=3750.0/7;
    const double expected=std::sqrt(2.0/9*((u-v)*(u-v)+(u-w)*(u-w)+(v-w)*(v-w)));
    check(std::abs(differenceSE(a,b)-expected)<1e-9);
    Moments counter;
    counter.n=U{1}<<32; counter.add(0,0);
    check(counter.n==4294967297ULL);
    std::printf("91 ramps matched replay, +3 bucket $75 -> $112.50, paired SE %.4f cents/opportunity\n",differenceSE(a,b));
}
