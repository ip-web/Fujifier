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
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Fujify.ViewModels;

namespace Fujify.Services.PhotoEditor
{
    public sealed class LightroomPresetImportResult
    {
        public bool Success => Recipe != null && AppliedKeysCount > 0;
        public SavedFilmRecipe? Recipe { get; init; }
        public int AppliedKeysCount { get; init; }
        public List<string> Warnings { get; } = new();
    }

    /// <summary>
    /// Clean-room interoperability importer for user-supplied Lightroom preset files:
    /// Adobe Camera Raw / Lightroom XMP (<c>.xmp</c>), legacy Lua-table presets (<c>.lrtemplate</c>),
    /// and compressed preset packs (<c>.zip</c>).
    /// Preserves sparse group masks so importing a look only modifies the parameter groups present in the preset.
    /// </summary>
    public static class LightroomPresetImporter
    {
        private const int MaxLrtemplateNestingDepth = 32;

        private static readonly string[] HslBandNames =
        [
            "Red", "Orange", "Yellow", "Green", "Aqua", "Blue", "Purple", "Magenta"
        ];

        public static IReadOnlyList<LightroomPresetImportResult> ImportFromFiles(IEnumerable<string> paths)
        {
            var results = new List<LightroomPresetImportResult>();
            foreach (string path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".zip")
                {
                    results.AddRange(ImportFromZip(path));
                }
                else
                {
                    string fallbackName = Path.GetFileNameWithoutExtension(path);
                    string content = File.ReadAllText(path);
                    results.Add(ImportFromText(content, fallbackName, ext));
                }
            }
            return results;
        }

