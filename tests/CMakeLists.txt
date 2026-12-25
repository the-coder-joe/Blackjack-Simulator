# Exercise the same objects as the DLL without exporting private C++ types.
foreach(component IN ITEMS cards round strategy table exact histogram collection aggregation count_oracle fast)
    add_executable(${component}_test ${component}_test.cpp)
    target_link_libraries(${component}_test PRIVATE blackjack_engine)
    add_test(NAME ${component}_test COMMAND ${component}_test)
endforeach()
