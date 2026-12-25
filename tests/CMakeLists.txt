foreach(fixture IN ITEMS round table participation aggregation collection)
    add_executable(${fixture}_fixture ${fixture}_fixture.cpp)
    add_test(NAME ${fixture}_fixture COMMAND ${fixture}_fixture)
endforeach()

# Exercise the same objects as the DLL without exporting private C++ types.
foreach(component IN ITEMS cards round strategy table replay exact histogram collection aggregation count_oracle)
    add_executable(${component}_test ${component}_test.cpp)
    target_link_libraries(${component}_test PRIVATE blackjack_engine)
    add_test(NAME ${component}_test COMMAND ${component}_test)
endforeach()
