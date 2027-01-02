cmake_minimum_required(VERSION 3.16)
project(g4cf CXX)
find_package(Geant4 11.5.0 EXACT REQUIRED CONFIG)
include(${Geant4_USE_FILE})

foreach(tool g4cf g4eta)
    add_executable(${tool} ${tool}.cc)
    target_link_libraries(${tool} ${Geant4_LIBRARIES})
    if(MSVC)
        target_compile_options(${tool} PRIVATE /utf-8)
    endif()
    # Only stamp a successfully linked executable, never a stale CMake cache.
    add_custom_command(TARGET ${tool} POST_BUILD
        BYPRODUCTS "${CMAKE_CURRENT_BINARY_DIR}/${tool}${CMAKE_EXECUTABLE_SUFFIX}.version"
        COMMAND "${CMAKE_COMMAND}" "-DEXE=$<TARGET_FILE:${tool}>" "-DTOOL=${tool}"
                "-DVERSION=${Geant4_VERSION}" -P "${CMAKE_CURRENT_SOURCE_DIR}/stamp.cmake"
        VERBATIM)
endforeach()
