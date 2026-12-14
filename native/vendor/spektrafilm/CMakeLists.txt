# Builds the vendored Spektrafilm spectral engine plus the Fujify C-ABI shim as
# one FFI library: a .so for the Android head and a .dll for headless tests.
# The engine is an unmodified C++ port shipped by Photon Camera (tree pin
# v1.29.2.3 / 666fb29; Spektrafilm 0.3.4 / 3bb2c2d). See LICENSE.spektrafilm,
# LICENSE.colour-science, assets/license/* and THIRD_PARTY_NOTICES.md.
#
# spectral_jni.cpp is vendored for reference but is not compiled here: it binds
# the Android JNI layer (jni.h / android/log.h), and this library is a plain
# C-ABI surface. The spectral-* engine sources below have no external deps.
cmake_minimum_required(VERSION 3.22.1)
project(spektrafilm_ffi CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

file(GLOB SPEKTRAFILM_CORE_SOURCES CONFIGURE_DEPENDS
    "${CMAKE_CURRENT_SOURCE_DIR}/spectral_*.cpp")
list(FILTER SPEKTRAFILM_CORE_SOURCES EXCLUDE REGEX "spectral_jni\\.cpp$")

# The film profiles are vendored assets, not compiled; the count is baked into
# the C-ABI surface so spektra_film_count() reports what was actually shipped.
# shared.spkm is the shared spectral basis grid, not a selectable film.
file(GLOB SPEKTRAFILM_MODEL_FILES
    "${CMAKE_CURRENT_SOURCE_DIR}/assets/model/*.spkm")
list(FILTER SPEKTRAFILM_MODEL_FILES EXCLUDE REGEX "shared\\.spkm$")
list(LENGTH SPEKTRAFILM_MODEL_FILES SPEKTRAFILM_FILM_COUNT)

add_library(spektrafilm_ffi SHARED
    ${SPEKTRAFILM_CORE_SOURCES}
    "${CMAKE_CURRENT_SOURCE_DIR}/spektrafilm_capi.cpp")

target_include_directories(spektrafilm_ffi PRIVATE
    "${CMAKE_CURRENT_SOURCE_DIR}")

target_compile_definitions(spektrafilm_ffi PRIVATE
    SPEKTRAFILM_FILM_COUNT=${SPEKTRAFILM_FILM_COUNT})

# Spectral curves, CAM16 gamut mapping and model validation require IEEE
# NaN/Inf semantics: no fast-math reassociation and no FMA contraction.
if(MSVC)
    target_compile_options(spektrafilm_ffi PRIVATE
        /O2
        /fp:precise
        /utf-8)
else()
    target_compile_options(spektrafilm_ffi PRIVATE
        -O3
        -fno-fast-math
        -ffp-contract=off
        -fvisibility=hidden)
endif()

# Windows produces spektrafilm_ffi.dll (DllImport "spektrafilm_ffi"); the other
# platforms keep the standard lib prefix.
if(WIN32)
    set_target_properties(spektrafilm_ffi PROPERTIES
        OUTPUT_NAME spektrafilm_ffi
        PREFIX "")
else()
    set_target_properties(spektrafilm_ffi PROPERTIES
        OUTPUT_NAME spektrafilm_ffi
        PREFIX "lib")

    # Android 15/16 devices use 16 KB pages; the packaged .so must declare the
    # same segment alignment (upstream builds with the identical flag).
    target_link_options(spektrafilm_ffi PRIVATE
        -Wl,-z,max-page-size=16384)
endif()