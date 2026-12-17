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

namespace Fujify.Services
{
    /// <summary>Registry root key addressed by the abstraction.</summary>
    internal enum RegistryRoot
    {
        CurrentUser,
        LocalMachine,
        ClassesRoot
    }

    /// <summary>Registry value type written by the abstraction.</summary>
    internal enum RegistryValueType
    {
        String,
        DWord
    }

    /// <summary>
    /// Minimal registry surface used by <see cref="WindowsContextMenuService"/>.
    /// Production uses <see cref="Win32RegistryProvider"/>; tests substitute an
    /// in-memory implementation so they never read or modify the real registry.
    /// </summary>
    internal interface IRegistryProvider
    {
        /// <summary>Opens an existing key, or returns <c>null</c> when it does not exist.</summary>
        IRegistryKey? OpenSubKey(RegistryRoot root, string name, bool writable = false);

        /// <summary>Creates a key (and its parents) and returns it, or <c>null</c> when access is denied.</summary>
        IRegistryKey? CreateSubKey(RegistryRoot root, string name, bool writable = true);

        /// <summary>Deletes a key and its whole subtree.</summary>
        void DeleteSubKeyTree(RegistryRoot root, string subKey, bool throwOnMissingSubKey = true);
    }

    /// <summary>
    /// Minimal writable registry key surface used by the context-menu service.
    /// </summary>
    internal interface IRegistryKey : IDisposable
    {
        /// <summary>Reads a value; a <c>null</c> name addresses the key's default value.</summary>
        object? GetValue(string? name);

        void SetValue(string? name, object value);

        void SetValue(string? name, object value, RegistryValueType valueType);

        IRegistryKey? CreateSubKey(string subKey, bool writable = false);

        void DeleteSubKeyTree(string subKey, bool throwOnMissingSubKey = true);

        void DeleteValue(string name, bool throwOnMissingValue = true);
    }
}
