// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2026 Fujifier Project / Isidore Paulin
//
// C-ABI stub over the vendored Spektrafilm spectral engine. The engine core
// (spectral_*.cpp) is compiled into this library so the link is proven, but no
// generation entry point is exported yet. Nothing in this translation unit may
// throw across the ABI; the two symbols are constant accessors.

#include <cstdint>

#ifndef SPEKTRAFILM_FILM_COUNT
#define SPEKTRAFILM_FILM_COUNT 0
#endif

#if defined(_WIN32)
#define SPEKTRA_EXPORT __declspec(dllexport)
#elif defined(__GNUC__) || defined(__clang__)
#define SPEKTRA_EXPORT __attribute__((visibility("default")))
#else
#define SPEKTRA_EXPORT
#endif

namespace {
constexpr std::int32_t kAbiVersion = 1;
}

extern "C" {

SPEKTRA_EXPORT std::int32_t spektra_abi_version() { return kAbiVersion; }

SPEKTRA_EXPORT std::int32_t spektra_film_count() { return SPEKTRAFILM_FILM_COUNT; }

}  // extern "C"