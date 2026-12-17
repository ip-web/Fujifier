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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Common;
using Fujify.Localization;

namespace Fujify.Services
{
    public sealed record SingleConversionRequest(
        string SourceFilePath,
        string FinalDestFilePath,
        string? OutputFolder,
        bool CreateBackup,
        bool EmbedOriginalRaw,
        bool LosslessCompression,
        bool VerifyFileIntegrity,
        bool IsCaptureOneMode,
        string? RafContainerPath,
        string TargetUniqueCameraModel,
        Action<string>? StatusCallback = null);

    /// <summary>
    /// Shared single-file conversion, metadata injection, integrity check, rollback, and cleanup pipeline
    /// used consistently by the desktop/mobile GUI, Quick Process window, and CLI runner.
    ///
    /// Safety rules that this method must keep (see Fujify/AGENTS.md):
    /// - a backup of the original is never deleted or overwritten to make room for a new one;
    /// - a destination file this operation did not create is never deleted on failure;
    /// - an original is only ever sent to the system trash, never permanently deleted, and a
    ///   trash failure fails the operation with a visible message instead of falling back.
    /// </summary>
    public static class ConversionPipelineHelper
    {
        public static string GetUniqueFilePath(string filePath, HashSet<string>? reservedPaths = null)
        {
            string directory = Path.GetDirectoryName(filePath) ?? string.Empty;
            string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(filePath);
            string extension = Path.GetExtension(filePath);

            int counter = 1;
            string newFilePath;
            do
            {
                newFilePath = Path.Combine(directory, $"{fileNameWithoutExtension} ({counter}){extension}");
                counter++;
            } while (File.Exists(newFilePath) || (reservedPaths != null && reservedPaths.Contains(newFilePath)));

            reservedPaths?.Add(newFilePath);
            return newFilePath;
        }

