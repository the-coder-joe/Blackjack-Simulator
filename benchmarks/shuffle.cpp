// x64 MSVC: cl /O2 /EHsc /std:c++20 shuffle.cpp
// Run shuffle.exe for follow-up tests or shuffle.exe original for the initial set.
// Single-worker microbenchmark. See Shuffle.md for scope and references.
#include <algorithm>
#include <array>
#include <bit>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <random>
#include <intrin.h>

using namespace std;
using U = uint32_t;
using W = uint64_t;
#ifndef DECKS
#define DECKS 6
#endif
constexpr U N = 52 * DECKS, cut = N/4, trials = 9, shoes = 40000;
static_assert(DECKS>=1 && DECKS<=8);
using Shoe = array<uint8_t,N>;

struct Pcg {
    W state = 0, inc;
    Pcg(W seed, W stream=54) : inc(2*stream+1) {
        (*this)(); state += seed; (*this)();
    }
    U operator()() {
        W x = state;
        state = x * 6364136223846793005ULL + inc;
        return rotr(U(((x >> 18)^x) >> 27), int(x >> 59));
    }
};

struct Xoshiro {
    W a,b,c,d;
    static W mix(W& s) {
        W z = s += 0x9e3779b97f4a7c15ULL;
        z = (z ^ (z>>30))*0xbf58476d1ce4e5b9ULL;
        z = (z ^ (z>>27))*0x94d049bb133111ebULL;
        return z ^ (z>>31);
    }
    Xoshiro(W s) : a(mix(s)), b(mix(s)), c(mix(s)), d(mix(s)) {}
    W word() {
        W value = rotl(a+d,23)+a, t=b<<17;
        c ^= a; d ^= b; b ^= c; a ^= d; c ^= t; d = rotl(d,45);
        return value;
    }
    U operator()() {return U(word() >> 32);}
};

constexpr auto thresholds = [] {
    array<array<U,N+1>,3> t{};
    for (U n=1;n<=N;n++) {
        U product=1;
        for (U k=0;k<3 && k<n;k++) {
            product *= n-k;
            t[k][n] = U(0-product)%product;
        }
    }
    return t;
}();

// Draw K indices with ranges n, n-1, ... from one word. Reject the entire
// tuple before touching the shoe if the final remainder is too small.
template<int K, class R>
void pick(Shoe& s, U n, R& rng) {
    U i,j=0,k=0;
    W p;
    do {
        p=W(rng())*n; i=U(p>>32);
        if constexpr(K>=2) {p=W(U(p))*(n-1); j=U(p>>32);}
        if constexpr(K>=3) {p=W(U(p))*(n-2); k=U(p>>32);}
    } while (U(p)<thresholds[K-1][n]);
    swap(s[n-1],s[i]);
    if constexpr(K>=2) swap(s[n-2],s[j]);
    if constexpr(K>=3) swap(s[n-3],s[k]);
}

template<class R,int K,bool full=false>
W run(U seed, U iterations, bool check=false) {
    R rng(seed);
    Shoe original{};
    for (U i=0;i<N;i++) original[i]=uint8_t(i%52);
    W hash=0;
    for (U t=0;t<iterations;t++) {
        Shoe s=original;
        U n=N;
        constexpr U stop=full?1:cut;
        if constexpr(K==0) {
            while(n>stop) {
                U j=uniform_int_distribution<U>(0,n-1)(rng);
                swap(s[n-1],s[j]); --n;
            }
        } else {
            while (n>=stop+K) { pick<K>(s,n,rng); n-=K; }
            while (n>stop) { pick<1>(s,n,rng); --n; }
        }
        // Final round crosses cut by 0..6 cards. Consume from high to low.
        U end=cut-t%7;
        while(n>end) { pick<1>(s,n,rng); --n; }
        U sum=0;
        for(U i=end;i<N;i++) sum+=s[i]*(i+1);
        hash+=sum;
        if(check) {
            array<int,52> counts{};
            for(auto v:s) {if(v>=52) abort(); ++counts[v];}
            for(int c:counts) if(c!=DECKS) abort();
        }
    }
    return hash;
}

// Exhaust every input of a small word. Every accepted ordered triple
// must have exactly the same number of preimages.
void checkTriples() {
    constexpr U range=65536;
    for(U n=3;n<=41;++n) {
        U product=n*(n-1)*(n-2);
        array<U,range> histogram{};
        for(U x=0;x<range;++x) {
            U p=x*n, a=p/range;
            p=(p%range)*(n-1); U b=p/range;
            p=(p%range)*(n-2); U c=p/range;
            if(p%range >= range%product)
                ++histogram[(a*(n-1)+b)*(n-2)+c];
        }
        for(U i=0;i<product;++i) if(histogram[i]!=range/product) abort();
    }
}

