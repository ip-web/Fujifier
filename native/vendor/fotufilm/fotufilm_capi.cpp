// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2026 Fujifier Project / Isidore Paulin
//
// Minimal C-ABI surface over the vendored Fotufilm engine core. This
// foundation step only proves the Android link path; frame installation and
// rendering are deliberately not exposed yet.

#include <cstdint>

#ifndef FOTUFILM_STOCK_COUNT
#define FOTUFILM_STOCK_COUNT 0
#endif

#if defined(__GNUC__) || defined(__clang__)
#define FF_EXPORT __attribute__((visibility("default")))
#else
#define FF_EXPORT
#endif

namespace {

constexpr std::int32_t kAbiVersion = 1;

}

extern "C" {

FF_EXPORT std::int32_t ff_abi_version() { return kAbiVersion; }

FF_EXPORT std::int32_t ff_stock_count() { return FOTUFILM_STOCK_COUNT; }

}