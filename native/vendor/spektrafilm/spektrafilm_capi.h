// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2026 Fujifier Project / Isidore Paulin
//
// Minimal C-ABI surface over the vendored Spektrafilm spectral engine. This
// foundation exposes only build identity: the ABI revision and the number of
// spectral film profiles shipped in assets/model/. Generation (film/print LUTs
// and the spatial graph) is a later step and is not declared here.

#ifndef SPEKTRAFILM_CAPI_H
#define SPEKTRAFILM_CAPI_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

// Monotonic revision of this C-ABI. Bumped when the exported surface changes.
int32_t spektra_abi_version(void);

// Number of spectral film profiles vendored under assets/model/ (shared basis
// grid excluded). Baked in at build time from the shipped model files.
int32_t spektra_film_count(void);

#ifdef __cplusplus
}
#endif

#endif  // SPEKTRAFILM_CAPI_H