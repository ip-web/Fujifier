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
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fujify.Models;

namespace Fujify.Services
{
    /// <summary>
    /// Authenticode verification through WinVerifyTrust (signature and
    /// certificate chain), followed by extraction of the signer certificate so
    /// the caller can compare it against a pinned publisher.
    /// </summary>
    internal static class WindowsAuthenticodeVerifier
    {
        private static readonly Guid WinTrustActionGenericVerifyV2 =
            new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        private const uint WTD_UI_NONE = 2;
        private const uint WTD_REVOKE_WHOLECHAIN = 1;
        private const uint WTD_CHOICE_FILE = 1;
        private const uint WTD_STATEACTION_VERIFY = 1;
        private const uint WTD_STATEACTION_CLOSE = 2;

        private const int TrustENoSig = unchecked((int)0x800B0100);
        private const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);
        private const int TrustEProviderUnknown = unchecked((int)0x800B0001);

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
        private static extern int WinVerifyTrust(
            IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pInfoStruct;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [SupportedOSPlatform("windows")]
        public static InstallerSignatureInfo Verify(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath))
            {
                return InstallerSignatureInfo.Unknown("The installer file does not exist.");
            }

            string fullPath;
            try
            {
                fullPath = System.IO.Path.GetFullPath(filePath);
            }
            catch (Exception ex)
            {
                return InstallerSignatureInfo.Unknown($"The installer path is invalid: {ex.Message}");
            }

            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = fullPath,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };

            IntPtr fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

                var trustData = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = WTD_UI_NONE,
                    fdwRevocationChecks = WTD_REVOKE_WHOLECHAIN,
                    dwUnionChoice = WTD_CHOICE_FILE,
                    pInfoStruct = fileInfoPtr,
                    dwStateAction = WTD_STATEACTION_VERIFY
                };

                Guid action = WinTrustActionGenericVerifyV2;
                int result;
                try
                {
                    result = WinVerifyTrust(IntPtr.Zero, ref action, ref trustData);
                }
                finally
                {
                    trustData.dwStateAction = WTD_STATEACTION_CLOSE;
                    WinVerifyTrust(IntPtr.Zero, ref action, ref trustData);
                }

                if (result != 0)
                {
                    if (result == TrustENoSig ||
                        result == TrustESubjectFormUnknown ||
                        result == TrustEProviderUnknown)
                    {
                        return InstallerSignatureInfo.Unsigned(
                            "The installer has no Authenticode signature.");
                    }

                    return InstallerSignatureInfo.Invalid(
                        $"WinVerifyTrust rejected the installer signature (0x{result:X8}).");
                }

                return ReadSigner(fullPath);
            }
            finally
            {
                Marshal.FreeHGlobal(fileInfoPtr);
            }
        }

        [SupportedOSPlatform("windows")]
        private static InstallerSignatureInfo ReadSigner(string fullPath)
        {
            try
            {
                // WinVerifyTrust already validated the signature and chain. The
                // only job left is reading the signer certificate for the pin
                // comparison. There is no X509CertificateLoader replacement for
                // extracting a signer from a signed file, so the obsolete API is
                // used deliberately here.
#pragma warning disable SYSLIB0057
                using X509Certificate signedCertificate = X509Certificate.CreateFromSignedFile(fullPath);
#pragma warning restore SYSLIB0057
                using X509Certificate2 certificate =
                    X509CertificateLoader.LoadCertificate(signedCertificate.GetRawCertData());

                string pin = Convert.ToHexString(SHA256.HashData(certificate.RawData));
                return InstallerSignatureInfo.Valid(
                    certificate.Subject,
                    pin,
                    "Authenticode signature and certificate chain verified.");
            }
            catch (CryptographicException ex)
            {
                return InstallerSignatureInfo.Invalid(
                    $"The signer certificate could not be read: {ex.Message}");
            }
        }
    }
}
