// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2026 Fujifier Project / Isidore Paulin
//
// C-ABI surface over the vendored Spektrafilm spectral engine. The engine core
// (spectral_*.cpp) generates the film and print LUTs and the spatial graph; this
// header mirrors the upstream JNI entry point (spectral_jni.cpp) with C types.
// Nothing here throws across the boundary: every entry point returns a code.

#ifndef SPEKTRAFILM_CAPI_H
#define SPEKTRAFILM_CAPI_H

#include <stdint.h>

#if defined(_WIN32)
#define SPEKTRA_EXPORT __declspec(dllexport)
#elif defined(__GNUC__) || defined(__clang__)
#define SPEKTRA_EXPORT __attribute__((visibility("default")))
#else
#define SPEKTRA_EXPORT
#endif

#ifdef __cplusplus
extern "C" {
#endif

// Result codes for spektra_generate().
#define SPEKTRA_OK 0
#define SPEKTRA_ERR_INVALID_ARGUMENT 1
#define SPEKTRA_ERR_BUFFER_TOO_SMALL 2
#define SPEKTRA_ERR_TOPOLOGY 3
#define SPEKTRA_ERR_ENGINE 4
#define SPEKTRA_ERR_INTERNAL 5

// Fixed option-array lengths (see SpectralFilmTuning.kt upstream).
#define SPEKTRA_FILM_OPTION_COUNT 25
#define SPEKTRA_PRINT_OPTION_COUNT 15
#define SPEKTRA_SCAN_OPTION_COUNT 11

// One caller-provided output table. Layout is RGBA float32 with size^3 texels
// (size = 65): alpha is 1 and RGB is the linear ProPhoto value in [0, 1].
//
// Query mode: pass data == NULL (capacity is then ignored) to learn size_out
// without copying. data != NULL copies size_out floats when capacity is large
// enough; size_out is always filled with the required float count.
typedef struct SpektraTable {
    float* data;
    int64_t capacity;
    int64_t size_out;
} SpektraTable;

// Monotonic revision of this C-ABI. Bumped when the exported surface changes.
SPEKTRA_EXPORT int32_t spektra_abi_version(void);

// Number of spectral film/print profiles vendored under assets/model/ (the
// shared basis grid excluded). Baked in at build time from the shipped models.
SPEKTRA_EXPORT int32_t spektra_film_count(void);

// Generates the film and print LUTs (and, with build_graph, the seven spatial
// tables). Model payloads are the uncompressed .spkm byte streams; passing NULL
// data is allowed when the matching key equals the previously loaded key.
//
// tables/table_capacity name the output slots; table_count_out always receives
// the required slot count (2, or 9 with build_graph). Returns SPEKTRA_OK,
// SPEKTRA_ERR_BUFFER_TOO_SMALL when a caller buffer is too small (size_out is
// filled so the caller can retry), or another SPEKTRA_ERR_* code.
SPEKTRA_EXPORT int32_t spektra_generate(
    const char* shared_key,
    const char* film_key,
    const uint8_t* shared_data, int64_t shared_length,
    const uint8_t* film_data, int64_t film_length,
    const char* paper_name,
    const uint8_t* paper_data, int64_t paper_length,
    int32_t positive, int32_t direct_scan, int32_t build_film, int32_t build_print,
    const float* film_options,
    const float* print_options,
    int32_t film_dye_order,
    int32_t paper_dye_order,
    const float* scan_options,
    int32_t build_graph, int32_t needs_glare, int32_t needs_grain,
    SpektraTable* tables, int32_t table_capacity, int32_t* table_count_out);

#ifdef __cplusplus
}
#endif

#endif  // SPEKTRAFILM_CAPI_H
