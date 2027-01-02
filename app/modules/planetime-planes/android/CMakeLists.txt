cmake_minimum_required(VERSION 3.22)
project(planetimeplanes CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

find_package(MapLibreAndroid REQUIRED CONFIG)

add_library(planetimeplanes SHARED src/main/cpp/planes.cpp)
target_include_directories(planetimeplanes PRIVATE ../apple/shared)
target_compile_options(planetimeplanes PRIVATE -Wall -Wextra -O2 -fvisibility=hidden)
target_link_options(planetimeplanes PRIVATE -Wl,-z,max-page-size=16384)
# Only its headers: the library itself is in the app already.
target_link_libraries(planetimeplanes PRIVATE MapLibreAndroid::maplibre GLESv3 log)
