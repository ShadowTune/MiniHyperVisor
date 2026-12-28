cmake_minimum_required(VERSION 3.16)
project(minihypervisor_agent LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
add_compile_options(-Wall -Wextra -Wpedantic)

find_package(PkgConfig REQUIRED)
pkg_check_modules(LIBVIRT REQUIRED IMPORTED_TARGET libvirt)

add_library(mh-core src/hypervisor.cpp src/format.cpp src/spec.cpp)
target_include_directories(mh-core PUBLIC src)
target_link_libraries(mh-core PUBLIC PkgConfig::LIBVIRT)

add_executable(mh-agent src/main.cpp)
target_link_libraries(mh-agent PRIVATE mh-core)

enable_testing()
add_executable(format-test tests/format_test.cpp)
target_link_libraries(format-test PRIVATE mh-core)
add_test(NAME format COMMAND format-test)
# Runs against libvirt's built-in pretend hypervisor, so KVM is not needed.
add_test(NAME lists-machines COMMAND mh-agent --uri test:///default --json)
set_tests_properties(lists-machines PROPERTIES PASS_REGULAR_EXPRESSION "\"state\":\"running\"")
add_executable(lifecycle-test tests/lifecycle_test.cpp)
target_link_libraries(lifecycle-test PRIVATE mh-core)
add_test(NAME lifecycle COMMAND lifecycle-test)
