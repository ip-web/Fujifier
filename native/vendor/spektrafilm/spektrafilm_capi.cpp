// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2026 Fujifier Project / Isidore Paulin
//
// C-ABI entry point over the vendored Spektrafilm spectral engine. This mirrors
// the upstream JNI bridge (spectral_jni.cpp, vendored for reference only) with C
// types: model payloads as (bytes, length), keys/names as UTF-8 strings, option
// arrays as float pointers, and caller-provided output tables. No exception may
// cross the boundary; every failure is a result code and the model cache is
// invalidated exactly like the JNI bridge does.

#include "spektrafilm_capi.h"

#include "spectral_generator.h"
#include "spectral_graph.h"

#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstring>
#include <memory>
#include <mutex>
#include <stdexcept>
#include <string>
#include <vector>

#ifndef SPEKTRAFILM_FILM_COUNT
#define SPEKTRAFILM_FILM_COUNT 0
#endif


namespace {

using namespace spektrafilm;
using FilmOptions = std::array<float, SPEKTRA_FILM_OPTION_COUNT>;
using PrintOptions = std::array<float, SPEKTRA_PRINT_OPTION_COUNT>;
using ScanOptions = std::array<float, SPEKTRA_SCAN_OPTION_COUNT>;

// Defaults of the upstream stock tuning (SpectralFilmTuning.kt DEFAULT with the
// stock DIR matrix), kept here only for the density-wire fast path.
constexpr FilmOptions kStockFilmOptions{0, 1, 1, 1, 1, 1, 1, 0, 0, 1, 0, 0, 0, 1, 6};

constexpr std::int32_t kAbiVersion = 2;
constexpr int kLutSize = 65;
constexpr std::int64_t kMaxModelBytes = 64 * 1024 * 1024;

struct TopologyError : std::runtime_error {
    using std::runtime_error::runtime_error;
};

struct RuntimeModel {
    std::string sharedKey, filmKey;
    DataSet shared, filmData;
    std::unique_ptr<Filming> film;
    FilmOptions filmOptions = kStockFilmOptions;
    DensityWire wire{};
};

RuntimeModel model;
std::mutex modelMutex;

std::string key(const char* value) {
    if (!value) throw std::invalid_argument("Missing spectral model key");
    return std::string(value);
}

DataSet data(const std::uint8_t* bytes, std::int64_t length) {
    if (!bytes || length <= 0 || length > kMaxModelBytes)
        throw std::invalid_argument("Invalid spectral model byte count");
    return readDataSet(bytes, static_cast<std::size_t>(length));
}

template <std::size_t N>
std::array<float, N> options(const float* values) {
    if (!values) throw std::invalid_argument("Invalid Spektrafilm option count");
    std::array<float, N> result{};
    std::memcpy(result.data(), values, sizeof(result));
    if (!std::all_of(result.begin(), result.end(), [](float v) { return std::isfinite(v); }))
        throw std::invalid_argument("Invalid Spektrafilm options");
    return result;
}

void configureFilm(const FilmOptions& values, bool directScan) {
    const bool rebuild = !model.film ||
        !std::equal(values.begin() + 6, values.begin() + 15, model.filmOptions.begin() + 6);
    if (rebuild) {
        const SpectralOptics optics{values[6] != 0, values[7] != 0, values[8], values[9] != 0,
            values[10] != 0, values[11] != 0, {values[12], values[13], values[14]}};
        model.film = std::make_unique<Filming>(model.shared, model.filmData, optics);
    }
    if (rebuild || !std::equal(values.begin() + 1, values.begin() + 6, model.filmOptions.begin() + 1) ||
        !std::equal(values.begin() + 15, values.end(), model.filmOptions.begin() + 15)) {
        FilmDevelopment development{values[1], values[2] != 0, values[3], values[4], values[5], values[15] != 0};
        std::copy(values.begin() + 16, values.end(), development.dirCoefficients.begin());
        model.film->configureDevelopment(development);
    }

    model.film->setScanExposureMultiplier(1);
    if (!directScan) {
        // The stock wire preserves cached stock LUTs. Tuned development and
        // exposure can reach the whole emulsion curve, including its plateau.
        model.wire = values == kStockFilmOptions ? measureDensityWire(*model.film) :
            DensityWire{{-0.2, -0.2, -0.2}, model.film->densityMax()};
    }
    model.filmOptions = values;
}

PrintControls printControls(const PrintOptions& values) {
    return {values[0], values[1], values[2] != 0,
        values[3], values[4], values[5], values[6], values[7], values[8], values[9], values[10],
        {values[11], values[12], values[13]}, values[14]};
}

OutputGamutAlgorithm outputAlgorithm(float value) {
    if (value < 0 || value > 5 || value != std::floor(value))
        throw std::invalid_argument("Invalid Spektrafilm output gamut algorithm");
    return static_cast<OutputGamutAlgorithm>(static_cast<int>(value));
}

int32_t Generate(
    const char* sharedKeyValue, const char* filmKeyValue,
    const std::uint8_t* sharedData, std::int64_t sharedLength,
    const std::uint8_t* filmData, std::int64_t filmLength,
    const char* paperNameValue,
    const std::uint8_t* paperData, std::int64_t paperLength,
    bool positive, bool directScan, bool buildFilm, bool buildPrint,
    const float* filmOptions, const float* printOptions,
    int filmDyeOrder, int paperDyeOrder, const float* scanOptions,
    bool buildGraph, bool needsGlare, bool needsGrain,
    SpektraTable* tables, std::int32_t tableCapacity, std::int32_t* tableCountOut) {
    std::lock_guard<std::mutex> lock(modelMutex);
    if (!tableCountOut) return SPEKTRA_ERR_INVALID_ARGUMENT;
    try {
        const std::string sharedKey = key(sharedKeyValue);
        const std::string filmKey = key(filmKeyValue);
        const std::string paperName = paperNameValue ? std::string(paperNameValue) : std::string();
        const auto filmValues = options<SPEKTRA_FILM_OPTION_COUNT>(filmOptions);
        if (model.sharedKey != sharedKey) {
            model = RuntimeModel{};
            model.shared = data(sharedData, sharedLength);
            model.sharedKey = sharedKey;
        }
        if (model.filmKey != filmKey) {
            model.film.reset();
            model.filmData.clear();
            model.filmKey.clear();
            model.filmData = data(filmData, filmLength);
            model.filmKey = filmKey;
        }
        configureFilm(filmValues, directScan);
        if (model.film->positive() != positive || (positive && !directScan) || (directScan && buildPrint))
            throw TopologyError("Spectral model topology mismatch");
        const auto scanValues = options<SPEKTRA_SCAN_OPTION_COUNT>(scanOptions);
        const ScanControls scanControls{scanValues[0] != 0, scanValues[1], scanValues[2] != 0, scanValues[3]};
        const OutputGamut gamut(outputAlgorithm(scanValues[4]), {scanValues[5], scanValues[6], scanValues[7]});
        std::unique_ptr<Printing> printing;
        std::unique_ptr<Scanner> scanner;
        if (directScan) {
            scanner = std::make_unique<Scanner>(model.shared, model.filmData, gamut, filmDyeOrder);
            const auto correction = positiveScanCorrection(*scanner, *model.film, model.filmData, scanControls);
            scanner->configureBlackWhite(correction);
            model.film->setScanExposureMultiplier(correction.exposure);
        } else if (buildPrint || buildGraph) {
            const DataSet paper = data(paperData, paperLength);
            const auto controls = printControls(options<SPEKTRA_PRINT_OPTION_COUNT>(printOptions));
            printing = std::make_unique<Printing>(model.shared, model.filmData, paper, paperName,
                model.film->midgrayDensity(), model.film->midgrayDensity(controls.compensationEv), controls, filmDyeOrder);
            scanner = std::make_unique<Scanner>(model.shared, paper, gamut, paperDyeOrder);
            const auto correction = printScanCorrection(*scanner, *printing, *model.film, paper, scanControls,
                {scanValues[8], scanValues[9], scanValues[10]});
            scanner->configureBlackWhite(correction);
            printing->setScanExposureCorrection(correction.exposure);
        }

        std::array<std::vector<float>, 9> stageTables;
        if (buildFilm) {
            stageTables[0] = generateFilmLut(*model.film, model.wire, directScan ? scanner.get() : nullptr,
                kLutSize, filmValues[0]);
        }
        if (buildPrint) {
            stageTables[1] = generatePrintLut(*printing, *scanner, model.wire, kLutSize);
        }
        if (buildGraph) {
            auto graph = buildSpectralGraph(*model.film, model.filmData, printing.get(), *scanner, needsGlare, needsGrain);
            std::move(graph.begin(), graph.end(), stageTables.begin() + 2);
        }

        const std::int32_t tableCount = buildGraph ? 9 : 2;
        *tableCountOut = tableCount;

        // Query mode: no destination array at all.
        if (!tables || tableCapacity <= 0) return SPEKTRA_OK;

        bool overflow = tableCapacity < tableCount;
        const std::int32_t copyCount = std::min<std::int32_t>(tableCapacity, tableCount);
        for (std::int32_t i = 0; i < copyCount; ++i) {
            const auto& values = stageTables[i];
            SpektraTable& table = tables[i];
            table.size_out = static_cast<std::int64_t>(values.size());
            if (!table.data) continue;
            if (table.capacity < table.size_out || overflow) {
                overflow = true;
                continue;
            }
            if (!values.empty()) std::memcpy(table.data, values.data(), values.size() * sizeof(float));
        }
        return overflow ? SPEKTRA_ERR_BUFFER_TOO_SMALL : SPEKTRA_OK;
    } catch (const TopologyError&) {
        model = RuntimeModel{};
        return SPEKTRA_ERR_TOPOLOGY;
    } catch (const std::invalid_argument&) {
        model = RuntimeModel{};
        return SPEKTRA_ERR_INVALID_ARGUMENT;
    } catch (const std::exception&) {
        model = RuntimeModel{};
        return SPEKTRA_ERR_ENGINE;
    } catch (...) {
        model = RuntimeModel{};
        return SPEKTRA_ERR_INTERNAL;
    }
}

}  // namespace

