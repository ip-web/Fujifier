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
using Fujify.Services;

namespace Fujify.Tests
{
    /// <summary>
    /// In-memory <see cref="IRegistryProvider"/> so registry tests exercise the real
    /// service code without reading or modifying the machine's registry.
    /// </summary>
    internal sealed class InMemoryRegistryProvider : IRegistryProvider
    {
        private readonly Dictionary<RegistryRoot, InMemoryRegistryKey> _roots = new()
        {
            [RegistryRoot.CurrentUser] = new InMemoryRegistryKey(),
            [RegistryRoot.LocalMachine] = new InMemoryRegistryKey(),
            [RegistryRoot.ClassesRoot] = new InMemoryRegistryKey(),
        };

        public InMemoryRegistryKey Root(RegistryRoot root) => _roots[root];

        public InMemoryRegistryKey? FindKey(RegistryRoot root, string path) => Root(root).Find(path);

        public object? GetValue(RegistryRoot root, string keyPath, string? valueName) =>
            FindKey(root, keyPath)?.GetValue(valueName);

        public RegistryValueType? GetValueType(RegistryRoot root, string keyPath, string valueName) =>
            FindKey(root, keyPath)?.GetValueType(valueName);

        public IRegistryKey? OpenSubKey(RegistryRoot root, string name, bool writable = false) =>
            FindKey(root, name);

        public IRegistryKey? CreateSubKey(RegistryRoot root, string name, bool writable = true) =>
            Root(root).CreateKey(name);

        public void DeleteSubKeyTree(RegistryRoot root, string subKey, bool throwOnMissingSubKey = true) =>
            Root(root).DeleteKeyTree(subKey, throwOnMissingSubKey);
    }

    /// <summary>One in-memory registry key: nested subkeys plus named values and their types.</summary>
    internal sealed class InMemoryRegistryKey : IRegistryKey
    {
        private readonly Dictionary<string, InMemoryRegistryKey> _subKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RegistryValueType> _valueTypes = new(StringComparer.OrdinalIgnoreCase);

        // The default value is addressed by null or "" in the real registry.
        private static string NormalizeName(string? name) => name ?? string.Empty;

        public int SubKeyCount => _subKeys.Count;

        public int ValueCount => _values.Count;

        public InMemoryRegistryKey? Find(string path)
        {
            var current = this;
            foreach (var part in SplitPath(path))
            {
                if (!current._subKeys.TryGetValue(part, out var next)) return null;
                current = next;
            }
            return current;
        }

        public InMemoryRegistryKey CreateKey(string path)
        {
            var current = this;
            foreach (var part in SplitPath(path))
            {
                if (!current._subKeys.TryGetValue(part, out var next))
                {
                    next = new InMemoryRegistryKey();
                    current._subKeys[part] = next;
                }
                current = next;
            }
            return current;
        }

        public bool DeleteKeyTree(string path, bool throwOnMissing)
        {
            var parts = SplitPath(path);
            if (parts.Length == 0) return false;

            var parent = Find(string.Join('\\', parts[..^1]));
            if (parent == null || !parent._subKeys.ContainsKey(parts[^1]))
            {
                if (throwOnMissing) throw new ArgumentException($"The registry key '{path}' does not exist.");
                return false;
            }
            return parent._subKeys.Remove(parts[^1]);
        }

        public object? GetValue(string? name) =>
            _values.TryGetValue(NormalizeName(name), out var value) ? value : null;

        public RegistryValueType? GetValueType(string? name) =>
            _valueTypes.TryGetValue(NormalizeName(name), out var type) ? type : null;

        public void SetValue(string? name, object value)
        {
            string key = NormalizeName(name);
            _values[key] = value;
            _valueTypes[key] = InferType(value);
        }

        public void SetValue(string? name, object value, RegistryValueType valueType)
        {
            string key = NormalizeName(name);
            _values[key] = value;
            _valueTypes[key] = valueType;
        }

        public IRegistryKey? CreateSubKey(string subKey, bool writable = false) => CreateKey(subKey);

        public void DeleteSubKeyTree(string subKey, bool throwOnMissingSubKey = true) =>
            DeleteKeyTree(subKey, throwOnMissingSubKey);

        public void DeleteValue(string name, bool throwOnMissingValue = true)
        {
            string key = NormalizeName(name);
            if (!_values.Remove(key))
            {
                if (throwOnMissingValue) throw new ArgumentException($"The registry value '{key}' does not exist.");
                return;
            }
            _valueTypes.Remove(key);
        }

        // Keys returned by the provider are tree nodes shared between callers, so
        // disposing a handle must not invalidate the node.
        public void Dispose() { }

        private static string[] SplitPath(string path) =>
            path.Split('\\', StringSplitOptions.RemoveEmptyEntries);

        private static RegistryValueType InferType(object value) => value switch
        {
            int => RegistryValueType.DWord,
            _ => RegistryValueType.String
        };
    }

    /// <summary>
    /// Swaps <see cref="WindowsContextMenuService.Provider"/> for an in-memory registry
    /// for the lifetime of the scope and restores the previous provider on dispose.
    /// </summary>
    internal sealed class RegistryTestScope : IDisposable
    {
        private readonly IRegistryProvider _previous;

        public RegistryTestScope()
        {
            _previous = WindowsContextMenuService.Provider;
            Registry = new InMemoryRegistryProvider();
            WindowsContextMenuService.Provider = Registry;
        }

        public InMemoryRegistryProvider Registry { get; }

        public void Dispose() => WindowsContextMenuService.Provider = _previous;
    }
}