        public static IReadOnlyList<LightroomPresetImportResult> ImportFromZip(string zipPath)
        {
            var results = new List<LightroomPresetImportResult>();
            try
            {
                using var archive = ZipFile.OpenRead(zipPath);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    string ext = Path.GetExtension(entry.Name).ToLowerInvariant();
                    if (ext != ".xmp" && ext != ".lrtemplate") continue;
                    if (entry.Length > 4 * 1024 * 1024) continue;

                    using var stream = entry.Open();
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    string text = reader.ReadToEnd();
                    string fallbackName = Path.GetFileNameWithoutExtension(entry.Name);
                    string? folderGroup = Path.GetDirectoryName(entry.FullName)?.Replace('\\', '/');
                    var res = ImportFromText(text, fallbackName, ext);
                    if (res.Recipe != null && string.IsNullOrWhiteSpace(res.Recipe.GroupName) && !string.IsNullOrWhiteSpace(folderGroup))
                    {
                        res.Recipe.GroupName = Path.GetFileName(folderGroup);
                    }
                    results.Add(res);
                }
            }
            catch (Exception ex)
            {
                var err = new LightroomPresetImportResult();
                err.Warnings.Add($"Could not open archive '{Path.GetFileName(zipPath)}': {ex.Message}");
                results.Add(err);
            }
            return results;
        }

        public static LightroomPresetImportResult ImportFromText(string? text, string? fallbackName = null, string? extensionHint = null)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return new LightroomPresetImportResult();
            }

            string trimmed = text.TrimStart();
            bool looksLikeXml = string.Equals(extensionHint, ".xmp", StringComparison.OrdinalIgnoreCase) ||
                                trimmed.StartsWith("<", StringComparison.Ordinal);

            var bag = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var warnings = new List<string>();
            string sourceFormat;

            if (looksLikeXml)
            {
                sourceFormat = "XMP";
                if (!TryParseXmpDocument(trimmed, bag, warnings))
                {
                    return CreateFailure(warnings);
                }
            }
            else
            {
                sourceFormat = "LRTEMPLATE";
                if (!TryParseLrTemplateLua(trimmed, bag, warnings))
                {
                    return CreateFailure(warnings);
                }
            }

            return BuildRecipeFromBag(bag, fallbackName, sourceFormat, warnings);
        }

        /// <summary>
        /// Applies a saved recipe (including sparse Lightroom XMP / .lrtemplate presets) onto <paramref name="target"/>,
        /// optionally scaling continuous adjustments by <paramref name="amountPercent"/> (0..200%).
        /// </summary>
        public static RawEditParameters ApplyRecipeWithAmount(
            SavedFilmRecipe recipe,
            RawEditParameters currentTarget,
            float amountPercent,
            float targetAsShotKelvin = 5500f,
            float targetAsShotTint = 0f,
            bool areOfficialLutsInstalled = true)
        {
            RawEditParameters scaledSource = ScaleRecipeParameters(recipe.Parameters, amountPercent);
            RawEditParameters result = currentTarget.Clone();

            if (recipe.SparseMask != null)
            {
                float origExposure = result.ExposureEv;
                DynamicRangeChoice origDr = result.DynamicRange;
                float? origGcDr = result.GreyCardDynamicRange;
                CopySettingsMask.ApplySelectedGroups(
                    scaledSource,
                    result,
                    recipe.SparseMask,
                    targetAsShotKelvin,
                    targetAsShotTint);
                if (recipe.PreservesExposure == true)
                {
                    result.ExposureEv = origExposure;
                    result.DynamicRange = origDr;
                    result.GreyCardDynamicRange = origGcDr;
                }
            }
            else
            {
                result = scaledSource.Clone();
                if (result.WhiteBalance == WhiteBalancePreset.AsShot)
                {
                    result.TemperatureKelvin = targetAsShotKelvin;
                    result.Tint = targetAsShotTint;
                }
                result.LensCropFactor = currentTarget.LensCropFactor;
                result.LensFocalLengthMm = currentTarget.LensFocalLengthMm;
                result.LensAperture = currentTarget.LensAperture;
                result.LensProfileMaker = currentTarget.LensProfileMaker;
                result.LensProfileModel = currentTarget.LensProfileModel;
            }

            if (!areOfficialLutsInstalled && OfficialLutService.OfficialSpecs.Any(s => s.Id == result.FilmProfile))
            {
                result.FilmProfile = FilmProfileId.FLog2Flat;
            }
            return result;
        }

        public static RawEditParameters ScaleRecipeParameters(RawEditParameters source, float amountPercent)
        {
            RawEditParameters scaled = source.Clone();
            float k = Math.Clamp(amountPercent, 0f, 200f) / 100f;
            if (MathF.Abs(k - 1f) < 0.001f) return scaled;

            scaled.ExposureEv = Math.Clamp(scaled.ExposureEv * k, -5f, 5f);
            scaled.Contrast = Math.Clamp(scaled.Contrast * k, -100f, 100f);
            scaled.Highlights = Math.Clamp(scaled.Highlights * k, -100f, 100f);
            scaled.Shadows = Math.Clamp(scaled.Shadows * k, -100f, 100f);
            scaled.Whites = Math.Clamp(scaled.Whites * k, -100f, 100f);
            scaled.Blacks = Math.Clamp(scaled.Blacks * k, -100f, 100f);

            scaled.Saturation = Math.Clamp(scaled.Saturation * k, -100f, 100f);
            scaled.Vibrance = Math.Clamp(scaled.Vibrance * k, -100f, 100f);
            scaled.Clarity = Math.Clamp(scaled.Clarity * k, -100f, 100f);
            scaled.Texture = Math.Clamp(scaled.Texture * k, -100f, 100f);
            scaled.Structure = Math.Clamp(scaled.Structure * k, -100f, 100f);
            scaled.Defringe = Math.Clamp(scaled.Defringe * k, 0f, 100f);
            scaled.Dehaze = Math.Clamp(scaled.Dehaze * k, -100f, 100f);
            scaled.Vignette = Math.Clamp(scaled.Vignette * k, -100f, 100f);
            scaled.LutStrength = Math.Clamp(scaled.LutStrength * Math.Min(k, 1f), 0f, 100f);

            // Area 2: the film effects' three strengths scale as the other
            // strengths do; their shaping fields (threshold, radius, tint,
            // core, rolloff, mid lift and the two crossover tints) do not,
            // as a grain size or a sharpen radius does not.
            scaled.Film.HalationAmount = Math.Clamp(scaled.Film.HalationAmount * k, 0f, 100f);
            scaled.Film.DiffusionAmount = Math.Clamp(scaled.Film.DiffusionAmount * k, 0f, 100f);
            scaled.Film.WbAmount = Math.Clamp(scaled.Film.WbAmount * k, 0f, 100f);

            scaled.GrainAmount = Math.Clamp(scaled.GrainAmount * k, 0f, 100f);
            scaled.Sharpness = Math.Clamp(scaled.Sharpness * k, 0f, 100f);
            scaled.NoiseReduction = Math.Clamp(scaled.NoiseReduction * k, 0f, 100f);

            for (int i = 0; i < 8; i++)
            {
                var b = scaled.ColorMixer.GetBand(i);
                scaled.ColorMixer.SetBand(i, new HslBandAdjustment(
                    Math.Clamp(b.Hue * k, -100f, 100f),
                    Math.Clamp(b.Saturation * k, -100f, 100f),
                    Math.Clamp(b.Luminance * k, -100f, 100f)));
            }

            foreach (var pt in scaled.PointColors)
            {
                pt.HueShift = Math.Clamp(pt.HueShift * k, -100f, 100f);
                pt.SatShift = Math.Clamp(pt.SatShift * k, -100f, 100f);
                pt.LumShift = Math.Clamp(pt.LumShift * k, -100f, 100f);
            }

            scaled.ColorGrading.Shadows = ScaleWheel(scaled.ColorGrading.Shadows, k);
            scaled.ColorGrading.Midtones = ScaleWheel(scaled.ColorGrading.Midtones, k);
            scaled.ColorGrading.Highlights = ScaleWheel(scaled.ColorGrading.Highlights, k);
            scaled.ColorGrading.Global = ScaleWheel(scaled.ColorGrading.Global, k);

            scaled.Calibration.ShadowTint = Math.Clamp(scaled.Calibration.ShadowTint * k, -100f, 100f);
            scaled.Calibration.RedHue = Math.Clamp(scaled.Calibration.RedHue * k, -100f, 100f);
            scaled.Calibration.RedSaturation = Math.Clamp(scaled.Calibration.RedSaturation * k, -100f, 100f);
            scaled.Calibration.GreenHue = Math.Clamp(scaled.Calibration.GreenHue * k, -100f, 100f);
            scaled.Calibration.GreenSaturation = Math.Clamp(scaled.Calibration.GreenSaturation * k, -100f, 100f);
            scaled.Calibration.BlueHue = Math.Clamp(scaled.Calibration.BlueHue * k, -100f, 100f);
            scaled.Calibration.BlueSaturation = Math.Clamp(scaled.Calibration.BlueSaturation * k, -100f, 100f);

            scaled.ParametricCurve.Highlights = Math.Clamp(scaled.ParametricCurve.Highlights * k, -100f, 100f);
            scaled.ParametricCurve.Lights = Math.Clamp(scaled.ParametricCurve.Lights * k, -100f, 100f);
            scaled.ParametricCurve.Darks = Math.Clamp(scaled.ParametricCurve.Darks * k, -100f, 100f);
            scaled.ParametricCurve.Shadows = Math.Clamp(scaled.ParametricCurve.Shadows * k, -100f, 100f);

            scaled.CurveRgb = ScaleCurve(scaled.CurveRgb, k);
            scaled.CurveRed = ScaleCurve(scaled.CurveRed, k);
            scaled.CurveGreen = ScaleCurve(scaled.CurveGreen, k);
            scaled.CurveBlue = ScaleCurve(scaled.CurveBlue, k);

            return scaled;
        }

        private static GradingWheel ScaleWheel(GradingWheel w, float k) =>
            new(w.Hue, Math.Clamp(w.Saturation * k, 0f, 100f), Math.Clamp(w.Luminance * k, -100f, 100f));

        private static List<ToneCurvePoint> ScaleCurve(List<ToneCurvePoint> pts, float k)
        {
            if (pts.Count < 2) return pts;
            var res = new List<ToneCurvePoint>(pts.Count);
            foreach (var p in pts)
            {
                float y = Math.Clamp(p.X + (p.Y - p.X) * k, 0f, 1f);
                res.Add(new ToneCurvePoint(p.X, y));
            }
            return res;
        }

        private static LightroomPresetImportResult CreateFailure(List<string> warnings)
        {
            var r = new LightroomPresetImportResult();
            r.Warnings.AddRange(warnings);
            return r;
        }

        private static bool TryParseXmpDocument(string xmlText, Dictionary<string, object> bag, List<string> warnings)
        {
            try
            {
                var doc = XDocument.Parse(xmlText);
                foreach (var desc in doc.Descendants().Where(e => e.Name.LocalName == "Description"))
                {
                    foreach (var attr in desc.Attributes())
                    {
                        if (attr.IsNamespaceDeclaration) continue;
                        if (attr.Name.NamespaceName.Contains("adobe.com/camera-raw-settings", StringComparison.OrdinalIgnoreCase) ||
                            attr.Name.LocalName is "Name" or "Group")
                        {
                            bag[attr.Name.LocalName] = attr.Value;
                        }
                    }

                    foreach (var elem in desc.Elements())
                    {
                        string local = elem.Name.LocalName;
                        if (!elem.HasElements)
                        {
                            bag[local] = elem.Value;
                            continue;
                        }

                        var seqItems = elem.Descendants()
                            .Where(x => x.Name.LocalName == "li")
                            .Select(x => x.Value.Trim())
                            .Where(v => !string.IsNullOrEmpty(v))
                            .ToList();

                        if (local is "Name" or "Group")
                        {
                            if (seqItems.Count > 0) bag[local] = seqItems[0];
                            continue;
                        }

                        if (local == "Look")
                        {
                            var lookDesc = elem.Descendants().FirstOrDefault(e => e.Name.LocalName == "Description");
                            if (lookDesc != null)
                            {
                                var lookName = lookDesc.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value
                                    ?? lookDesc.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value;
                                if (!string.IsNullOrWhiteSpace(lookName))
                                {
                                    bag["LookName"] = lookName;
                                }
                                var lookAmt = lookDesc.Attributes().FirstOrDefault(a => a.Name.LocalName == "Amount")?.Value;
                                if (!string.IsNullOrWhiteSpace(lookAmt))
                                {
                                    bag["LookAmount"] = lookAmt;
                                }
                                bool hasEmbeddedTable = lookDesc.Attributes().Any(a => a.Name.LocalName.StartsWith("Table_", StringComparison.OrdinalIgnoreCase)) ||
                                                        lookDesc.Elements().Any(e => e.Name.LocalName.StartsWith("Table_", StringComparison.OrdinalIgnoreCase));
                                if (hasEmbeddedTable)
                                {
                                    bag["HasEmbeddedLookLut"] = "true";
                                }
                            }
                            continue;
                        }

                        if (local == "MaskGroupBasedCorrections")
                        {
                            ExtractXmpMasks(elem, bag, warnings);
                            continue;
                        }

                        if (seqItems.Count > 0)
                        {
                            bag[local] = seqItems;
                        }
                    }
                }
                return bag.Count > 0;
            }
            catch (Exception ex)
            {
                warnings.Add($"Invalid XMP XML: {ex.Message}");
                return false;
            }
        }

        private static void ExtractXmpMasks(XElement maskRoot, Dictionary<string, object> bag, List<string> warnings)
        {
            var importedMasks = new List<ImageMask>();
            var corrections = maskRoot.Descendants()
                .Where(e => e.Name.LocalName == "Correction" ||
                            string.Equals(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "What")?.Value, "Correction", StringComparison.OrdinalIgnoreCase));

            foreach (var corr in corrections)
            {
                var adj = new MaskAdjustments
                {
                    ExposureEv = ReadXmpFloat(corr, "LocalExposure2012", 0f),
                    Contrast = ReadXmpFloat(corr, "LocalContrast2012", 0f) * 100f,
                    Highlights = ReadXmpFloat(corr, "LocalHighlights2012", 0f) * 100f,
                    Shadows = ReadXmpFloat(corr, "LocalShadows2012", 0f) * 100f,
                    Whites = ReadXmpFloat(corr, "LocalWhites2012", 0f) * 100f,
                    Blacks = ReadXmpFloat(corr, "LocalBlacks2012", 0f) * 100f,
                    TemperatureShift = ReadXmpFloat(corr, "LocalTemperature", 0f) * 100f,
                    TintShift = ReadXmpFloat(corr, "LocalTint", 0f) * 100f,
                    Saturation = ReadXmpFloat(corr, "LocalSaturation", 0f) * 100f,
                    Clarity = ReadXmpFloat(corr, "LocalClarity2012", 0f) * 100f,
                    Texture = ReadXmpFloat(corr, "LocalTexture", 0f) * 100f,
                    Dehaze = ReadXmpFloat(corr, "LocalDehaze", 0f) * 100f,
                    Sharpness = ReadXmpFloat(corr, "LocalSharpness", 0f) * 100f,
                    NoiseReduction = ReadXmpFloat(corr, "LocalLuminanceNoise", 0f) * 100f
                };

                string? maskName = corr.Attributes().FirstOrDefault(a => a.Name.LocalName == "CorrectionName")?.Value;
                var mask = new ImageMask
                {
                    Name = string.IsNullOrWhiteSpace(maskName) ? "XMP Mask" : maskName,
                    IsEnabled = !string.Equals(
                        corr.Attributes().FirstOrDefault(a => a.Name.LocalName == "CorrectionActive")?.Value,
                        "false",
                        StringComparison.OrdinalIgnoreCase),
                    Adjustments = adj
                };

                foreach (var item in corr.Descendants().Where(e => e.Name.LocalName is "Description" or "li"))
                {
                    string? what = item.Attributes().FirstOrDefault(a => a.Name.LocalName == "What")?.Value;
                    if (string.IsNullOrWhiteSpace(what)) continue;

                    bool flipped = string.Equals(
                        item.Attributes().FirstOrDefault(a => a.Name.LocalName == "MaskInverted")?.Value,
                        "true",
                        StringComparison.OrdinalIgnoreCase);

                    if (what.Contains("Gradient", StringComparison.OrdinalIgnoreCase) && !what.Contains("Circular", StringComparison.OrdinalIgnoreCase))
                    {
                        float zx = ReadXmpFloat(item, "ZeroX", 0.5f);
                        float zy = ReadXmpFloat(item, "ZeroY", 0.6f);
                        float fx = ReadXmpFloat(item, "FullX", 0.5f);
                        float fy = ReadXmpFloat(item, "FullY", 0.0f);
                        mask.Components.Add(new MaskComponent
                        {
                            Type = MaskComponentType.LinearGradient,
                            StartX = fx,
                            StartY = fy,
                            EndX = zx,
                            EndY = zy,
                            IsInverted = flipped
                        });
                    }
                    else if (what.Contains("CircularGradient", StringComparison.OrdinalIgnoreCase))
                    {
                        float l = ReadXmpFloat(item, "Left", 0.25f);
                        float t = ReadXmpFloat(item, "Top", 0.25f);
                        float r = ReadXmpFloat(item, "Right", 0.75f);
                        float b = ReadXmpFloat(item, "Bottom", 0.75f);
                        float feather = ReadXmpFloat(item, "Feather", 50f);
                        mask.Components.Add(new MaskComponent
                        {
                            Type = MaskComponentType.RadialGradient,
                            CenterX = (l + r) * 0.5f,
                            CenterY = (t + b) * 0.5f,
                            RadiusX = Math.Clamp((r - l) * 0.5f, 0.02f, 1f),
                            RadiusY = Math.Clamp((b - t) * 0.5f, 0.02f, 1f),
                            Feather = feather,
                            IsInverted = flipped
                        });
                    }
                    else if (what.Contains("AI", StringComparison.OrdinalIgnoreCase) ||
                             what.Contains("Subject", StringComparison.OrdinalIgnoreCase) ||
                             what.Contains("Sky", StringComparison.OrdinalIgnoreCase) ||
                             what.Contains("Person", StringComparison.OrdinalIgnoreCase) ||
                             what.Contains("Landscape", StringComparison.OrdinalIgnoreCase))
                    {
                        warnings.Add($"Preset contains AI mask ('{what}') which cannot be evaluated automatically.");
                    }
                }

                if (mask.Components.Count > 0)
                {
                    importedMasks.Add(mask);
                }
            }

            if (importedMasks.Count > 0)
            {
                bag["__ImportedMasks"] = importedMasks;
            }
        }

        private static float ReadXmpFloat(XElement el, string name, float fallback)
        {
            var raw = el.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value
                ?? el.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
            return TryParseFloat(raw, out float v) ? v : fallback;
        }

        /// <summary>
        /// Recursive-descent tokenizer &amp; reader for legacy Lightroom Lua table preset files (<c>.lrtemplate</c>).
        /// </summary>
        private static bool TryParseLrTemplateLua(string text, Dictionary<string, object> bag, List<string> warnings)
        {
            try
            {
                int pos = 0;
                int len = text.Length;
                int depth = 0;

                void SkipWs()
                {
                    while (pos < len)
                    {
                        if (char.IsWhiteSpace(text[pos])) { pos++; continue; }
                        if (pos + 1 < len && text[pos] == '-' && text[pos + 1] == '-')
                        {
                            pos += 2;
                            while (pos < len && text[pos] != '\n') pos++;
                            continue;
                        }
                        break;
                    }
                }

                string ReadIdent()
                {
                    int start = pos;
                    while (pos < len && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')) pos++;
                    return text[start..pos];
                }

                string ReadQuotedString()
                {
                    char quote = text[pos++];
                    var sb = new StringBuilder();
                    while (pos < len)
                    {
                        char ch = text[pos++];
                        if (ch == '\\' && pos < len)
                        {
                            char next = text[pos++];
                            sb.Append(next switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => next });
                        }
                        else if (ch == quote)
                        {
                            break;
                        }
                        else
                        {
                            sb.Append(ch);
                        }
                    }
                    return sb.ToString();
                }

                object? ReadValue()
                {
                    SkipWs();
                    if (pos >= len) return null;
                    char c = text[pos];
                    if (c is '"' or '\'') return ReadQuotedString();
                    if (c == '{') return ReadTable();

                    int start = pos;
                    while (pos < len && !char.IsWhiteSpace(text[pos]) && text[pos] is not (',' or '}'))
                    {
                        pos++;
                    }
                    string tok = text[start..pos];
                    if (tok == "true") return true;
                    if (tok == "false") return false;
                    if (tok == "nil") return string.Empty;
                    return tok;
                }

                Dictionary<string, object> ReadTable()
                {
                    if (++depth > MaxLrtemplateNestingDepth)
                    {
                        throw new InvalidDataException(
                            $"Lua table nesting exceeds {MaxLrtemplateNestingDepth} levels.");
                    }

                    try
                    {
                        pos++; // skip '{'
                        var table = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        var listItems = new List<string>();
                        while (pos < len)
                        {
                            SkipWs();
                            if (pos >= len || text[pos] == '}')
                            {
                                if (pos < len) pos++;
                                break;
                            }
                            if (text[pos] == ',') { pos++; continue; }

                            int save = pos;
                            string? key = null;
                            if (text[pos] == '[')
                            {
                                pos++;
                                SkipWs();
                                key = (pos < len && (text[pos] is '"' or '\'')) ? ReadQuotedString() : ReadIdent();
                                SkipWs();
                                if (pos < len && text[pos] == ']') pos++;
                                SkipWs();
                                if (pos < len && text[pos] == '=') pos++;
                                else { pos = save; key = null; }
                            }
                            else if (char.IsLetter(text[pos]) || text[pos] == '_')
                            {
                                string candidate = ReadIdent();
                                SkipWs();
                                if (pos < len && text[pos] == '=')
                                {
                                    pos++;
                                    key = candidate;
                                }
                                else
                                {
                                    pos = save;
                                }
                            }

                            object? val = ReadValue();
                            if (key != null && val != null)
                            {
                                table[key] = val;
                            }
                            else if (val != null)
                            {
                                listItems.Add(val.ToString() ?? string.Empty);
                            }
                        }

                        if (listItems.Count > 0 && table.Count == 0)
                        {
                            table["__array"] = listItems;
                        }
                        return table;
                    }
                    finally
                    {
                        depth--;
                    }
                }

                // Consume optional leading "s =" / "return"
                SkipWs();
                if (pos < len && (char.IsLetter(text[pos]) || text[pos] == '_'))
                {
                    int save = pos;
                    string ident = ReadIdent();
                    SkipWs();
                    if (ident == "return")
                    {
                        // fall through to '{'
                    }
                    else if (pos < len && text[pos] == '=')
                    {
                        pos++;
                    }
                    else
                    {
                        pos = save;
                    }
                }

                SkipWs();
                if (pos >= len || text[pos] != '{')
                {
                    warnings.Add("Could not find Lua table block in .lrtemplate file.");
                    return false;
                }

                var root = ReadTable();
                if (root.TryGetValue("title", out var titleObj)) bag["Name"] = titleObj;
                else if (root.TryGetValue("internalName", out var internalObj)) bag["Name"] = internalObj;

                if (root.TryGetValue("value", out var valueObj) && valueObj is Dictionary<string, object> settings)
                {
                    foreach (var kv in settings)
                    {
                        if (kv.Key == "settings" && kv.Value is Dictionary<string, object> nested)
                        {
                            foreach (var nkv in nested)
                            {
                                bag[nkv.Key] = UnwrapLuaList(nkv.Value);
                            }
                        }
                        else
                        {
                            bag[kv.Key] = UnwrapLuaList(kv.Value);
                        }
                    }
                }
                else
                {
                    foreach (var kv in root)
                    {
                        bag[kv.Key] = UnwrapLuaList(kv.Value);
                    }
                }
                return bag.Count > 0;
            }
            catch (Exception ex)
            {
                warnings.Add($"Invalid .lrtemplate syntax: {ex.Message}");
                return false;
            }
        }

        private static object UnwrapLuaList(object val)
        {
            if (val is Dictionary<string, object> dict && dict.TryGetValue("__array", out var arrObj))
            {
                return arrObj;
            }
            return val;
        }

        private static LightroomPresetImportResult BuildRecipeFromBag(
            Dictionary<string, object> bag,
            string? fallbackName,
            string sourceFormat,
            List<string> warnings)
        {
            var p = new RawEditParameters();
            var mask = new CopySettingsMask();
            mask.SetAll(false);

            int applied = 0;

            string name = GetString(bag, "Name") ?? GetString(bag, "Title") ?? fallbackName ?? "Lightroom Preset";
            string group = GetString(bag, "Group") ?? string.Empty;

            // Process version warning for legacy PV2003/2010
            string? pv = GetString(bag, "ProcessVersion");
            bool isLegacyPv = pv != null && (pv.StartsWith("5", StringComparison.Ordinal) || pv.StartsWith("4", StringComparison.Ordinal) || pv.StartsWith("3", StringComparison.Ordinal));

            // 1. Treatment / Black & White + Film / Creative Profile
            string? treatment = GetString(bag, "Treatment");
            bool? convertGray = GetBool(bag, "ConvertToGrayscale");
            if (string.Equals(treatment, "Black & White", StringComparison.OrdinalIgnoreCase) || convertGray == true)
            {
                p.ConvertToGrayscale = true;
                mask.BlackAndWhiteMix = true;
                applied++;
            }
            else if (string.Equals(treatment, "Color", StringComparison.OrdinalIgnoreCase) || convertGray == false)
            {
                p.ConvertToGrayscale = false;
                mask.BlackAndWhiteMix = true;
                applied++;
            }

            string? profileName = GetString(bag, "LookName") ?? GetString(bag, "CameraProfile");
            if (!string.IsNullOrWhiteSpace(profileName))
            {
                var mappedProfile = MapLightroomProfile(profileName, out var monoFilter, out string? profileWarning);
                if (mappedProfile.HasValue)
                {
                    p.FilmProfile = mappedProfile.Value;
                    p.MonoFilter = monoFilter;
                    mask.FilmAndLut = true;
                    applied++;
                }
                if (!string.IsNullOrWhiteSpace(profileWarning))
                {
                    warnings.Add(profileWarning);
                }
            }
            if (bag.ContainsKey("HasEmbeddedLookLut"))
            {
                warnings.Add("Preset references an embedded Adobe 3D LUT inside crs:Look; tone & color sliders were imported.");
            }
            if (TryGetFloat(bag, out float lookAmt, "LookAmount"))
            {
                p.LutStrength = Math.Clamp(lookAmt * 100f, 0f, 100f);
                mask.FilmAndLut = true;
            }

            // 2. White Balance
            string? wbStr = GetString(bag, "WhiteBalance");
            bool hasWb = false;
            if (!string.IsNullOrWhiteSpace(wbStr))
            {
                p.WhiteBalance = wbStr.Trim().ToLowerInvariant() switch
                {
                    "daylight" => WhiteBalancePreset.Daylight,
                    "cloudy" => WhiteBalancePreset.Cloudy,
                    "shade" => WhiteBalancePreset.Shade,
                    "tungsten" => WhiteBalancePreset.Tungsten,
                    "fluorescent" => WhiteBalancePreset.Fluorescent,
                    "custom" => WhiteBalancePreset.Custom,
                    _ => WhiteBalancePreset.AsShot
                };
                hasWb = true;
                applied++;
            }
            if (TryGetFloat(bag, out float temp, "Temperature"))
            {
                p.TemperatureKelvin = Math.Clamp(temp, 2000f, 10000f);
                if (!hasWb) p.WhiteBalance = WhiteBalancePreset.Custom;
                hasWb = true;
                applied++;
            }
            else if (TryGetFloat(bag, out float incTemp, "IncrementalTemperature"))
            {
                p.TemperatureKelvin = Math.Clamp(5500f + incTemp * 22f, 2000f, 10000f);
                p.WhiteBalance = WhiteBalancePreset.Custom;
                hasWb = true;
                applied++;
            }
            if (TryGetFloat(bag, out float tint, "Tint"))
            {
                p.Tint = Math.Clamp(tint, -100f, 100f);
                hasWb = true;
                applied++;
            }
            else if (TryGetFloat(bag, out float incTint, "IncrementalTint"))
            {
                p.Tint = Math.Clamp(incTint, -100f, 100f);
                hasWb = true;
                applied++;
            }
            if (hasWb) mask.WhiteBalance = true;

            // 3. Basic Tone
            bool hasTone = false;
            if (TryGetFloat(bag, out float exp, "Exposure2012", "Exposure"))
            {
                p.ExposureEv = Math.Clamp(exp, -5f, 5f);
                hasTone = true; applied++;
            }
            if (TryGetFloat(bag, out float con, "Contrast2012", "Contrast"))
            {
                p.Contrast = Math.Clamp(con, -100f, 100f);
                hasTone = true; applied++;
            }
            if (TryGetFloat(bag, out float hi, "Highlights2012", "Highlights"))
            {
                p.Highlights = Math.Clamp(hi, -100f, 100f);
                hasTone = true; applied++;
            }
            else if (isLegacyPv && TryGetFloat(bag, out float rec, "Recovery"))
            {
                p.Highlights = Math.Clamp(-rec, -100f, 0f);
                hasTone = true; applied++;
            }
            if (TryGetFloat(bag, out float sh, "Shadows2012", "Shadows"))
            {
                p.Shadows = Math.Clamp(sh, -100f, 100f);
                hasTone = true; applied++;
            }
            else if (isLegacyPv && TryGetFloat(bag, out float fill, "FillLight"))
            {
                p.Shadows = Math.Clamp(fill, 0f, 100f);
                hasTone = true; applied++;
            }
            if (TryGetFloat(bag, out float wh, "Whites2012"))
            {
                p.Whites = Math.Clamp(wh, -100f, 100f);
                hasTone = true; applied++;
            }
            if (TryGetFloat(bag, out float bl, "Blacks2012"))
            {
                p.Blacks = Math.Clamp(bl, -100f, 100f);
                hasTone = true; applied++;
            }
            if (hasTone) mask.Tone = true;

            // 4. Presence & Vignette
            bool hasFx = false;
            if (TryGetFloat(bag, out float tex, "Texture")) { p.Texture = Math.Clamp(tex, -100f, 100f); hasFx = true; applied++; }
            if (TryGetFloat(bag, out float clr, "Clarity2012", "Clarity")) { p.Clarity = Math.Clamp(clr, -100f, 100f); hasFx = true; applied++; }
            if (TryGetFloat(bag, out float dhz, "Dehaze")) { p.Dehaze = Math.Clamp(dhz, -100f, 100f); hasFx = true; applied++; }
            float defringeAmount = 0f;
            bool hasDefringe = false;
            if (TryGetFloat(bag, out float defringePurple, "DefringePurpleAmount"))
            {
                defringeAmount = MathF.Max(defringeAmount, defringePurple);
                hasDefringe = true;
            }
            if (TryGetFloat(bag, out float defringeGreen, "DefringeGreenAmount"))
            {
                defringeAmount = MathF.Max(defringeAmount, defringeGreen);
                hasDefringe = true;
            }
            if (hasDefringe)
            {
                p.Defringe = Math.Clamp(defringeAmount, 0f, 100f);
                hasFx = true;
                applied++;
            }
            if (TryGetFloat(bag, out float vib, "Vibrance")) { p.Vibrance = Math.Clamp(vib, -100f, 100f); hasFx = true; applied++; }
            if (TryGetFloat(bag, out float sat, "Saturation")) { p.Saturation = Math.Clamp(sat, -100f, 100f); hasFx = true; applied++; }
            if (TryGetFloat(bag, out float vig, "PostCropVignetteAmount", "VignetteAmount")) { p.Vignette = Math.Clamp(vig, -100f, 100f); hasFx = true; applied++; }
            if (TryGetFloat(bag, out float vigM, "PostCropVignetteMidpoint")) { p.VignetteMidpoint = Math.Clamp(vigM, 0f, 100f); hasFx = true; applied++; }
            if (TryGetFloat(bag, out float vigR, "PostCropVignetteRoundness")) { p.VignetteRoundness = Math.Clamp(vigR, -100f, 100f); hasFx = true; applied++; }
            if (TryGetFloat(bag, out float vigF, "PostCropVignetteFeather")) { p.VignetteFeather = Math.Clamp(vigF, 0f, 100f); hasFx = true; applied++; }
            if (TryGetFloat(bag, out float vigH, "PostCropVignetteHighlightContrast")) { p.VignetteHighlights = Math.Clamp(vigH, 0f, 100f); hasFx = true; applied++; }
            if (TryGetFloat(bag, out float vigSt, "PostCropVignetteStyle"))
            {
                p.VignetteStyle = (int)MathF.Round(vigSt) switch
                {
                    2 => VignetteStyle.ColorPriority,
                    3 => VignetteStyle.PaintOverlay,
                    _ => VignetteStyle.HighlightPriority
                };
                hasFx = true; applied++;
            }
            if (hasFx) mask.ColorEffects = true;

            // 5. Tone Curves (Point + Parametric)
            bool hasCurves = false;
            if (TryReadCurvePoints(bag, out var rgbPts, "ToneCurvePV2012", "ToneCurve"))
            {
                p.CurveRgb = rgbPts;
                hasCurves = true; applied++;
            }
            if (TryReadCurvePoints(bag, out var rPts, "ToneCurvePV2012Red", "ToneCurveRed"))
            {
                p.CurveRed = rPts;
                hasCurves = true; applied++;
            }
            if (TryReadCurvePoints(bag, out var gPts, "ToneCurvePV2012Green", "ToneCurveGreen"))
            {
                p.CurveGreen = gPts;
                hasCurves = true; applied++;
            }
            if (TryReadCurvePoints(bag, out var bPts, "ToneCurvePV2012Blue", "ToneCurveBlue"))
            {
                p.CurveBlue = bPts;
                hasCurves = true; applied++;
            }
            if (TryGetFloat(bag, out float pHi, "ParametricHighlights")) { p.ParametricCurve.Highlights = Math.Clamp(pHi, -100f, 100f); hasCurves = true; applied++; }
            if (TryGetFloat(bag, out float pLi, "ParametricLights")) { p.ParametricCurve.Lights = Math.Clamp(pLi, -100f, 100f); hasCurves = true; applied++; }
            if (TryGetFloat(bag, out float pDk, "ParametricDarks")) { p.ParametricCurve.Darks = Math.Clamp(pDk, -100f, 100f); hasCurves = true; applied++; }
            if (TryGetFloat(bag, out float pSh, "ParametricShadows")) { p.ParametricCurve.Shadows = Math.Clamp(pSh, -100f, 100f); hasCurves = true; applied++; }
            if (TryGetFloat(bag, out float pSs, "ParametricShadowSplit")) { p.ParametricCurve.ShadowSplit = Math.Clamp(pSs, 0f, 100f); hasCurves = true; }
            if (TryGetFloat(bag, out float pMs, "ParametricMidtoneSplit")) { p.ParametricCurve.MidtoneSplit = Math.Clamp(pMs, 0f, 100f); hasCurves = true; }
            if (TryGetFloat(bag, out float pHs, "ParametricHighlightSplit")) { p.ParametricCurve.HighlightSplit = Math.Clamp(pHs, 0f, 100f); hasCurves = true; }
            if (hasCurves) mask.ToneCurves = true;

            // 6. 8-Band HSL Color Mixer & Grayscale Mix
            bool hasHsl = false;
            bool hasBwMix = false;
            for (int i = 0; i < HslBandNames.Length; i++)
            {
                string band = HslBandNames[i];
                float h = 0f, s = 0f, l = 0f;
                bool any = false;
                if (TryGetFloat(bag, out float vh, $"HueAdjustment{band}")) { h = Math.Clamp(vh, -100f, 100f); any = true; applied++; }
                if (TryGetFloat(bag, out float vs, $"SaturationAdjustment{band}")) { s = Math.Clamp(vs, -100f, 100f); any = true; applied++; }
                if (TryGetFloat(bag, out float vl, $"LuminanceAdjustment{band}")) { l = Math.Clamp(vl, -100f, 100f); any = true; applied++; }
                if (any)
                {
                    p.ColorMixer.SetBand(i, new HslBandAdjustment(h, s, l));
                    hasHsl = true;
                }

                if (TryGetFloat(bag, out float gm, $"GrayMixer{band}"))
                {
                    SetGrayBand(p.GrayscaleMix, i, Math.Clamp(gm, -100f, 100f));
                    hasBwMix = true;
                    applied++;
                }
            }
            if (hasHsl) mask.HslMixer = true;
            if (hasBwMix) mask.BlackAndWhiteMix = true;

            // 7. Color Grading (LR Classic 10+) OR Split Toning (Legacy XMP/.lrtemplate)
            bool hasGrading = false;
            float shH = 0f, shS = 0f, shL = 0f;
            float miH = 0f, miS = 0f, miL = 0f;
            float hiH = 0f, hiS = 0f, hiL = 0f;
            float glH = 0f, glS = 0f, glL = 0f;

            if (TryGetFloat(bag, out float vShH, "ColorGradeShadowHue")) { shH = WrapHue(vShH); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vShS, "ColorGradeShadowSat")) { shS = Math.Clamp(vShS, 0f, 100f); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vShL, "ColorGradeShadowLum")) { shL = Math.Clamp(vShL, -100f, 100f); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vMiH, "ColorGradeMidtoneHue")) { miH = WrapHue(vMiH); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vMiS, "ColorGradeMidtoneSat")) { miS = Math.Clamp(vMiS, 0f, 100f); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vMiL, "ColorGradeMidtoneLum")) { miL = Math.Clamp(vMiL, -100f, 100f); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vHiH, "ColorGradeHighlightHue")) { hiH = WrapHue(vHiH); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vHiS, "ColorGradeHighlightSat")) { hiS = Math.Clamp(vHiS, 0f, 100f); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vHiL, "ColorGradeHighlightLum")) { hiL = Math.Clamp(vHiL, -100f, 100f); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vGlH, "ColorGradeGlobalHue")) { glH = WrapHue(vGlH); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vGlS, "ColorGradeGlobalSat")) { glS = Math.Clamp(vGlS, 0f, 100f); hasGrading = true; applied++; }
            if (TryGetFloat(bag, out float vGlL, "ColorGradeGlobalLum")) { glL = Math.Clamp(vGlL, -100f, 100f); hasGrading = true; applied++; }

            // Legacy Split Toning mapping when modern ColorGrade wheels are not explicitly set
            bool hasLegacySplit = false;
            if (!hasGrading)
            {
                if (TryGetFloat(bag, out float stShH, "SplitToningShadowHue")) { shH = WrapHue(stShH); hasLegacySplit = true; applied++; }
                if (TryGetFloat(bag, out float stShS, "SplitToningShadowSaturation")) { shS = Math.Clamp(stShS, 0f, 100f); hasLegacySplit = true; applied++; }
                if (TryGetFloat(bag, out float stHiH, "SplitToningHighlightHue")) { hiH = WrapHue(stHiH); hasLegacySplit = true; applied++; }
                if (TryGetFloat(bag, out float stHiS, "SplitToningHighlightSaturation")) { hiS = Math.Clamp(stHiS, 0f, 100f); hasLegacySplit = true; applied++; }
            }

            if (hasGrading || hasLegacySplit)
            {
                p.ColorGrading.Shadows = new GradingWheel(shH, shS, shL);
                p.ColorGrading.Midtones = new GradingWheel(miH, miS, miL);
                p.ColorGrading.Highlights = new GradingWheel(hiH, hiS, hiL);
                p.ColorGrading.Global = new GradingWheel(glH, glS, glL);
                if (TryGetFloat(bag, out float blend, "ColorGradeBlending")) p.ColorGrading.Blending = Math.Clamp(blend, 0f, 100f);
                if (TryGetFloat(bag, out float bal, "ColorGradeBalance", "SplitToningBalance")) p.ColorGrading.Balance = Math.Clamp(bal, -100f, 100f);
                mask.ColorGrading = true;
            }

            // 8. Camera Calibration
            bool hasCal = false;
            if (TryGetFloat(bag, out float cSt, "ShadowTint")) { p.Calibration.ShadowTint = Math.Clamp(cSt, -100f, 100f); hasCal = true; applied++; }
            if (TryGetFloat(bag, out float cRh, "RedHue")) { p.Calibration.RedHue = Math.Clamp(cRh, -100f, 100f); hasCal = true; applied++; }
            if (TryGetFloat(bag, out float cRs, "RedSaturation")) { p.Calibration.RedSaturation = Math.Clamp(cRs, -100f, 100f); hasCal = true; applied++; }
            if (TryGetFloat(bag, out float cGh, "GreenHue")) { p.Calibration.GreenHue = Math.Clamp(cGh, -100f, 100f); hasCal = true; applied++; }
            if (TryGetFloat(bag, out float cGs, "GreenSaturation")) { p.Calibration.GreenSaturation = Math.Clamp(cGs, -100f, 100f); hasCal = true; applied++; }
            if (TryGetFloat(bag, out float cBh, "BlueHue")) { p.Calibration.BlueHue = Math.Clamp(cBh, -100f, 100f); hasCal = true; applied++; }
            if (TryGetFloat(bag, out float cBs, "BlueSaturation")) { p.Calibration.BlueSaturation = Math.Clamp(cBs, -100f, 100f); hasCal = true; applied++; }
            if (hasCal) mask.Calibration = true;

            // 9. Detail & Film Grain
            bool hasDetail = false;
            if (TryGetFloat(bag, out float sharp, "Sharpness")) { p.Sharpness = Math.Clamp(sharp / 1.5f, 0f, 100f); hasDetail = true; applied++; }
            if (TryGetFloat(bag, out float sRad, "SharpenRadius")) { p.SharpenRadius = Math.Clamp(sRad, 0.5f, 3.0f); hasDetail = true; applied++; }
            if (TryGetFloat(bag, out float sDet, "SharpenDetail")) { p.SharpenDetail = Math.Clamp(sDet, 0f, 100f); hasDetail = true; applied++; }
            if (TryGetFloat(bag, out float sMsk, "SharpenEdgeMasking")) { p.SharpenMasking = Math.Clamp(sMsk, 0f, 100f); hasDetail = true; applied++; }
            if (TryGetFloat(bag, out float nrL, "LuminanceSmoothing")) { p.NoiseReduction = Math.Clamp(nrL, 0f, 100f); hasDetail = true; applied++; }
            if (TryGetFloat(bag, out float nrLd, "LuminanceNoiseReductionDetail")) { p.NoiseReductionDetail = Math.Clamp(nrLd, 0f, 100f); hasDetail = true; applied++; }
            if (TryGetFloat(bag, out float nrLc, "LuminanceNoiseReductionContrast")) { p.NoiseReductionContrast = Math.Clamp(nrLc, 0f, 100f); hasDetail = true; applied++; }
            if (TryGetFloat(bag, out float nrC, "ColorNoiseReduction")) { p.ColorNoiseReduction = Math.Clamp(nrC, 0f, 100f); hasDetail = true; applied++; }
            if (TryGetFloat(bag, out float nrCd, "ColorNoiseReductionDetail")) { p.ColorNoiseReductionDetail = Math.Clamp(nrCd, 0f, 100f); hasDetail = true; applied++; }
            if (TryGetFloat(bag, out float nrCs, "ColorNoiseReductionSmoothness")) { p.ColorNoiseReductionSmoothness = Math.Clamp(nrCs, 0f, 100f); hasDetail = true; applied++; }

            if (TryGetFloat(bag, out float gAmt, "GrainAmount"))
            {
                p.GrainAmount = Math.Clamp(gAmt, 0f, 100f);
                p.Grain = gAmt < 1f ? EffectStrength.Off : (gAmt < 45f ? EffectStrength.Weak : EffectStrength.Strong);
                hasDetail = true; applied++;
            }
            if (TryGetFloat(bag, out float gSz, "GrainSize"))
            {
                p.GrainSizeNumeric = Math.Clamp(gSz, 0f, 100f);
                p.GrainSize = gSz >= 45f ? GrainSizeOption.Large : GrainSizeOption.Small;
                hasDetail = true; applied++;
            }
            if (TryGetFloat(bag, out float gRf, "GrainFrequency"))
            {
                p.GrainRoughness = Math.Clamp(gRf, 0f, 100f);
                hasDetail = true; applied++;
            }
            if (hasDetail) mask.DetailAndGrain = true;

            // 10. Optional Geometric Masks from XMP
            if (bag.TryGetValue("__ImportedMasks", out var mObj) && mObj is List<ImageMask> mList && mList.Count > 0)
            {
                p.Masks.AddRange(mList);
                mask.Masks = true;
                applied += mList.Count;
            }

            if (applied == 0)
            {
                var emptyRes = new LightroomPresetImportResult();
                emptyRes.Warnings.AddRange(warnings);
                return emptyRes;
            }

            string shortTag = sourceFormat == "LRTEMPLATE" ? "LR" : "XMP";
            var recipe = new SavedFilmRecipe
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name.Trim(),
                FilmTag = shortTag,
                SourceFormat = sourceFormat,
                GroupName = group,
                PreservesWhiteBalance = !mask.WhiteBalance,
                PreservesExposure = !bag.ContainsKey("Exposure2012") && !bag.ContainsKey("Exposure"),
                SparseMask = mask,
                Parameters = p
            };

            var res = new LightroomPresetImportResult
            {
                Recipe = recipe,
                AppliedKeysCount = applied
            };
            res.Warnings.AddRange(warnings);
            return res;
        }

        private static FilmProfileId? MapLightroomProfile(string profileName, out MonoColorFilter filter, out string? warning)
        {
            filter = MonoColorFilter.None;
            warning = null;
            string lower = profileName.Trim().ToLowerInvariant();

            if (lower.Contains("acros"))
            {
                if (lower.Contains("+y") || lower.Contains("ye")) filter = MonoColorFilter.Yellow;
                else if (lower.Contains("+r") || lower.Contains("red")) filter = MonoColorFilter.Red;
                else if (lower.Contains("+g") || lower.Contains("green")) filter = MonoColorFilter.Green;
                return FilmProfileId.Acros;
            }
            if (lower.Contains("reala")) return FilmProfileId.RealaAce;
            if (lower.Contains("bleach")) return FilmProfileId.EternaBleachBypass;
            if (lower.Contains("eterna")) return FilmProfileId.Eterna;
            if (lower.Contains("classic chrome")) return FilmProfileId.ClassicChrome;
            if (lower.Contains("classic neg")) return FilmProfileId.ClassicNegative;
            if (lower.Contains("pro neg")) return FilmProfileId.ProNegStd;
            if (lower.Contains("provia")) return FilmProfileId.Provia;
            if (lower.Contains("velvia") || lower.Contains("adobe vivid")) return FilmProfileId.Velvia;
            if (lower.Contains("astia")) return FilmProfileId.Astia;
            if (lower.Contains("adobe monochrome") || lower.Contains("camera monochrome")) return FilmProfileId.Acros;
            if (lower.Contains("adobe neutral") || lower.Contains("flat")) return FilmProfileId.Neutral;
            if (lower.Contains("adobe color") || lower.Contains("adobe standard") || lower.Contains("adobe landscape")) return FilmProfileId.Provia;
            if (lower.Contains("adobe portrait")) return FilmProfileId.ProNegStd;

            warning = $"Creative profile '{profileName}' mapped to PROVIA/Standard fallback.";
            return null;
        }

        private static void SetGrayBand(GrayscaleMixSettings m, int idx, float val)
        {
            switch (idx)
            {
                case 0: m.Red = val; break;
                case 1: m.Orange = val; break;
                case 2: m.Yellow = val; break;
                case 3: m.Green = val; break;
                case 4: m.Aqua = val; break;
                case 5: m.Blue = val; break;
                case 6: m.Purple = val; break;
                case 7: m.Magenta = val; break;
            }
        }

        private static float WrapHue(float deg)
        {
            float d = deg % 360f;
            return d < 0f ? d + 360f : d;
        }

        private static string? GetString(Dictionary<string, object> bag, params string[] keys)
        {
            foreach (string k in keys)
            {
                if (bag.TryGetValue(k, out var val) && val is string s && !string.IsNullOrWhiteSpace(s))
                {
                    return s.Trim();
                }
            }
            return null;
        }

        private static bool? GetBool(Dictionary<string, object> bag, params string[] keys)
        {
            foreach (string k in keys)
            {
                if (!bag.TryGetValue(k, out var val)) continue;
                if (val is bool b) return b;
                if (val is string s && bool.TryParse(s, out bool pb)) return pb;
            }
            return null;
        }

        private static bool TryGetFloat(Dictionary<string, object> bag, out float value, params string[] keys)
        {
            value = 0f;
            foreach (string k in keys)
            {
                if (!bag.TryGetValue(k, out var val)) continue;
                if (TryParseFloat(val.ToString(), out value)) return true;
            }
            return false;
        }

        private static bool TryParseFloat(string? raw, out float value)
        {
            value = 0f;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            return float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryReadCurvePoints(Dictionary<string, object> bag, out List<ToneCurvePoint> pts, params string[] keys)
        {
            pts = [];
            foreach (string k in keys)
            {
                if (!bag.TryGetValue(k, out var raw) || raw is not List<string> items || items.Count == 0) continue;

                // XMP format: ["0, 0", "128, 138", "255, 255"]
                if (items[0].Contains(','))
                {
                    var parsed = new List<ToneCurvePoint>(items.Count);
                    foreach (string entry in items)
                    {
                        var pair = entry.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        if (pair.Length == 2 &&
                            TryParseFloat(pair[0], out float x) &&
                            TryParseFloat(pair[1], out float y))
                        {
                            parsed.Add(new ToneCurvePoint(Math.Clamp(x / 255f, 0f, 1f), Math.Clamp(y / 255f, 0f, 1f)));
                        }
                    }
                    if (parsed.Count >= 2)
                    {
                        pts = parsed;
                        return true;
                    }
                }
                else if (items.Count >= 4 && items.Count % 2 == 0)
                {
                    // Legacy .lrtemplate Lua array format: { 0, 0, 128, 138, 255, 255 }
                    var parsed = new List<ToneCurvePoint>(items.Count / 2);
                    for (int i = 0; i + 1 < items.Count; i += 2)
                    {
                        if (TryParseFloat(items[i], out float x) && TryParseFloat(items[i + 1], out float y))
                        {
                            parsed.Add(new ToneCurvePoint(Math.Clamp(x / 255f, 0f, 1f), Math.Clamp(y / 255f, 0f, 1f)));
                        }
                    }
                    if (parsed.Count >= 2)
                    {
                        pts = parsed;
                        return true;
                    }
                }
            }
            return false;
        }
    }
}
