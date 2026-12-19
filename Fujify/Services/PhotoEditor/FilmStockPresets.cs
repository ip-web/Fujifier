/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System.Collections.Generic;
using Fujify.ViewModels;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Area 2: the built-in film-stock presets, seeded once into the saved
    /// recipes. Each one shapes all three linear-light groups (halation,
    /// diffusion and the white-balance crossover), and its sparse mask
    /// applies only the film section, so a preset layers over the film
    /// simulation, tone and white balance a photo already has instead of
    /// replacing them. The Ids are stable strings, not GUIDs: a later
    /// launch recognises them and never seeds a duplicate.
    /// </summary>
    public static class FilmStockPresets
    {
        public const string NightHalationId = "fujify-film-night-halation";
        public const string SoftPortraitId = "fujify-film-soft-portrait";
        public const string CinemaDiffuseId = "fujify-film-cinema-diffuse";

        public static IReadOnlyList<SavedFilmRecipe> Create() => new[]
        {
            new SavedFilmRecipe
            {
                Id = NightHalationId,
                Name = "Night Halation",
                FilmTag = "FLM",
                SourceFormat = "FujifyPreset",
                GroupName = "Film Stock",
                SparseMask = FilmEffectsOnly(),
                Parameters = new RawEditParameters
                {
                    Film = new FilmEffectsSettings
                    {
                        HalationAmount = 45f,
                        HalationThreshold = 45f,
                        HalationRadius = 65f,
                        HalationTint = 12f,
                        HalationCore = 30f,
                        DiffusionAmount = 20f,
                        DiffusionThreshold = 55f,
                        DiffusionRadius = 50f,
                        DiffusionRolloff = 55f,
                        DiffusionMidLift = 8f,
                        DiffusionReuseHalation = false,
                        WbAmount = 15f,
                        WbShadow = 10f,
                        WbHighlight = -8f
                    }
                }
            },
            new SavedFilmRecipe
            {
                Id = SoftPortraitId,
                Name = "Soft Portrait",
                FilmTag = "FLM",
                SourceFormat = "FujifyPreset",
                GroupName = "Film Stock",
                SparseMask = FilmEffectsOnly(),
                Parameters = new RawEditParameters
                {
                    Film = new FilmEffectsSettings
                    {
                        HalationAmount = 18f,
                        HalationThreshold = 60f,
                        HalationRadius = 40f,
                        HalationTint = 25f,
                        HalationCore = 45f,
                        DiffusionAmount = 40f,
                        DiffusionThreshold = 45f,
                        DiffusionRadius = 45f,
                        DiffusionRolloff = 40f,
                        DiffusionMidLift = 20f,
                        DiffusionReuseHalation = true,
                        WbAmount = 20f,
                        WbShadow = 8f,
                        WbHighlight = 6f
                    }
                }
            },
            new SavedFilmRecipe
            {
                Id = CinemaDiffuseId,
                Name = "Cinema Diffuse",
                FilmTag = "FLM",
                SourceFormat = "FujifyPreset",
                GroupName = "Film Stock",
                SparseMask = FilmEffectsOnly(),
                Parameters = new RawEditParameters
                {
                    Film = new FilmEffectsSettings
                    {
                        HalationAmount = 30f,
                        HalationThreshold = 50f,
                        HalationRadius = 55f,
                        HalationTint = 15f,
                        HalationCore = 40f,
                        DiffusionAmount = 55f,
                        DiffusionThreshold = 50f,
                        DiffusionRadius = 60f,
                        DiffusionRolloff = 60f,
                        DiffusionMidLift = 12f,
                        DiffusionReuseHalation = false,
                        WbAmount = 25f,
                        WbShadow = -12f,
                        WbHighlight = 14f
                    }
                }
            }
        };

        /// <summary>A mask with every group off but the film effects: the
        /// preset writes only <c>Film</c>, never the film simulation, the
        /// LUT, the tone or the white balance.</summary>
        private static CopySettingsMask FilmEffectsOnly()
        {
            var mask = new CopySettingsMask();
            mask.SetAll(false);
            mask.FilmEffects = true;
            return mask;
        }
    }
}
