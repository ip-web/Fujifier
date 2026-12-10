# Builds the vendored Fotufilm engine core plus the Fujify C-ABI shim as the
# Android FFI library the Android head loads. The core is an unmodified C++
# port of FotufilmCore shipped by Photon Camera (pin v1.29.2.3 / 666fb29ac).
# See LICENSE, NOTICE and THIRD_PARTY_NOTICES.md beside this file.
cmake_minimum_required(VERSION 3.22.1)
project(fotufilm_ffi CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

file(GLOB FOTUFILM_CORE_SOURCES CONFIGURE_DEPENDS
    "${CMAKE_CURRENT_SOURCE_DIR}/core/*.cpp")

# The stock JSON files are vendored assets, not compiled here; the count is
# baked into the C-ABI surface so the shim reports what was actually shipped.
file(GLOB FOTUFILM_STOCK_JSON
    "${CMAKE_CURRENT_SOURCE_DIR}/assets/stocks/*.json")
list(LENGTH FOTUFILM_STOCK_JSON FOTUFILM_STOCK_COUNT)

add_library(fotufilm_ffi SHARED
    ${FOTUFILM_CORE_SOURCES}
    "${CMAKE_CURRENT_SOURCE_DIR}/fotufilm_capi.cpp")

target_compile_definitions(fotufilm_ffi PRIVATE
    FOTUFILM_STOCK_COUNT=${FOTUFILM_STOCK_COUNT})

# Fotufilm mirrors Swift Float semantics: no fast-math reassociation and no
# FMA contraction. Keep the flags in one place for the whole core.
if(MSVC)
    target_compile_options(fotufilm_ffi PRIVATE
        /O2
        /fp:precise
        /utf-8)
else()
    target_compile_options(fotufilm_ffi PRIVATE
        -O3
        -fno-fast-math
        -ffp-contract=off
        -fvisibility=hidden)
endif()

# Windows produces fotufilm_ffi.dll (DllImport "fotufilm_ffi"); the other
# platforms keep the standard lib prefix.
if(WIN32)
    set_target_properties(fotufilm_ffi PROPERTIES
        OUTPUT_NAME fotufilm_ffi
        PREFIX "")
else()
    set_target_properties(fotufilm_ffi PROPERTIES
        OUTPUT_NAME fotufilm_ffi
        PREFIX "lib")

    # Android 15/16 devices use 16 KB pages; the packaged .so must declare the
    # same segment alignment (upstream builds with the identical flag).
    target_link_options(fotufilm_ffi PRIVATE
        -Wl,-z,max-page-size=16384)
endif()