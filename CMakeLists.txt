cmake_minimum_required(VERSION 3.20)
project(BlackjackSimulator LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
# Build the C++ runtime in, so the app runs on machines without the Visual C++ redistributable.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_library(blackjack_engine OBJECT
    src/Blackjack.Native/cards.cpp
    src/Blackjack.Native/round.cpp
    src/Blackjack.Native/strategy.cpp
    src/Blackjack.Native/table.cpp
    src/Blackjack.Native/aggregation.cpp
    src/Blackjack.Native/histogram.cpp
    src/Blackjack.Native/fast.cpp
)
target_include_directories(blackjack_engine PUBLIC src/Blackjack.Native)

add_library(blackjack_native SHARED src/Blackjack.Native/blackjack.cpp)
target_link_libraries(blackjack_native PRIVATE blackjack_engine)
target_include_directories(blackjack_native PUBLIC src/Blackjack.Native/include)
target_compile_definitions(blackjack_native PRIVATE BLACKJACK_BUILD_DLL)

include(CTest)
if(BUILD_TESTING)
    add_executable(abi_test tests/abi_test.cpp)
    target_link_libraries(abi_test PRIVATE blackjack_native blackjack_engine)
    add_test(NAME abi_test COMMAND abi_test)
    add_subdirectory(tests)
endif()

add_subdirectory(benchmarks)
