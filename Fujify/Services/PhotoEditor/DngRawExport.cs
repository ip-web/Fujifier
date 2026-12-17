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
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The DNG export is a raw-preserving container conversion: the same
    /// dnglab call with the same options as the Fujify engine's DNG rail,
    /// without developing the picture or baking the edit. GreyCard routes
    /// DNG here instead of the Fujify render engine.
    /// </summary>
    public static class DngRawExport
    {
        public delegate Task<(bool Success, string? ErrorMessage)> DngConverter(
            string inputPath,
            string outputPath,
            bool embedRaw,
            bool losslessCompression,
            CancellationToken cancellationToken);

        public static async Task ConvertAsync(
            string rawPath,
            string outputPath,
            string? author,
            DngConverter convert,
            IProgress<RenderProgress>? progress = null,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(convert);

            string? directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempDng = outputPath + $".tmp_{Guid.NewGuid():N}.dng";
            try
            {
                var (success, error) = await convert(
                    rawPath,
                    tempDng,
                    embedRaw: false,
                    losslessCompression: true,
                    ct).ConfigureAwait(false);
                if (!success || !File.Exists(tempDng))
                {
                    throw new InvalidOperationException(
                        error ?? "Failed to convert RAW file to DNG.");
                }

                File.Move(tempDng, outputPath, overwrite: true);
                TryApplyAuthorWithExifTool(outputPath, author);
                progress?.Report(new RenderProgress("encode", 1.0));
            }
            finally
            {
                if (File.Exists(tempDng))
                {
                    try { File.Delete(tempDng); } catch { }
                }
            }
        }

        private static void TryApplyAuthorWithExifTool(string targetPath, string? author)
        {
            if (string.IsNullOrWhiteSpace(author)) return;
            try
            {
                var runner = MetadataService.FindExifToolRunner();
                if (runner == null) return;

                var procRunner = new ProcessRunner();
                var arguments = new List<string>();
                if (runner.Value.PrefixArgs is { Length: > 0 })
                {
                    arguments.AddRange(runner.Value.PrefixArgs);
                }
                arguments.Add("-Artist=" + author);
                arguments.Add("-Creator=" + author);
                arguments.Add("-overwrite_original");
                arguments.Add(targetPath);
                procRunner.Run(runner.Value.Command, arguments);
            }
            catch (Exception ex)
            {
                // The artist tag is best-effort; the DNG itself is complete.
                AppLog.Warn("DngExport", "Could not write the artist tag with ExifTool", ex);
                UserAlerts.WarnOnce("AlertExportMetadataFailed");
            }
        }
    }
}
