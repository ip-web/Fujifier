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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Linq;

namespace Fujify.ViewModels
{
    /// <summary>
    /// The mobile bottom-rail tab vocabulary. These strings are also the
    /// CommandParameter values in PhotoEditorView.axaml, so the view binds them
    /// through {x:Static vm:EditorMobileTabs.X} instead of raw literals.
    /// </summary>
    public static class EditorMobileTabs
    {
        public const string Film = "Film";
        public const string Crop = "Crop";
        public const string Light = "Light";
        public const string Color = "Color";
        public const string Effects = "Effects";
        public const string Detail = "Detail";
        public const string Grading = "Grading";
        public const string Optics = "Optics";
        public const string Mask = "Mask";
        public const string Heal = "Heal";

        /// <summary>Every tab, in bottom-rail order.</summary>
        public static readonly IReadOnlyList<string> All =
        [
            Film, Crop, Light, Color, Effects, Detail, Grading, Optics, Mask, Heal
        ];

        /// <summary>
        /// Which editor modes show each tab. Film recipe mode hides Effects and
        /// Detail: their only recipe content is the Recipe Tone panel, which is
        /// hosted once on Light. Grading and Optics stay in recipe mode because
        /// selecting them switches the editor to Full Editor (their controls are
        /// full-editor only).
        /// </summary>
        public static readonly IReadOnlyList<EditorMobileTabDescriptor> Descriptors =
        [
            new EditorMobileTabDescriptor(Film, FilmRecipe: true, FullEditor: true),
            new EditorMobileTabDescriptor(Crop, FilmRecipe: true, FullEditor: true, IsToolTab: true),
            new EditorMobileTabDescriptor(Light, FilmRecipe: true, FullEditor: true),
            new EditorMobileTabDescriptor(Color, FilmRecipe: true, FullEditor: true),
            new EditorMobileTabDescriptor(Effects, FilmRecipe: false, FullEditor: true),
            new EditorMobileTabDescriptor(Detail, FilmRecipe: false, FullEditor: true),
            new EditorMobileTabDescriptor(Grading, FilmRecipe: true, FullEditor: true, OpensFullEditorFromRecipe: true),
            new EditorMobileTabDescriptor(Optics, FilmRecipe: true, FullEditor: true, OpensFullEditorFromRecipe: true),
            new EditorMobileTabDescriptor(Mask, FilmRecipe: true, FullEditor: true, IsToolTab: true),
            new EditorMobileTabDescriptor(Heal, FilmRecipe: true, FullEditor: true, IsToolTab: true)
        ];

        public static EditorMobileTabDescriptor? Find(string? tab) =>
            string.IsNullOrEmpty(tab)
                ? null
                : Descriptors.FirstOrDefault(
                    d => string.Equals(d.Key, tab, StringComparison.Ordinal));

        public static bool IsAvailable(string? tab, EditorWorkMode mode) =>
            Find(tab)?.IsAvailableIn(mode) == true;

        public static IReadOnlyList<string> ForMode(EditorWorkMode mode) =>
            Descriptors.Where(d => d.IsAvailableIn(mode)).Select(d => d.Key).ToList();
    }

    /// <summary>One mobile tab and the editor modes that expose it.</summary>
    public sealed record EditorMobileTabDescriptor(
        string Key,
        bool FilmRecipe,
        bool FullEditor,
        bool IsToolTab = false,
        bool OpensFullEditorFromRecipe = false)
    {
        public bool IsAvailableIn(EditorWorkMode mode) =>
            mode == EditorWorkMode.FilmRecipe ? FilmRecipe : FullEditor;
    }

    /// <summary>Tool-strip CommandParameters, shared by the desktop strip and the mobile rail.</summary>
    public static class EditorToolKeys
    {
        public const string Edit = "Edit";
        public const string Crop = "Crop";
        public const string Heal = "Heal";
        public const string RedEye = "RedEye";
        public const string Mask = "Mask";
    }

    /// <summary>Mode-switcher CommandParameters for SetEditorModeCommand.</summary>
    public static class EditorModeKeys
    {
        public const string FilmRecipe = nameof(EditorWorkMode.FilmRecipe);
        public const string FullEditor = nameof(EditorWorkMode.FullEditor);
    }