extern "C" {

SPEKTRA_EXPORT std::int32_t spektra_abi_version() { return kAbiVersion; }

SPEKTRA_EXPORT std::int32_t spektra_film_count() { return SPEKTRAFILM_FILM_COUNT; }

SPEKTRA_EXPORT std::int32_t spektra_generate(
    const char* shared_key, const char* film_key,
    const std::uint8_t* shared_data, std::int64_t shared_length,
    const std::uint8_t* film_data, std::int64_t film_length,
    const char* paper_name,
    const std::uint8_t* paper_data, std::int64_t paper_length,
    std::int32_t positive, std::int32_t direct_scan, std::int32_t build_film, std::int32_t build_print,
    const float* film_options, const float* print_options,
    std::int32_t film_dye_order, std::int32_t paper_dye_order,
    const float* scan_options,
    std::int32_t build_graph, std::int32_t needs_glare, std::int32_t needs_grain,
    SpektraTable* tables, std::int32_t table_capacity, std::int32_t* table_count_out) {
    return Generate(
        shared_key, film_key,
        shared_data, shared_length,
        film_data, film_length,
        paper_name,
        paper_data, paper_length,
        positive != 0, direct_scan != 0, build_film != 0, build_print != 0,
        film_options, print_options,
        static_cast<int>(film_dye_order), static_cast<int>(paper_dye_order), scan_options,
        build_graph != 0, needs_glare != 0, needs_grain != 0,
        tables, table_capacity, table_count_out);
}

}  // extern "C"