int originalBench() {
    checkTriples();
    printf("%u decks\n",N/52);
    Pcg test(42);
    if(test()!=0xa15c02b7u || test()!=0x7b47f409u) abort();
    struct Case { const char* name; W (*fn)(U,U,bool); array<double,trials> ms{}; };
    Case tests[]={
        {"MT std full",run<mt19937,0,true>},
        {"MT std partial",run<mt19937,0>},
        {"MT partial",run<mt19937,1>},
        {"PCG full",run<Pcg,1,true>},
        {"PCG partial",run<Pcg,1>},
        {"PCG pairs",run<Pcg,2>},
        {"PCG triples",run<Pcg,3>},
        {"Xoshiro partial",run<Xoshiro,1>},
        {"Xoshiro pairs",run<Xoshiro,2>},
        {"Xoshiro triples",run<Xoshiro,3>}
    };
    W checksum=0;
    for(auto& testCase:tests)
        if(testCase.fn(42,500,true)!=testCase.fn(42,500,false)) abort();
    for(U t=0;t<trials;t++) for(U i=0;i<size(tests);i++) {
        auto& c=tests[(i+t)%size(tests)];
        using Clock=chrono::steady_clock;
        auto start=Clock::now();
        checksum+=c.fn(42+t,shoes,false);
        c.ms[t]=chrono::duration<double,milli>(Clock::now()-start).count();
    }
    for(auto& c:tests) {
        sort(c.ms.begin(),c.ms.end());
        printf("%-18s %.2f ms [%.2f, %.2f]\n",c.name,c.ms[trials/2],c.ms[0],c.ms.back());
    }
    printf("checksum %llu\n",(unsigned long long)checksum);
    return 0;
}

struct BothHalves : Xoshiro {
    using Xoshiro::Xoshiro;
    U low=0;
    bool saved=false;
    U operator()() {
        saved=!saved;
        if(!saved) return low;
        W x=word(); low=U(x); return U(x>>32);
    }
};

constexpr auto sixThreshold=[] {
    array<W,N+1> t{};
    for (U n=6;n<=N;++n) {
        W p=1;
        for(U i=0;i<6;i++) p*=n-i;
        t[n]=(W(0)-p)%p;
    }
    return t;
}();

void six(Shoe& s,U n,Xoshiro& rng,bool verify) {
    W j[6], rem;
    do {
        W x=rng.word();
        rem=x;
        for(U i=0;i<6;i++) rem=_umul128(rem,n-i,&j[i]);
        if(verify) {
            W p=1,index=0,hi;
            for(U i=0;i<6;i++) {
                if(j[i]>=n-i) abort();
                index=index*(n-i)+j[i]; p*=n-i;
            }
            W lo=_umul128(x,p,&hi);
            if(hi!=index || lo!=rem || sixThreshold[n]!=(0-p)%p) abort();
        }
    } while(rem<sixThreshold[n]);
    for(U i=0;i<6;i++) swap(s[n-1-i],s[j[i]]);
}