    /// <summary>Panel keys that are not accordion sections (their expansion is shared).</summary>
    public static class EditorPanelKeys
    {
        public const string SavedRecipes = "SavedRecipes";
        public const string SavedPresets = "SavedPresets";
    }

    /// <summary>Which accordion group a section belongs to.</summary>
    public enum EditorAccordionGroup
    {
        None,
        FullEditor,
        Recipe
    }

    /// <summary>
    /// One inspector panel and where it is hosted. Film-recipe hosting is a
    /// single tab by type so the recipe mode cannot show the same panel on two
    /// tabs; full-editor hosting is a list because two tabs deliberately share
    /// a panel today (ColorEffects on Color and Effects).
    /// </summary>
    public sealed record EditorSectionDescriptor(
        string Key,
        bool FilmRecipe,
        bool FullEditor,
        string? FilmRecipeMobileTab,
        IReadOnlyList<string> FullEditorMobileTabs,
        EditorAccordionGroup Accordion = EditorAccordionGroup.None,
        bool StartsExpanded = false)
    {
        public bool Supports(EditorWorkMode mode) =>
            mode == EditorWorkMode.FilmRecipe ? FilmRecipe : FullEditor;

        public bool HostsMobileTab(string? tab, EditorWorkMode mode)
        {
            if (string.IsNullOrEmpty(tab)) return false;
            if (mode == EditorWorkMode.FilmRecipe)
            {
                return FilmRecipeMobileTab != null &&
                       string.Equals(FilmRecipeMobileTab, tab, StringComparison.Ordinal);
            }
            for (int i = 0; i < FullEditorMobileTabs.Count; i++)
            {
                if (string.Equals(FullEditorMobileTabs[i], tab, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        public IReadOnlyList<string> MobileTabsFor(EditorWorkMode mode) =>
            mode == EditorWorkMode.FilmRecipe
                ? (FilmRecipeMobileTab == null ? Array.Empty<string>() : new[] { FilmRecipeMobileTab })
                : FullEditorMobileTabs;
    }

    /// <summary>
    /// The single section registry: every inspector panel, the editor modes
    /// that show it and the mobile tab(s) that host it. The sections
    /// controller computes its visibility properties from this table and the
    /// tests walk it to prove every setting stays reachable.
    /// </summary>
    public static class EditorSectionRegistry
    {
        // XAML-addressable aliases. PhotoEditorViewModel.SectionKeys stays the
        // vocabulary; these flat constants let AXAML CommandParameters use
        // {x:Static vm:EditorSectionRegistry.Tone} (a nested type is not
        // addressable from XAML markup).
        public const string FilmSimulation = PhotoEditorViewModel.SectionKeys.FilmSimulation;
        public const string RecipeWhiteBalance = PhotoEditorViewModel.SectionKeys.RecipeWhiteBalance;
        public const string RecipeToneEffects = PhotoEditorViewModel.SectionKeys.RecipeToneEffects;
        public const string WhiteBalance = PhotoEditorViewModel.SectionKeys.WhiteBalance;
        public const string Tone = PhotoEditorViewModel.SectionKeys.Tone;
        public const string ColorEffects = PhotoEditorViewModel.SectionKeys.ColorEffects;
        public const string ToneCurve = PhotoEditorViewModel.SectionKeys.ToneCurve;
        public const string HslMixer = PhotoEditorViewModel.SectionKeys.HslMixer;
        public const string PointColor = PhotoEditorViewModel.SectionKeys.PointColor;
        public const string ColorGrading = PhotoEditorViewModel.SectionKeys.ColorGrading;
        public const string Calibration = PhotoEditorViewModel.SectionKeys.Calibration;
        public const string Detail = PhotoEditorViewModel.SectionKeys.Detail;
        public const string CropQuick = PhotoEditorViewModel.SectionKeys.CropQuick;
        public const string LensCorrection = PhotoEditorViewModel.SectionKeys.LensCorrection;
        public const string Transform = PhotoEditorViewModel.SectionKeys.Transform;
        public const string SavedRecipes = EditorPanelKeys.SavedRecipes;
        public const string SavedPresets = EditorPanelKeys.SavedPresets;

        public static readonly IReadOnlyList<EditorSectionDescriptor> All =
        [
            // Shared panels.
            new(FilmSimulation, FilmRecipe: true, FullEditor: true,
                FilmRecipeMobileTab: EditorMobileTabs.Film,
                FullEditorMobileTabs: [EditorMobileTabs.Film],
                Accordion: EditorAccordionGroup.FullEditor, StartsExpanded: true),
            new(SavedRecipes, FilmRecipe: true, FullEditor: false,
                FilmRecipeMobileTab: EditorMobileTabs.Film,
                FullEditorMobileTabs: []),
            new(SavedPresets, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Film]),

            // Film recipe panels.
            new(RecipeWhiteBalance, FilmRecipe: true, FullEditor: false,
                FilmRecipeMobileTab: EditorMobileTabs.Color,
                FullEditorMobileTabs: [],
                Accordion: EditorAccordionGroup.Recipe, StartsExpanded: true),
            new(RecipeToneEffects, FilmRecipe: true, FullEditor: false,
                FilmRecipeMobileTab: EditorMobileTabs.Light,
                FullEditorMobileTabs: [],
                Accordion: EditorAccordionGroup.Recipe, StartsExpanded: true),

            // Full editor panels.
            new(WhiteBalance, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Color],
                Accordion: EditorAccordionGroup.FullEditor, StartsExpanded: true),
            new(Tone, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Light],
                Accordion: EditorAccordionGroup.FullEditor, StartsExpanded: true),
            new(ToneCurve, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Light],
                Accordion: EditorAccordionGroup.FullEditor),
            new(ColorEffects, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Color, EditorMobileTabs.Effects],
                Accordion: EditorAccordionGroup.FullEditor, StartsExpanded: true),
            new(HslMixer, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Color],
                Accordion: EditorAccordionGroup.FullEditor),
            new(PointColor, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Color],
                Accordion: EditorAccordionGroup.FullEditor),
            new(ColorGrading, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Grading],
                Accordion: EditorAccordionGroup.FullEditor),
            new(Calibration, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Grading],
                Accordion: EditorAccordionGroup.FullEditor),
            new(Detail, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Detail],
                Accordion: EditorAccordionGroup.FullEditor),
            new(CropQuick, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [],
                Accordion: EditorAccordionGroup.FullEditor),
            new(LensCorrection, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Optics],
                Accordion: EditorAccordionGroup.FullEditor),
            new(Transform, FilmRecipe: false, FullEditor: true,
                FilmRecipeMobileTab: null,
                FullEditorMobileTabs: [EditorMobileTabs.Optics],
                Accordion: EditorAccordionGroup.FullEditor)
        ];

        public static EditorSectionDescriptor? Find(string? key) =>
            string.IsNullOrEmpty(key)
                ? null
                : All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

        /// <summary>
        /// Whether a section is rendered for the current mode and layout.
        /// Desktop shows every section of the active mode; mobile shows a
        /// section only on the tab(s) the registry hosts it.
        /// </summary>
        public static bool IsSectionVisible(
            string key, EditorWorkMode mode, bool isMobile, string? activeTab)
        {
            EditorSectionDescriptor? descriptor = Find(key);
            if (descriptor == null || !descriptor.Supports(mode)) return false;
            return !isMobile || descriptor.HostsMobileTab(activeTab, mode);
        }

        public static IReadOnlyList<string> SectionsFor(EditorWorkMode mode, string tab) =>
            All.Where(d => d.Supports(mode) && d.HostsMobileTab(tab, mode))
               .Select(d => d.Key)
               .ToList();

        public static IReadOnlyList<string> KeysForMode(EditorWorkMode mode) =>
            All.Where(d => d.Supports(mode)).Select(d => d.Key).ToList();

        /// <summary>How many mobile tabs host the section in the mode.</summary>
        public static int HostCount(string key, EditorWorkMode mode) =>
            Find(key)?.MobileTabsFor(mode).Count ?? 0;
    }
}
