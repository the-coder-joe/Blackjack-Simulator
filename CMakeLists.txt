cmake_minimum_required(VERSION 3.20)
project(BlackjackSimulator LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(blackjack_engine OBJECT
    src/Blackjack.Native/cards.cpp
    src/Blackjack.Native/round.cpp
    src/Blackjack.Native/strategy.cpp
    src/Blackjack.Native/table.cpp
    src/Blackjack.Native/aggregation.cpp
    src/Blackjack.Native/histogram.cpp
)
target_include_directories(blackjack_engine PUBLIC src/Blackjack.Native)

add_library(blackjack_native SHARED src/Blackjack.Native/blackjack.cpp)
target_link_libraries(blackjack_native PRIVATE blackjack_engine)
target_include_directories(blackjack_native PUBLIC src/Blackjack.Native/include)
target_compile_definitions(blackjack_native PRIVATE BLACKJACK_BUILD_DLL)

include(CTest)
if(BUILD_TESTING)
    # Keep the C caller beside the DLL for Windows loader discovery.
    add_executable(native_smoke tests/native_smoke.c)
    target_link_libraries(native_smoke PRIVATE blackjack_native)
    add_test(NAME native_smoke COMMAND native_smoke)
    add_executable(abi_test tests/abi_test.cpp)
    target_link_libraries(abi_test PRIVATE blackjack_native blackjack_engine)
    add_test(NAME abi_test COMMAND abi_test)
    add_subdirectory(tests)
endif()

add_subdirectory(benchmarks)