enum Mode { eager, lazy, lazy3, buffered, blocks, upper, halves, wide, streams };
template<Mode M,int lanes=1,bool check=false>
W experiment(U seed,U iterations,bool early) {
    using R=conditional_t<M==halves,BothHalves,conditional_t<M==wide || M==upper,Xoshiro,Pcg>>;
    array<R,lanes> rng=[&]<size_t... I>(index_sequence<I...>){
        if constexpr(M==streams) return array<R,lanes>{Pcg(seed,54+I)...};
        else return array<R,1>{R(seed)};
    }(make_index_sequence<lanes>{});
    Shoe original{};
    for(U i=0;i<N;++i) original[i]=uint8_t(i%52);
    W hash=0;
    if(iterations%lanes) abort();
    for(U t=0;t<iterations;t+=lanes) {
        array<Shoe,lanes> pool;
        for(auto& s:pool) s=original;
        U n=N;
        if constexpr(M==wide) {
            while(n>=cut+6) {six(pool[0],n,rng[0],check);n-=6;}
        } else if constexpr(M!=lazy && M!=lazy3 && M!=buffered && M!=blocks) {
            while(n>=cut+3) {
                for(int l=0;l<lanes;l++) pick<3>(pool[l],n,rng[l]);
                n-=3;
            }
        }
        for(int l=0;l<lanes;l++) {
            auto& s=pool[l]; auto& r=rng[l];
            U left=n, sum=0, id=t+l;
            // Synthetic early departure at 25% of the shoe, plus 0..6 cards.
            U end=(early?N-cut:cut)-id%7;
            if constexpr(M==buffered) {
                // One draw per request. Preparation never reads the stopping depth.
                array<uint8_t,3> buffer{};
                U pos=3;
                for(U i=N;i>end;--i) {
                    if(pos==3) {
                        U a,b,c;
                        W p;
                        do {
                            p=W(r())*left; a=U(p>>32);
                            p=W(U(p))*(left-1); b=U(p>>32);
                            p=W(U(p))*(left-2); c=U(p>>32);
                        } while(U(p)<thresholds[2][left]);
                        auto pull=[&](U j) {
                            auto v=s[j];
                            --left; s[j]=s[left];
                            if constexpr(check) s[left]=v;
                            return v;
                        };
                        buffer[0]=pull(a); buffer[1]=pull(b); buffer[2]=pull(c);
                        pos=0;
                    }
                    sum+=buffer[pos++]*i;
                }
            } else if constexpr(M==lazy || M==lazy3) {
                if constexpr(M==lazy3) {
                    while(left>=end+3) {
                        U a,b,c;
                        W p;
                        do {
                            p=W(r())*left; a=U(p>>32);
                            p=W(U(p))*(left-1); b=U(p>>32);
                            p=W(U(p))*(left-2); c=U(p>>32);
                        } while(U(p)<thresholds[2][left]);
                        auto consume=[&](U j) {
                            auto v=s[j]; sum+=v*left;
                            --left; s[j]=s[left];
                            if constexpr(check) s[left]=v;
                        };
                        consume(a); consume(b); consume(c);
                    }
                }
                // Remove a single card without storing it in the prepared region.
                while(left>end) {
                    W p;
                    do {p=W(r())*left;} while(U(p)<thresholds[0][left]);
                    U j=U(p>>32);
                    auto v=s[j]; sum+=v*left;
                    --left; s[j]=s[left];
                    if constexpr(check) s[left]=v;
                }
            } else if constexpr(M==blocks) {
                for(U i=N;i>end;) {
                    if(i==left) {
                        for(int k=0;k<4 && left>=3;k++) {
                            pick<3>(s,left,r);left-=3;
                        }
                        if(i==left) {pick<1>(s,left,r);--left;}
                    }
                    --i; sum+=s[i]*(i+1);
                }
            } else {
                while(left>min(end,cut)) {pick<1>(s,left,r);--left;}
                for(U i=end;i<N;i++) sum+=s[i]*(i+1);
            }
            hash+=sum;
            if constexpr(check) {
                array<int,52> counts{};
                for(auto v:s) {if(v>=52) abort();++counts[v];}
                for(int c:counts) if(c!=DECKS) abort();
            }
        }
    }
    return hash;
}

template<Mode M,int L=1>
auto validated() {
    for(bool early:{false,true}) {
        W x=experiment<M,L,true>(42,500,early);
        if(x!=experiment<M,L>(42,500,early)) abort();
    }
    return experiment<M,L>;
}

int main(int argc,char**) {
    if(argc>1) return originalBench();
    checkTriples();
    if(experiment<eager>(42,500,false)!=run<Pcg,3>(42,500)) abort();
    struct Case {const char* name; W (*fn)(U,U,bool);array<double,trials> ms{};};
    Case cases[]={
        {"PCG triples",validated<eager>()},
        {"PCG lazy single",validated<lazy>()},
        {"PCG lazy triples",validated<lazy3>()},
        {"PCG buffer 3",validated<buffered>()},
        {"PCG lazy 12",validated<blocks>()},
        {"Xoshiro upper",validated<upper>()},
        {"Xoshiro halves",validated<halves>()},
        {"Xoshiro six",validated<wide>()},
        {"PCG 2 streams",validated<streams,2>()},
        {"PCG 4 streams",validated<streams,4>()}
    };
    W hash=0;
    for(bool early:{false,true}) {
        printf("%u decks, early %d\n",N/52,int(early));
        if(experiment<buffered>(42,1,early)!=experiment<lazy3>(42,1,early)) abort();
        for(U t=0;t<trials;t++) for(U i=0;i<size(cases);i++) {
            auto& c=cases[(i+t)%size(cases)];
            using Clock=chrono::steady_clock;
            auto start=Clock::now();
            hash+=c.fn(42+t,shoes,early);
            c.ms[t]=chrono::duration<double,milli>(Clock::now()-start).count();
        }
        for(auto& c:cases) {
            sort(c.ms.begin(),c.ms.end());
            printf("%-18s %.2f ms [%.2f, %.2f]\n",c.name,c.ms[trials/2],c.ms[0],c.ms.back());
        }
    }
    printf("checksum %llu\n",(unsigned long long)hash);
    return 0;
}


