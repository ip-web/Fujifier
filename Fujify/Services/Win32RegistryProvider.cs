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
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Fujify.Services
{
    /// <summary>
    /// Production <see cref="IRegistryProvider"/> backed by the Windows registry.
    /// Every member requires Windows; callers guard on the platform first.
    /// </summary>
    internal sealed class Win32RegistryProvider : IRegistryProvider
    {
        public static Win32RegistryProvider Instance { get; } = new();

        private Win32RegistryProvider()
        {
        }

        private static RegistryKey? GetRoot(RegistryRoot root)
        {
            if (!OperatingSystem.IsWindows()) return null;
            return root switch
            {
                RegistryRoot.CurrentUser => Registry.CurrentUser,
                RegistryRoot.LocalMachine => Registry.LocalMachine,
                RegistryRoot.ClassesRoot => Registry.ClassesRoot,
                _ => null
            };
        }

        public IRegistryKey? OpenSubKey(RegistryRoot root, string name, bool writable = false)
        {
            if (!OperatingSystem.IsWindows()) return null;
            var key = GetRoot(root)?.OpenSubKey(name, writable);
            return key == null ? null : new Win32RegistryKey(key);
        }

        public IRegistryKey? CreateSubKey(RegistryRoot root, string name, bool writable = true)
        {
            if (!OperatingSystem.IsWindows()) return null;
            var key = GetRoot(root)?.CreateSubKey(name, writable);
            return key == null ? null : new Win32RegistryKey(key);
        }

        public void DeleteSubKeyTree(RegistryRoot root, string subKey, bool throwOnMissingSubKey = true)
        {
            if (!OperatingSystem.IsWindows()) return;
            GetRoot(root)?.DeleteSubKeyTree(subKey, throwOnMissingSubKey);
        }
    }

    /// <summary>Thin <see cref="IRegistryKey"/> wrapper over a <see cref="RegistryKey"/>.</summary>
    [SupportedOSPlatform("windows")]
    internal sealed class Win32RegistryKey : IRegistryKey
    {
        private readonly RegistryKey _key;

        internal Win32RegistryKey(RegistryKey key)
        {
            _key = key;
        }

        public object? GetValue(string? name) => _key.GetValue(name);

        public void SetValue(string? name, object value) => _key.SetValue(name, value);

        public void SetValue(string? name, object value, RegistryValueType valueType) =>
            _key.SetValue(name, value, valueType == RegistryValueType.DWord ? RegistryValueKind.DWord : RegistryValueKind.String);

        public IRegistryKey? CreateSubKey(string subKey, bool writable = false)
        {
            var key = _key.CreateSubKey(subKey, writable);
            return key == null ? null : new Win32RegistryKey(key);
        }

        public void DeleteSubKeyTree(string subKey, bool throwOnMissingSubKey = true) =>
            _key.DeleteSubKeyTree(subKey, throwOnMissingSubKey);

        public void DeleteValue(string name, bool throwOnMissingValue = true) =>
            _key.DeleteValue(name, throwOnMissingValue);

        public void Dispose() => _key.Dispose();
    }
}
