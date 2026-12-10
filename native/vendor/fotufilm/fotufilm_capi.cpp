// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2026 Fujifier Project / Isidore Paulin
//
// C-ABI over the vendored Fotufilm engine core: installs the stock packs, the
// reflectance prior and the film-grain disk provider, lists the catalogue, and
// builds a frame's three 33^3 RGBA tables plus its configuration for the
// renderer. Pure C surface: C strings in, caller-provided float buffers out,
// opaque process-wide install state, and no exception ever crosses the ABI.

#include <cerrno>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <memory>
#include <mutex>
#include <optional>
#include <set>
#include <shared_mutex>
#include <stdexcept>
#include <string>
#include <vector>

#include "core/FilmGrainAsset.h"
#include "core/FilmStockPack.h"
#include "core/FotufilmControls.h"
#include "core/FotufilmFrameBuilder.h"
#include "core/SpectralModel.h"

#ifndef FOTUFILM_STOCK_COUNT
#define FOTUFILM_STOCK_COUNT 0
#endif

#if defined(_WIN32)
#define FF_EXPORT __declspec(dllexport)
#elif defined(__GNUC__) || defined(__clang__)
#define FF_EXPORT __attribute__((visibility("default")))
#else
#define FF_EXPORT
#endif

namespace {

constexpr std::int32_t kAbiVersion = 2;

// ---- Install state ---------------------------------------------------------------------------

std::shared_mutex runtimeMutex;
bool installed = false;

std::mutex grainMutex;
std::string grainDirectory;
std::set<std::string> persistedGrain;

// ---- Interned C strings ----------------------------------------------------------------------
// `ff_stocks` and `ff_catalogue` return pointers owned by the library. std::set nodes never
// move, so a returned c_str stays valid for the process lifetime (bounded by distinct payloads).

std::mutex internMutex;
std::set<std::string> internedStrings;

const char* intern(std::string value) {
    std::lock_guard<std::mutex> lock(internMutex);
    return internedStrings.insert(std::move(value)).first->c_str();
}

// ---- Film grain bank persistence --------------------------------------------------------------

std::string sha256Hex(const std::string& data) {
    static const uint32_t k[64] = {
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2};
    uint32_t h[8] = {0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19};
    auto rotr = [](uint32_t x, int n) { return (x >> n) | (x << (32 - n)); };
    std::vector<uint8_t> message(data.begin(), data.end());
    const uint64_t bitLength = static_cast<uint64_t>(data.size()) * 8;
    message.push_back(0x80);
    while (message.size() % 64 != 56) message.push_back(0);
    for (int i = 7; i >= 0; --i) message.push_back(static_cast<uint8_t>(bitLength >> (i * 8)));
    for (size_t chunk = 0; chunk < message.size(); chunk += 64) {
        uint32_t w[64];
        for (int i = 0; i < 16; ++i) {
            const uint8_t* p = &message[chunk + i * 4];
            w[i] = (uint32_t(p[0]) << 24) | (uint32_t(p[1]) << 16) | (uint32_t(p[2]) << 8) | uint32_t(p[3]);
        }
        for (int i = 16; i < 64; ++i) {
            const uint32_t s0 = rotr(w[i - 15], 7) ^ rotr(w[i - 15], 18) ^ (w[i - 15] >> 3);
            const uint32_t s1 = rotr(w[i - 2], 17) ^ rotr(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint32_t a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
        for (int i = 0; i < 64; ++i) {
            const uint32_t S1 = rotr(e, 6) ^ rotr(e, 11) ^ rotr(e, 25);
            const uint32_t ch = (e & f) ^ (~e & g);
            const uint32_t t1 = hh + S1 + ch + k[i] + w[i];
            const uint32_t S0 = rotr(a, 2) ^ rotr(a, 13) ^ rotr(a, 22);
            const uint32_t maj = (a & b) ^ (a & c) ^ (b & c);
            const uint32_t t2 = S0 + maj;
            hh = g; g = f; f = e; e = d + t1; d = c; c = b; b = a; a = t1 + t2;
        }
        h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += hh;
    }
    char out[65];
    for (int i = 0; i < 8; ++i) std::snprintf(out + i * 8, 9, "%08x", h[i]);
    return std::string(out, 64);
}

std::string grainPath(const std::string& directory, const std::string& identity) {
    return directory + "/" + sha256Hex(identity) + ".ffgrain";
}

std::optional<std::string> readFile(const std::string& path) {
    FILE* file = std::fopen(path.c_str(), "rb");
    if (!file) return std::nullopt;
    std::string data;
    char buffer[1 << 16];
    size_t read;
    while ((read = std::fread(buffer, 1, sizeof buffer, file)) > 0) {
        data.append(buffer, read);
        if (data.size() > fotufilm::FilmGrainAsset::maximumByteCount) {
            std::fclose(file);
            return std::nullopt;
        }
    }
    const bool failed = std::ferror(file) != 0;
    std::fclose(file);
    if (failed) return std::nullopt;
    return data;
}

bool writeFileAtomically(const std::string& path, const std::string& data) {
    const std::string temporary = path + ".tmp";
    FILE* file = std::fopen(temporary.c_str(), "wb");
    if (!file) return false;
    const bool written = std::fwrite(data.data(), 1, data.size(), file) == data.size();
    const bool flushed = std::fflush(file) == 0;
    const bool closed = std::fclose(file) == 0;
    if (!written || !flushed || !closed || std::rename(temporary.c_str(), path.c_str()) != 0) {
        std::remove(temporary.c_str());
        return false;
    }
    return true;
}

void persistGrain(const fotufilm::FilmEngineInvocation& invocation) {
    const auto& binding = invocation.filmTileBinding;
    if (!binding || binding->usedAsset() || !invocation.filmGrainPopulation) return;
    const std::string identity = invocation.filmGrainPopulation->identity();
    std::string directory;
    {
        std::lock_guard<std::mutex> lock(grainMutex);
        if (grainDirectory.empty() || persistedGrain.count(identity)) return;
        persistedGrain.insert(identity);
        directory = grainDirectory;
    }
    const std::string path = grainPath(directory, identity);
    FILE* existing = std::fopen(path.c_str(), "rb");
    if (existing) {
        std::fclose(existing);
        return;
    }
    try {
        const std::string data = fotufilm::FilmGrainAsset::encode(*binding->grain, identity, binding->tiles().get());
        if (!writeFileAtomically(path, data)) {
            std::lock_guard<std::mutex> lock(grainMutex);
            persistedGrain.erase(identity);
        }
    } catch (...) {
        std::lock_guard<std::mutex> lock(grainMutex);
        persistedGrain.erase(identity);
    }
}

void requireInstalled() {
    if (!installed) throw std::runtime_error("Fotufilm runtime is not installed");
}

}  // namespace

extern "C" {

/// Return codes. Never an exception; every entry point maps failures to one of these.
enum : std::int32_t {
    FF_OK = 0,
    FF_ERR_INVALID_ARGUMENT = 1,
    FF_ERR_NOT_INSTALLED = 2,
    FF_ERR_BUFFER_TOO_SMALL = 3,
    FF_ERR_UNKNOWN_STOCK = 4,
    FF_ERR_ENGINE = 5,
    FF_ERR_INTERNAL = 6,
    FF_ERR_ABI = 7,
};

/// The 33^3 RGBA cubes hold `cube_dimension_out^3 * 4` floats each and the
/// configuration holds `configuration_count_out` floats; both counts are always
/// written, so a FF_ERR_BUFFER_TOO_SMALL result still reports the required sizes.
struct ff_frame_output {
    /// In: the caller's `sizeof(ff_frame_output)`; a mismatch returns FF_ERR_ABI.
    std::uint32_t struct_size;
    /// Out: FF_ABI_VERSION.
    std::uint32_t abi_version;
    /// In: caller buffers. `paper_output` is required only when the frame carries
    /// a paper stage (reported by `has_paper_out`).
    float* exposure;
    float* film_output;
    float* paper_output;
    float* configuration;
    /// In: optional caller buffer for the film grain bank; null skips the copy.
    float* grain_tiles;
    /// Out: key identifying `grain_tiles` for a texture cache; interned, process lifetime.
    const char* grain_tiles_key_out;

    std::uint32_t cube_capacity_floats;
    std::uint32_t cube_dimension_out;
    std::uint32_t configuration_capacity;
    std::uint32_t configuration_count_out;
    std::uint32_t grain_tile_capacity;
    std::uint32_t grain_tile_count_out;

    std::int32_t feature_mask_out;
    std::uint32_t seed_out;
    std::int32_t has_paper_out;
    std::int32_t frame_width_out;
    std::int32_t frame_height_out;
    std::int32_t spatial_support_out;
    std::int32_t spatial_support_sans_halation_out;
    std::int32_t light_support_out;
    std::int32_t halation_support_out;
    std::int32_t halation_radius_0_out;
    std::int32_t halation_radius_1_out;
    std::int32_t halation_radius_2_out;
    std::int32_t metered_out;
    std::int32_t has_metering_out;

    float scene_highlight_stops_out;
    float scene_tone_stop_0_out;
    float scene_tone_stop_1_out;
    float scene_tone_stop_2_out;
    float scene_median_0_out;
    float scene_median_1_out;
    float scene_median_2_out;
};

FF_EXPORT std::int32_t ff_abi_version() { return kAbiVersion; }

FF_EXPORT std::int32_t ff_stock_count() { return FOTUFILM_STOCK_COUNT; }

/// Installs the registry, the reflectance prior and the grain provider. `stock_jsons` holds
/// `count` NUL-terminated UTF-8 pack documents; `reflectance_prior` is the raw RPR1 resource;
/// `grain_cache_dir` may be null to disable the disk bank. Replaces any earlier install.
FF_EXPORT std::int32_t ff_install(const char* const* stock_jsons, std::int32_t count,
                                  const std::uint8_t* reflectance_prior, std::int64_t prior_length,
                                  const char* grain_cache_dir) {
    std::unique_lock<std::shared_mutex> lock(runtimeMutex);
    try {
        installed = false;
        if (!stock_jsons || count < 0 || !reflectance_prior || prior_length <= 0) {
            return FF_ERR_INVALID_ARGUMENT;
        }
        if (!fotufilm::MeasuredReflectanceTable::install(reflectance_prior,
                                                         static_cast<size_t>(prior_length))) {
            return FF_ERR_INVALID_ARGUMENT;
        }
        fotufilm::FilmStockRegistry& registry = fotufilm::FilmStockRegistry::shared();
        registry.clear();
        for (std::int32_t i = 0; i < count; ++i) {
            if (!stock_jsons[i]) return FF_ERR_INVALID_ARGUMENT;
            registry.registerJSON(stock_jsons[i]);
        }
        const std::string directory = grain_cache_dir ? grain_cache_dir : std::string();
        {
            std::lock_guard<std::mutex> grainLock(grainMutex);
            grainDirectory = directory;
            persistedGrain.clear();
        }
        fotufilm::FilmGrainAsset::install([directory](const std::string& identity) -> std::optional<std::string> {
            if (directory.empty()) return std::nullopt;
            return readFile(grainPath(directory, identity));
        });
        installed = true;
        return FF_OK;
    } catch (const std::invalid_argument&) {
        return FF_ERR_INVALID_ARGUMENT;
    } catch (const std::exception&) {
        return FF_ERR_ENGINE;
    } catch (...) {
        return FF_ERR_INTERNAL;
    }
}

/// `[{"id", "name", …}]` for the registered films. The pointer is owned by the library and
/// stays valid for the process lifetime.
FF_EXPORT const char* ff_stocks() {
    std::shared_lock<std::shared_mutex> lock(runtimeMutex);
    try {
        requireInstalled();
        return intern(fotufilm::fotufilmStocksJSON());
    } catch (...) {
        return nullptr;
    }
}

/// The control catalogue for `stock_id` under `document_json` (null string = empty document).
/// Same ownership/lifetime contract as `ff_stocks`; null on error.
FF_EXPORT const char* ff_catalogue(const char* stock_id, const char* document_json) {
    std::shared_lock<std::shared_mutex> lock(runtimeMutex);
    try {
        requireInstalled();
        if (!stock_id) return nullptr;
        const std::string document = document_json ? document_json : std::string();
        return intern(fotufilm::fotufilmCatalogueJSON(stock_id, document));
    } catch (...) {
        return nullptr;
    }
}

/// Builds one frame. `metering_floats` is a linear Rec.2020 RGBA frame of
/// `metering_width * metering_height` pixels (alpha ignored); `scene_metering`, when non-null,
/// holds 7 floats — highlight stops, tone stops (x, y, z), channel medians (x, y, z).
/// Fills the three 33^3 RGBA cubes, the configuration, the frame scalars and, when
/// `output->grain_tiles` is given, the film grain bank.
FF_EXPORT std::int32_t ff_build_frame(const char* stock_id, const char* document_json,
                                      std::int32_t width, std::int32_t height,
                                      std::int64_t frame_index, const float* metering_floats,
                                      std::int32_t metering_width, std::int32_t metering_height,
                                      const float* scene_metering, ff_frame_output* output) {
    std::shared_lock<std::shared_mutex> lock(runtimeMutex);
    try {
        requireInstalled();
        if (!stock_id || !output) return FF_ERR_INVALID_ARGUMENT;
        if (output->struct_size != sizeof(ff_frame_output)) return FF_ERR_ABI;
        if (width <= 0 || height <= 0) return FF_ERR_INVALID_ARGUMENT;
        const std::string stock = stock_id;
        if (!fotufilm::FilmStockRegistry::shared().named(stock)) return FF_ERR_UNKNOWN_STOCK;

        fotufilm::FotufilmFrameBuilder::Request request;
        request.stockID = stock;
        request.options = fotufilm::optionsFromDocument(
            stock, document_json ? std::string(document_json) : std::string("{}"));
        request.width = width;
        request.height = height;
        request.frameIndex = static_cast<std::uint64_t>(frame_index);
        if (scene_metering) {
            request.options.sceneHighlightStops = scene_metering[0];
            request.options.sceneToneStops = fotufilm::Float3(
                scene_metering[1], scene_metering[2], scene_metering[3]);
            request.options.sceneChannelMedians = fotufilm::Float3(
                scene_metering[4], scene_metering[5], scene_metering[6]);
        }

        fotufilm::FotufilmFrameBuilder builder(request);
        if (metering_floats) {
            if (metering_width <= 0 || metering_height <= 0) return FF_ERR_INVALID_ARGUMENT;
            if (builder.wantsSceneMetering() || builder.wantsFlareMean()) {
                builder.meter(metering_floats, metering_width, metering_height);
            }
        } else if (builder.wantsFlareMean()) {
            builder.measureFlareOnDevice();
        }
        const fotufilm::FotufilmFrame frame = builder.frame();
        persistGrain(builder.invocation());

        const size_t cubeFloats = static_cast<size_t>(frame.exposure.dimension()) *
                                  frame.exposure.dimension() * frame.exposure.dimension() * 4;
        output->abi_version = static_cast<std::uint32_t>(kAbiVersion);
        output->cube_dimension_out = static_cast<std::uint32_t>(frame.exposure.dimension());
        output->configuration_count_out = static_cast<std::uint32_t>(frame.configuration.size());
        output->grain_tile_count_out =
            frame.filmTiles ? static_cast<std::uint32_t>(frame.filmTiles->size()) : 0u;
        output->has_paper_out = frame.paperOutput ? 1 : 0;

        const bool cubesFit =
            output->exposure && output->film_output &&
            (!frame.paperOutput || output->paper_output) &&
            output->cube_capacity_floats >= cubeFloats;
        const bool configurationFits =
            output->configuration &&
            output->configuration_capacity >= frame.configuration.size();
        const bool grainFits =
            !frame.filmTiles || !output->grain_tiles ||
            output->grain_tile_capacity >= frame.filmTiles->size();
        if (!cubesFit || !configurationFits || !grainFits) return FF_ERR_BUFFER_TOO_SMALL;

        std::memcpy(output->exposure, frame.exposure.data(), cubeFloats * sizeof(float));
        std::memcpy(output->film_output, frame.filmOutput.data(), cubeFloats * sizeof(float));
        if (frame.paperOutput) {
            std::memcpy(output->paper_output, frame.paperOutput->data(), cubeFloats * sizeof(float));
        }
        if (!frame.configuration.empty()) {
            std::memcpy(output->configuration, frame.configuration.data(),
                        frame.configuration.size() * sizeof(float));
        }
        output->feature_mask_out = frame.featureMask;
        output->seed_out = frame.seed;
        output->frame_width_out = frame.frameWidth;
        output->frame_height_out = frame.frameHeight;
        output->spatial_support_out = frame.spatialSupport;
        output->spatial_support_sans_halation_out = frame.spatialSupportSansHalation;
        output->light_support_out = frame.lightSupport;
        output->halation_support_out = frame.halationSupport;
        output->halation_radius_0_out = frame.halationPixelRadii[0];
        output->halation_radius_1_out = frame.halationPixelRadii[1];
        output->halation_radius_2_out = frame.halationPixelRadii[2];
        output->metered_out = frame.metered ? 1 : 0;
        output->has_metering_out =
            (frame.sceneHighlightStops && frame.sceneToneStops && frame.sceneChannelMedians) ? 1 : 0;
        if (output->has_metering_out) {
            output->scene_highlight_stops_out = *frame.sceneHighlightStops;
            output->scene_tone_stop_0_out = frame.sceneToneStops->x;
            output->scene_tone_stop_1_out = frame.sceneToneStops->y;
            output->scene_tone_stop_2_out = frame.sceneToneStops->z;
            output->scene_median_0_out = frame.sceneChannelMedians->x;
            output->scene_median_1_out = frame.sceneChannelMedians->y;
            output->scene_median_2_out = frame.sceneChannelMedians->z;
        }
        if (frame.filmTiles && output->grain_tiles) {
            std::memcpy(output->grain_tiles, frame.filmTiles->data(),
                        frame.filmTiles->size() * sizeof(float));
        }
        output->grain_tiles_key_out = frame.filmTiles ? intern(frame.filmTilesKey) : nullptr;
        return FF_OK;
    } catch (const std::invalid_argument&) {
        return FF_ERR_INVALID_ARGUMENT;
    } catch (const std::runtime_error&) {
        return FF_ERR_ENGINE;
    } catch (...) {
        return FF_ERR_INTERNAL;
    }
}

}  // extern "C"