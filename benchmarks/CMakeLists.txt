foreach(benchmark IN ITEMS shuffle count_tags strategy accumulation)
    add_executable(benchmark_${benchmark} EXCLUDE_FROM_ALL ${benchmark}.cpp)
endforeach()

add_executable(benchmark_collector EXCLUDE_FROM_ALL collector.cpp)
target_link_libraries(benchmark_collector PRIVATE blackjack_engine)
