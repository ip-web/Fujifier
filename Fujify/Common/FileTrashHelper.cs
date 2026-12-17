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
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Fujify.Common
{
    public static class FileTrashHelper
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string? pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string? lpszProgressTitle;
        }

        private const uint FO_DELETE = 0x0003;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_NOERRORUI = 0x0400;
        private const ushort FOF_SILENT = 0x0004;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        /// <summary>Test-only override of the platform trash attempt.</summary>
        internal static Func<string, bool>? TrashOperationOverride { get; set; }

        /// <summary>
        /// Sends the specified file to the system Recycle Bin / Trash.
        /// Returns <c>false</c> when the file could not be trashed; it never
        /// falls back to a permanent delete, because the product promise is
        /// that originals stay recoverable.
        /// </summary>
        public static bool SendToTrash(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return false;
            }

            try
            {
                var overrideOperation = TrashOperationOverride;
                if (overrideOperation != null)
                {
                    return overrideOperation(filePath);
                }

                if (OperatingSystem.IsWindows())
                {
                    return SendToTrashWindows(filePath);
                }
                else if (OperatingSystem.IsMacOS())
                {
                    return SendToTrashMac(filePath);
                }
                else if (OperatingSystem.IsLinux())
                {
                    return SendToTrashLinux(filePath);
                }
                else
                {
                    return SendToTrashPortable(filePath);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FileTrashHelper] SendToTrash exception: {ex.Message}");
                return false;
            }
        }

        private static bool SendToTrashWindows(string filePath)
        {
            try
            {
                string fullPath = Path.GetFullPath(filePath);
                var op = new SHFILEOPSTRUCT
                {
                    hwnd = IntPtr.Zero,
                    wFunc = FO_DELETE,
                    pFrom = fullPath + "\0\0", // Double null-terminated
                    pTo = null,
                    fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
                    fAnyOperationsAborted = false,
                    hNameMappings = IntPtr.Zero,
                    lpszProgressTitle = null
                };

                int result = SHFileOperation(ref op);
                if (result == 0 && !op.fAnyOperationsAborted && !File.Exists(fullPath))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FileTrashHelper] Windows Recycle Bin error: {ex.Message}");
            }

            // No permanent-delete fallback: the caller keeps the file and reports the failure.
            return false;
        }

        /// <summary>
        /// Explicit, user-requested deletion of a file the app itself created (a camera capture
        /// in the gallery). Trash is used when the platform offers it, otherwise the file is
        /// removed because the user asked for deletion. Originals must never use this method.
        /// </summary>
        public static bool DeleteUserCreatedFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return false;
            }

            if (SendToTrash(filePath))
            {
                return true;
            }

            try
            {
                File.Delete(filePath);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FileTrashHelper] DeleteUserCreatedFile failed: {ex.Message}");
                return false;
            }
        }

        private static bool SendToTrashMac(string filePath)
        {
            try
            {
                string fullPath = Path.GetFullPath(filePath);
                var psi = new ProcessStartInfo("osascript")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (string argument in BuildMacTrashArguments(fullPath))
                {
                    psi.ArgumentList.Add(argument);
                }

                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    proc.WaitForExit(3000);
                    if (proc.HasExited && proc.ExitCode == 0 && !File.Exists(fullPath))
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FileTrashHelper] macOS Finder Trash error: {ex.Message}");
            }

            // A manual move into ~/.Trash is still trash, not a delete.
            try
            {
                string trashDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");
                if (Directory.Exists(trashDir))
                {
                    string fileName = Path.GetFileName(filePath);
                    string target = Path.Combine(trashDir, fileName);
                    int counter = 1;
                    while (File.Exists(target))
                    {
                        string nameOnly = Path.GetFileNameWithoutExtension(fileName);
                        string ext = Path.GetExtension(fileName);
                        target = Path.Combine(trashDir, $"{nameOnly}_{counter++}{ext}");
                    }
                    File.Move(filePath, target);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FileTrashHelper] macOS ~/.Trash fallback error: {ex.Message}");
            }

            return false;
        }

        /// <summary>
        /// Arguments passed to <c>osascript</c> when moving a file to the macOS Trash via Finder.
        /// The path is an argv operand, never part of the script source, so quotes, backslashes,
        /// newlines and AppleScript syntax in a filename are plain data and cannot break out.
        /// </summary>
        internal static IReadOnlyList<string> BuildMacTrashArguments(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                throw new ArgumentException("A file path is required.", nameof(fullPath));
            }

            return new[]
            {
                "-e",
                "on run argv",
                "-e",
                "tell application \"Finder\" to delete POSIX file (item 1 of argv)",
                "-e",
                "end run",
                "--",
                fullPath
            };
        }

        private static bool SendToTrashLinux(string filePath)
        {
            try
            {
                string fullPath = Path.GetFullPath(filePath);
                var psi = new ProcessStartInfo("gio")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("trash");
                psi.ArgumentList.Add(fullPath);

                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    proc.WaitForExit(3000);
                    if (proc.HasExited && proc.ExitCode == 0 && !File.Exists(fullPath))
                    {
                        return true;
                    }

                    // Do not fall through while gio may still be moving the file.
                    if (!proc.HasExited)
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FileTrashHelper] Linux gio trash error: {ex.Message}");
            }

            // gio may have moved the file even when the wait timed out or the exit
            // code was not observed: never move on to the portable path in that case.
            if (!File.Exists(filePath))
            {
                return true;
            }

            return SendToTrashPortable(filePath);
        }

        /// <summary>
        /// XDG Trash fallback: moving the file into <c>~/.local/share/Trash/files</c> with a
        /// matching <c>.trashinfo</c> descriptor keeps it recoverable where <c>gio</c> is absent.
        /// </summary>
        private static bool SendToTrashPortable(string filePath)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home)) return false;

            string trashRoot = Path.Combine(home, ".local", "share", "Trash");
            return SendToTrashPortable(filePath, trashRoot, File.Move);
        }

        /// <summary>
        /// Test seam: <paramref name="trashRoot"/> points the XDG fallback at a temporary
        /// trash root and <paramref name="publishDescriptor"/> lets a test force the
        /// descriptor publish to fail. Production passes the home trash root and File.Move.
        /// </summary>
        internal static bool SendToTrashPortable(
            string filePath, string trashRoot, Action<string, string> publishDescriptor)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return false;
            }

            string? stagedInfoPath = null;
            string? target = null;
            string? infoPath = null;
            bool moved = false;

            try
            {
                string fullPath = Path.GetFullPath(filePath);
                string filesDir = Path.Combine(trashRoot, "files");
                string infoDir = Path.Combine(trashRoot, "info");
                Directory.CreateDirectory(filesDir);
                Directory.CreateDirectory(infoDir);

                string fileName = Path.GetFileName(fullPath);
                target = Path.Combine(filesDir, fileName);
                infoPath = Path.Combine(infoDir, fileName + ".trashinfo");
                int counter = 1;
                while (File.Exists(target) || File.Exists(infoPath)
                       || Directory.Exists(target) || Directory.Exists(infoPath))
                {
                    string nameOnly = Path.GetFileNameWithoutExtension(fileName);
                    string ext = Path.GetExtension(fileName);
                    target = Path.Combine(filesDir, $"{nameOnly}_{counter}{ext}");
                    infoPath = Path.Combine(infoDir, $"{nameOnly}_{counter}{ext}.trashinfo");
                    counter++;
                }

                string info = "[Trash Info]\n"
                    + $"Path={Uri.EscapeDataString(fullPath)}\n"
                    + $"DeletionDate={DateTime.Now:yyyy-MM-ddTHH:mm:ss}\n";

                // Stage the descriptor first so a failed write never leaves the file
                // in the trash without its metadata. The temp name lives in info/ so
                // the publish below is an atomic same-directory rename.
                stagedInfoPath = Path.Combine(
                    infoDir, $".{fileName}.{Guid.NewGuid():N}.trashinfo.tmp");
                File.WriteAllText(stagedInfoPath, info);

                File.Move(filePath, target);
                moved = true;

                publishDescriptor(stagedInfoPath, infoPath);
                stagedInfoPath = null;
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FileTrashHelper] Portable trash error: {ex.Message}");
                if (moved && target != null)
                {
                    try
                    {
                        if (File.Exists(target) && !File.Exists(filePath))
                        {
                            File.Move(target, filePath);
                        }
                    }
                    catch (Exception rollbackEx)
                    {
                        Debug.WriteLine(
                            $"[FileTrashHelper] Portable trash rollback error: {rollbackEx.Message}");
                    }

                    // If the original could not be put back, finish the trash entry so
                    // the file is still recoverable with its descriptor.
                    if (File.Exists(target) && !File.Exists(filePath) && infoPath != null)
                    {
                        try
                        {
                            if (stagedInfoPath != null)
                            {
                                publishDescriptor(stagedInfoPath, infoPath);
                                stagedInfoPath = null;
                                return true;
                            }
                        }
                        catch (Exception publishEx)
                        {
                            Debug.WriteLine(
                                $"[FileTrashHelper] Portable trash descriptor retry error: {publishEx.Message}");
                        }
                    }
                }

                return false;
            }
            finally
            {
                if (stagedInfoPath != null)
                {
                    try
                    {
                        if (File.Exists(stagedInfoPath)) File.Delete(stagedInfoPath);
                    }
                    catch (Exception cleanupEx)
                    {
                        Debug.WriteLine(
                            $"[FileTrashHelper] Portable trash descriptor cleanup error: {cleanupEx.Message}");
                    }
                }
            }
        }
    }
}
