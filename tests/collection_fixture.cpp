// x64 MSVC: cl /std:c++20 /EHsc /W4 /WX /O2 collection_fixture.cpp
// Reference for one played bucket. Values are integer ticks, bets use whole units.
#include <array>
#include <cstdint>
#include <cstdlib>
#include <cstdio>
#include <map>
#include <utility>
#include <vector>
namespace {
using I=std::int64_t;
using Pair=std::pair<I,I>;
using Hist=std::map<Pair,I>;
using Dist=std::map<I,I>;
using Powers=std::array<I,5>;
void check(bool ok) {if(!ok) std::abort();}
struct Profile {bool higher, signs, distribution;};
struct Bucket {
    I n=0;
    // terms[d][j] = sum x^(d-j) y^j
    std::array<Powers,5> terms{};
    std::array<I,3> signs{};
    Hist joint;
    void add(Profile p,I x,I y) {
        ++n;
        for(int d=1;d<=(p.higher?4:2);++d) {
            for(int j=0;j<=d;++j) {
                I product=1;
                for(int i=0;i<d;++i) product*=i<j?y:x;
                terms[d][j]+=product;
            }
        }
        if(p.signs) ++signs[1+(x+y>0)-(x+y<0)];
        if(p.distribution) ++joint[{x,y}];
    }
    Powers price(I a,I b) const {
        Powers out{n};
        for(int d=1;d<=4;++d) {
            I choose=1;
            for(int j=0;j<=d;++j) {
                I term=choose*terms[d][j];
                for(int i=0;i<d;++i) term*=i<j?b:a;
                out[d]+=term;
                choose=choose*(d-j)/(j+1);
            }
        }
        return out;
    }
};
Dist price(const Hist& joint,I a,I b) {
    Dist result;
    for(auto [xy,n]:joint) result[a*xy.first+b*xy.second]+=n;
    return result;
}
}
int main() {
    // Opposing spots, zero net, split, double, insurance and fractional payouts.
    const std::vector<Pair> rounds{{10,-10},{10,-10},{-10,10},{0,0},{40,10},
        {-20,15},{-5,-10},{12,5},{10,10},{-10,-10}};
    Bucket standard,extended,distribution,custom;
    for(auto [x,y]:rounds) {
        standard.add({false,false,false},x,y);
        extended.add({true,true,false},x,y);
        distribution.add({false,false,true},x,y);
        custom.add({false,true,true},x,y);
    }
    check(standard.joint.empty() && extended.joint.empty());
    check(standard.terms[3]==Powers{} && distribution.terms[4]==Powers{});
    check(custom.signs==extended.signs && custom.joint==distribution.joint);
    check(extended.signs[1]==4 && price(custom.joint,2,1).at(0)==1);
    for(I a=1;a<=12;++a) for(I b=1;b<=12;++b) {
        Dist replay;
        Powers direct{};
        for(auto [x,y]:rounds) {
            I z=a*x+b*y;
            ++replay[z];
            I power=1;
            for(I& sum:direct) {sum+=power; power*=z;}
        }
        check(price(distribution.joint,a,b)==replay);
        check(extended.price(a,b)==direct);
        for(int j=0;j<=2;++j) {
            check(standard.price(a,b)[j]==direct[j]);
            check(distribution.price(a,b)[j]==direct[j]);
        }
    }
    std::puts("144 wager pairs: joint histograms, mixed moments and replay match. Zero-net rounds: 4 -> 1.");
}
