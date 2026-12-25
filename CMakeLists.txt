cmake_minimum_required(VERSION 3.20)
project(BlackjackSimulator LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
# Build the C++ runtime in, so the app runs on machines without the Visual C++ redistributable.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

set(engine_sources
    src/Blackjack.Native/cards.cpp
    src/Blackjack.Native/round.cpp
    src/Blackjack.Native/strategy.cpp
    src/Blackjack.Native/table.cpp
    src/Blackjack.Native/aggregation.cpp
    src/Blackjack.Native/histogram.cpp
    src/Blackjack.Native/fast.cpp
)
add_library(blackjack_engine OBJECT ${engine_sources})
target_include_directories(blackjack_engine PUBLIC src/Blackjack.Native)

# Release packaging turns this on. It links a recording copy of the DLL, plays typical setups
# through it, then links the real DLL tuned to that recording. Build it as Release with MSVC.
option(BLACKJACK_TRAINED "Tune the native DLL from a recorded run" OFF)
if(BLACKJACK_TRAINED)
    set(training ${CMAKE_BINARY_DIR}/training)
    file(MAKE_DIRECTORY ${training})
    add_library(blackjack_trained OBJECT ${engine_sources} src/Blackjack.Native/blackjack.cpp)
    target_include_directories(blackjack_trained PRIVATE src/Blackjack.Native src/Blackjack.Native/include)
    target_compile_definitions(blackjack_trained PRIVATE BLACKJACK_BUILD_DLL)
    target_compile_options(blackjack_trained PRIVATE /GL)

    add_library(blackjack_recorder SHARED $<TARGET_OBJECTS:blackjack_trained>)
    # The recording is written beside the DLL, so keep both with the profile.
    set_target_properties(blackjack_recorder PROPERTIES LINKER_LANGUAGE CXX RUNTIME_OUTPUT_DIRECTORY $<1:${training}>)
    target_link_options(blackjack_recorder PRIVATE /LTCG /GENPROFILE:PGD=${training}/engine.pgd)
    # The recording copy needs this library beside it to run.
    get_filename_component(compiler_folder ${CMAKE_CXX_COMPILER} DIRECTORY)
    add_custom_command(TARGET blackjack_recorder POST_BUILD COMMAND ${CMAKE_COMMAND} -E copy_if_different
        ${compiler_folder}/pgort140.dll $<TARGET_FILE_DIR:blackjack_recorder>)

    add_executable(blackjack_training packaging/training.cpp)
    target_include_directories(blackjack_training PRIVATE src/Blackjack.Native/include)
    add_custom_command(OUTPUT ${training}/results.txt
        COMMAND ${CMAKE_COMMAND} -DTRAINING=$<TARGET_FILE:blackjack_training> -DDLL=$<TARGET_FILE:blackjack_recorder>
            -DRESULTS=${training}/results.txt -DRECORDING=${training}/engine.pgd
            -P ${CMAKE_SOURCE_DIR}/packaging/Record.cmake
        DEPENDS blackjack_recorder blackjack_training packaging/Record.cmake
        COMMENT "Recording a training run" VERBATIM)

    add_library(blackjack_native SHARED $<TARGET_OBJECTS:blackjack_trained> ${training}/results.txt)
    set_target_properties(blackjack_native PROPERTIES LINKER_LANGUAGE CXX)
    target_link_options(blackjack_native PRIVATE /LTCG /USEPROFILE:PGD=${training}/engine.pgd)
    add_custom_command(TARGET blackjack_native POST_BUILD
        COMMAND blackjack_training $<TARGET_FILE:blackjack_native> ${training}/results.txt check VERBATIM)
else()
    add_library(blackjack_native SHARED src/Blackjack.Native/blackjack.cpp)
    target_link_libraries(blackjack_native PRIVATE blackjack_engine)
    target_compile_definitions(blackjack_native PRIVATE BLACKJACK_BUILD_DLL)
endif()
target_include_directories(blackjack_native PUBLIC src/Blackjack.Native/include)

include(CTest)
if(BUILD_TESTING)
    add_executable(abi_test tests/abi_test.cpp)
    target_link_libraries(abi_test PRIVATE blackjack_native blackjack_engine)
    add_test(NAME abi_test COMMAND abi_test)
    add_subdirectory(tests)
endif()

add_subdirectory(benchmarks)