        /// <summary>
        /// Picks the backup path for the original. The first conversion keeps the documented
        /// <c>&lt;name&gt;ORIG&lt;ext&gt;</c> name; when that backup already exists (a re-conversion)
        /// the new backup gets a unique timestamped name so the existing backup is never touched.
        /// </summary>
        internal static string GetBackupPath(string directory, string baseName, string extension)
        {
            string documented = Path.Combine(directory, $"{baseName}ORIG{extension}");
            if (!File.Exists(documented))
            {
                return documented;
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string stamped = Path.Combine(directory, $"{baseName}ORIG_{stamp}{extension}");
            return File.Exists(stamped) ? GetUniqueFilePath(stamped) : stamped;
        }

        private static void EnsureDirectoryExists(string? filePath)
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(dir) || Directory.Exists(dir)) return;

            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                if (OperatingSystem.IsAndroid())
                {
                    DialogService.PlatformEnsurePermissionsCallback?.Invoke();
                }
                throw new UnauthorizedAccessException($"Cannot create output directory '{dir}': {ex.Message}.", ex);
            }
        }

        /// <summary>
        /// Sends an original to the system trash. A failure keeps the file in place and fails the
        /// operation with a localized, visible message; there is no permanent-delete fallback.
        /// </summary>
        private static void TrashOriginalOrThrow(string filePath)
        {
            if (!File.Exists(filePath)) return;

            if (!FileTrashHelper.SendToTrash(filePath))
            {
                throw new InvalidOperationException(
                    LocalizationManager.TrFormat("TrashFailedOriginalKept", filePath));
            }
        }

        public static async Task<string> ExecuteSingleConversionAsync(
            SingleConversionRequest request,
            IRawConverterService rawConverterService,
            IRafConverterService rafConverterService,
            IMetadataService metadataService,
            IFileIntegrityService fileIntegrityService,
            CancellationToken ct = default)
        {
            string filePath = request.SourceFilePath;
            string finalDestFilePath = request.FinalDestFilePath;
            bool createBackup = request.CreateBackup;
            string inputDir = Path.GetDirectoryName(filePath) ?? string.Empty;
            string outputDir = Path.GetDirectoryName(finalDestFilePath) ?? string.Empty;
            bool isSameFolder = PathUtil.PathEquals(inputDir, outputDir);

            string targetExt = request.IsCaptureOneMode ? ".raf" : ".dng";
            bool isOriginallyTarget = filePath.EndsWith(targetExt, StringComparison.OrdinalIgnoreCase);
            bool isExactSameFilePath = isOriginallyTarget && PathUtil.PathEquals(filePath, finalDestFilePath);

            if (request.IsCaptureOneMode)
            {
                if (filePath.EndsWith(".raf", StringComparison.OrdinalIgnoreCase))
                {
                    bool isBayer = rafConverterService.IsBayerSensor(filePath);
                    string targetModel = isBayer ? "GFX50S II" : "X-T5";
                    request.StatusCallback?.Invoke(isBayer ? "Bayer RAF → GFX50S II" : "X-Trans RAF → X-T5");

                    EnsureDirectoryExists(finalDestFilePath);

                    string sourceForPatch = filePath;
                    if (isExactSameFilePath && createBackup && isSameFolder)
                    {
                        string origBaseName = Path.GetFileNameWithoutExtension(filePath);
                        string origBackup = GetBackupPath(inputDir, origBaseName, ".RAF");
                        File.Move(filePath, origBackup);
                        sourceForPatch = origBackup;
                    }

                    // A destination that existed before this operation (and is not the source
                    // itself) must never be deleted on failure.
                    bool destinationPreExisted = File.Exists(finalDestFilePath) && !PathUtil.PathEquals(filePath, finalDestFilePath);
                    bool destinationIsSource = PathUtil.PathEquals(sourceForPatch, finalDestFilePath);

                    try
                    {
                        var patchResult = await rafConverterService.PatchModelAsync(sourceForPatch, finalDestFilePath, targetModel, ct);
                        if (!patchResult.Success)
                        {
                            throw new InvalidOperationException(patchResult.ErrorMessage ?? "RAF model patch failed");
                        }

                        if (request.VerifyFileIntegrity)
                        {
                            request.StatusCallback?.Invoke("Verifying file integrity");
                            var integrity = await fileIntegrityService.VerifyIntegrityAsync(finalDestFilePath, ct);
                            if (!integrity.IsValid)
                            {
                                throw new InvalidOperationException($"File integrity check failed: {integrity.ErrorMessage}");
                            }
                        }

                        if (!createBackup && !destinationIsSource)
                        {
                            TrashOriginalOrThrow(sourceForPatch);
                        }
                    }
                    catch (Exception ex)
                    {
                        var rollbackErrors = new List<string>();
                        if (!destinationPreExisted && !destinationIsSource && File.Exists(finalDestFilePath))
                        {
                            TryRollback(
                                rollbackErrors,
                                $"delete the partial output '{finalDestFilePath}'",
                                () => File.Delete(finalDestFilePath));
                        }
                        if (isExactSameFilePath && createBackup && isSameFolder && File.Exists(sourceForPatch) && !File.Exists(filePath))
                        {
                            TryRollback(
                                rollbackErrors,
                                $"restore the original from '{sourceForPatch}' to '{filePath}'",
                                () => File.Move(sourceForPatch, filePath));
                        }
                        if (rollbackErrors.Count > 0 && ex is not OperationCanceledException)
                        {
                            throw new InvalidOperationException(
                                $"{ex.Message} Cleanup after the failed conversion also failed: {string.Join("; ", rollbackErrors)}",
                                ex);
                        }
                        throw;
                    }

                    return finalDestFilePath;
                }

                string resolvedContainer = rafConverterService.ResolveContainerArgument(request.RafContainerPath);
                if (string.IsNullOrWhiteSpace(resolvedContainer) || !rafConverterService.HasValidContainer(resolvedContainer))
                {
                    throw new InvalidOperationException(LocalizationManager.Tr("MissingRafContainerError"));
                }

                EnsureDirectoryExists(finalDestFilePath);
                request.StatusCallback?.Invoke(LocalizationManager.Tr("ConvertingToRaf"));

                bool convertedDestPreExisted = File.Exists(finalDestFilePath) && !PathUtil.PathEquals(filePath, finalDestFilePath);
                bool convertedDestIsSource = PathUtil.PathEquals(filePath, finalDestFilePath);

                var rafResult = await rafConverterService.ConvertToRafAsync(filePath, finalDestFilePath, resolvedContainer, null, ct);
                if (!rafResult.Success || string.IsNullOrEmpty(rafResult.OutputRafPath))
                {
                    var rollbackErrors = new List<string>();
                    if (!convertedDestPreExisted && !convertedDestIsSource && File.Exists(finalDestFilePath))
                    {
                        TryRollback(
                            rollbackErrors,
                            $"delete the partial output '{finalDestFilePath}'",
                            () => File.Delete(finalDestFilePath));
                    }
                    throw new InvalidOperationException(
                        (rafResult.ErrorMessage ?? "Conversion to RAF failed") + FormatRollbackErrors(rollbackErrors));
                }

                if (request.VerifyFileIntegrity)
                {
                    request.StatusCallback?.Invoke("Verifying file integrity");
                    var integrity = await fileIntegrityService.VerifyIntegrityAsync(finalDestFilePath, ct);
                    if (!integrity.IsValid)
                    {
                        string err = $"File integrity check failed: {integrity.ErrorMessage}";
                        var rollbackErrors = new List<string>();
                        if (!convertedDestPreExisted && !convertedDestIsSource && File.Exists(finalDestFilePath))
                        {
                            TryRollback(
                                rollbackErrors,
                                $"delete the invalid output '{finalDestFilePath}'",
                                () => File.Delete(finalDestFilePath));
                        }
                        throw new InvalidOperationException(err + FormatRollbackErrors(rollbackErrors));
                    }
                }

                if (!createBackup && !convertedDestIsSource)
                {
                    try
                    {
                        TrashOriginalOrThrow(filePath);
                    }
                    catch (Exception ex)
                    {
                        var rollbackErrors = new List<string>();
                        if (!convertedDestPreExisted && File.Exists(finalDestFilePath))
                        {
                            TryRollback(
                                rollbackErrors,
                                $"delete the output '{finalDestFilePath}' after the original could not be trashed",
                                () => File.Delete(finalDestFilePath));
                        }
                        if (rollbackErrors.Count > 0 && ex is not OperationCanceledException)
                        {
                            throw new InvalidOperationException(
                                $"{ex.Message} Cleanup after the failed conversion also failed: {string.Join("; ", rollbackErrors)}",
                                ex);
                        }
                        throw;
                    }
                }

                return finalDestFilePath;
            }

            bool isOriginallyDng = filePath.EndsWith(".dng", StringComparison.OrdinalIgnoreCase);
            string dngFilePath = filePath;
            string? tempInPlaceOutputFile = null;
            string? origBackupPath = null;

            // The raw converter overwrites the destination when it already exists; rollback must
            // not delete a file that was there before this operation started.
            bool dngDestinationPreExisted = File.Exists(finalDestFilePath) && !PathUtil.PathEquals(filePath, finalDestFilePath);

            if (isOriginallyDng)
            {
                if (createBackup && isSameFolder)
                {
                    string origBaseName = Path.GetFileNameWithoutExtension(filePath);
                    origBackupPath = GetBackupPath(inputDir, origBaseName, ".DNG");
                    File.Move(filePath, origBackupPath);
                    dngFilePath = origBackupPath;
                }
                else if (!createBackup && isExactSameFilePath)
                {
                    string origBaseName = Path.GetFileNameWithoutExtension(filePath);
                    tempInPlaceOutputFile = Path.Combine(outputDir, $"{origBaseName}_tmp_{Guid.NewGuid():N}.dng");
                }
            }

            try
            {
                if (!isOriginallyDng)
                {
                    request.StatusCallback?.Invoke("Converting to DNG");
                    EnsureDirectoryExists(finalDestFilePath);

                    ct.ThrowIfCancellationRequested();
                    var convResult = rawConverterService.ConvertToDng(
                        filePath,
                        request.EmbedOriginalRaw,
                        finalDestFilePath,
                        request.LosslessCompression);

                    if (!convResult.Success || string.IsNullOrEmpty(convResult.OutputDngPath))
                    {
                        throw new InvalidOperationException(convResult.ErrorMessage ?? "Conversion failed");
                    }

                    dngFilePath = convResult.OutputDngPath;
                    request.StatusCallback?.Invoke("Conversion successful");
                }

                string? customOutputPath = tempInPlaceOutputFile ?? ((!string.IsNullOrEmpty(request.OutputFolder) || !PathUtil.PathEquals(finalDestFilePath, dngFilePath))
                    ? finalDestFilePath
                    : null);

                if (!string.IsNullOrEmpty(customOutputPath))
                {
                    EnsureDirectoryExists(customOutputPath);
                }

                ct.ThrowIfCancellationRequested();
                var metaResult = metadataService.InjectFujifilmMetadata(
                    dngFilePath,
                    request.OutputFolder,
                    createBackup: false,
                    isOriginallyDng: isOriginallyDng,
                    customOutputFilePath: customOutputPath,
                    targetUniqueCameraModel: request.TargetUniqueCameraModel,
                    sourceRawFilePath: filePath);

                if (!metaResult.Success)
                {
                    throw new InvalidOperationException(metaResult.ErrorMessage ?? "Error writing metadata");
                }

                string targetToVerify = !string.IsNullOrEmpty(tempInPlaceOutputFile)
                    ? tempInPlaceOutputFile
                    : finalDestFilePath;

                if (request.VerifyFileIntegrity)
                {
                    request.StatusCallback?.Invoke("Verifying file integrity");
                    var integrity = await fileIntegrityService.VerifyIntegrityAsync(targetToVerify, ct);
                    if (!integrity.IsValid)
                    {
                        throw new InvalidOperationException($"File integrity check failed: {integrity.ErrorMessage}");
                    }
                }

                if (!string.IsNullOrEmpty(tempInPlaceOutputFile))
                {
                    // Move the processed temp over the source only after the original is safely
                    // in the trash; a trash failure keeps the original and drops the temp copy.
                    TrashOriginalOrThrow(filePath);
                    File.Move(tempInPlaceOutputFile, finalDestFilePath, overwrite: true);
                }
                else if (!createBackup)
                {
                    // The sidecar belongs to the original: trash it first so a raw that cannot be
                    // trashed still has its sidecar, then move the raw itself.
                    string? origSidecar = DngMetadataEditor.FindSidecarXmp(filePath);
                    if (!string.IsNullOrEmpty(origSidecar) && File.Exists(origSidecar))
                    {
                        string targetSidecar = Path.ChangeExtension(finalDestFilePath, ".xmp");
                        if (!PathUtil.PathEquals(origSidecar, targetSidecar))
                        {
                            TrashOriginalOrThrow(origSidecar);
                        }
                    }

                    TrashOriginalOrThrow(filePath);
                }

                return finalDestFilePath;
            }
            catch (Exception ex)
            {
                var rollbackErrors = new List<string>();
                if (!isOriginallyDng && !dngDestinationPreExisted && !string.IsNullOrEmpty(finalDestFilePath) && File.Exists(finalDestFilePath))
                {
                    TryRollback(
                        rollbackErrors,
                        $"delete the partial output '{finalDestFilePath}'",
                        () => File.Delete(finalDestFilePath));
                }
                if (!string.IsNullOrEmpty(tempInPlaceOutputFile) && File.Exists(tempInPlaceOutputFile))
                {
                    TryRollback(
                        rollbackErrors,
                        $"delete the temporary output '{tempInPlaceOutputFile}'",
                        () => File.Delete(tempInPlaceOutputFile));
                }
                if (isOriginallyDng && createBackup && isSameFolder && !string.IsNullOrEmpty(origBackupPath) && File.Exists(origBackupPath) && !File.Exists(filePath))
                {
                    TryRollback(
                        rollbackErrors,
                        $"restore the original from '{origBackupPath}' to '{filePath}'",
                        () => File.Move(origBackupPath, filePath));
                }
                if (rollbackErrors.Count > 0 && ex is not OperationCanceledException)
                {
                    throw new InvalidOperationException(
                        $"{ex.Message} Cleanup after the failed conversion also failed: {string.Join("; ", rollbackErrors)}",
                        ex);
                }
                throw;
            }
        }

        /// <summary>
        /// Runs one rollback step and records its failure instead of losing it: a cleanup
        /// that fails after a conversion error is appended to the error the user sees.
        /// </summary>
        private static void TryRollback(List<string> errors, string description, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                errors.Add($"{description}: {ex.Message}");
                AppLog.Warn("Conversion", $"Rollback step failed - {description}", ex);
            }
        }

        private static string FormatRollbackErrors(IReadOnlyList<string> errors) =>
            errors.Count == 0
                ? string.Empty
                : $" Cleanup after the failed conversion also failed: {string.Join("; ", errors)}";
    }
}
