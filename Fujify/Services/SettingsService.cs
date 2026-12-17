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
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fujify.Services
{
    public class SettingsService : ISettingsService
    {
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            Converters = { new TolerantNullableEnumConverter<ViewportRenderingPreference>() }
        };

        /// <summary>
        /// Reads a nullable enum from a string (or number) and returns null for values this
        /// build does not know. A settings file written by a newer release, or edited by
        /// hand, must not make the whole document unreadable.
        /// </summary>
        private sealed class TolerantNullableEnumConverter<TEnum> : JsonConverter<TEnum?> where TEnum : struct, Enum
        {
            public override TEnum? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.Null:
                        return null;
                    case JsonTokenType.String:
                        string? text = reader.GetString();
                        if (!string.IsNullOrWhiteSpace(text) &&
                            Enum.TryParse<TEnum>(text, ignoreCase: true, out var value) &&
                            Enum.IsDefined(value))
                        {
                            return value;
                        }
                        return null;
                    case JsonTokenType.Number:
                        if (reader.TryGetInt32(out int number) &&
                            Enum.IsDefined(typeof(TEnum), number))
                        {
                            return (TEnum)Enum.ToObject(typeof(TEnum), number);
                        }
                        return null;
                    default:
                        reader.Skip();
                        return null;
                }
            }

            public override void Write(Utf8JsonWriter writer, TEnum? value, JsonSerializerOptions options)
            {
                if (value.HasValue)
                {
                    writer.WriteStringValue(value.Value.ToString());
                }
                else
                {
                    writer.WriteNullValue();
                }
            }
        }

        private static readonly Dictionary<string, PropertyInfo> SettingsProperties = CreateSettingsPropertyMap();

        private static Dictionary<string, PropertyInfo> CreateSettingsPropertyMap()
        {
            var map = new Dictionary<string, PropertyInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (PropertyInfo property in typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var ignore = property.GetCustomAttribute<JsonIgnoreAttribute>();
                if (ignore != null && ignore.Condition == JsonIgnoreCondition.Always)
                {
                    continue;
                }
                map[property.Name] = property;
            }
            return map;
        }

        private readonly object _ioLock = new();
        private readonly object _saveLock = new();
        private readonly string _settingsFilePath;
        private readonly TimeSpan _saveDebounceDelay;
        private AppSettings _settings;
        private IDisposable? _pendingSaveHandle;
        private int _saveGeneration;
        private bool _savePending;
        private static SettingsService? _shared;

        /// <summary>
        /// The one in-process instance wired by the application at startup. Secondary
        /// call sites (dialogs, gallery) resolve it instead of constructing another
        /// service that would load and save the same file behind its own lock. It stays
        /// null in tests and hosts that never wire it, so isolated custom-path
        /// instances keep their own state.
        /// </summary>
        public static SettingsService? Shared
        {
            get => _shared;
            set => _shared = value;
        }

        public AppSettings Settings => _settings;

        public string SettingsFilePath => _settingsFilePath;

        /// <summary>
        /// Test seam for the debounce timer. Production leaves this null and uses a
        /// <see cref="Avalonia.Threading.DispatcherTimer"/> on the UI thread.
        /// </summary>
        internal Func<TimeSpan, Action, IDisposable>? SaveScheduler { get; set; }

        /// <summary>True while a debounced save has been scheduled but not written yet.</summary>
        internal bool HasPendingSave
        {
            get
            {
                lock (_saveLock)
                {
                    return _savePending;
                }
            }
        }

        public SettingsService(string? customPath = null, TimeSpan? saveDebounceDelay = null)
        {
            _saveDebounceDelay = saveDebounceDelay ?? TimeSpan.FromMilliseconds(400);
            if (!string.IsNullOrEmpty(customPath))
            {
                _settingsFilePath = customPath;
            }
            else
            {
                string folder = GetDefaultSettingsDirectory();
                try { Directory.CreateDirectory(folder); } catch { }
                _settingsFilePath = Path.Combine(folder, "settings.json");
            }

            _settings = new AppSettings();
            Load();
        }

        public static string GetDefaultSettingsDirectory()
        {
            string appData = OperatingSystem.IsIOS() || OperatingSystem.IsAndroid()
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            if (string.IsNullOrWhiteSpace(appData) || !Directory.Exists(appData))
            {
                appData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }

            if (string.IsNullOrWhiteSpace(appData) || !Directory.Exists(appData))
            {
                appData = AppDomain.CurrentDomain.BaseDirectory;
            }

            return Path.Combine(appData, "Fujifier");
        }

        private IEnumerable<string> GetCandidateSettingsPaths()
        {
            var candidates = new List<string>();

            // 1. Primary path
            candidates.Add(_settingsFilePath);

            // 2. Backup file in the same directory
            candidates.Add(_settingsFilePath + ".bak");

            // 3. Temporary file (in case application was terminated during save)
            candidates.Add(_settingsFilePath + ".tmp");

            // If a custom path was specified for testing, don't query global user directories
            string primaryDir = Path.GetDirectoryName(_settingsFilePath) ?? string.Empty;
            string defaultDir = GetDefaultSettingsDirectory();
            bool isCustomTestPath = !string.IsNullOrEmpty(_settingsFilePath) &&
                                   !primaryDir.StartsWith(defaultDir, StringComparison.OrdinalIgnoreCase) &&
                                   primaryDir.Contains(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

            if (isCustomTestPath)
            {
                return candidates;
            }

            // 4. LocalApplicationData mirror (resilient against roaming profile cleanup or installer elevation)
            try
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localApp))
                {
                    candidates.Add(Path.Combine(localApp, "Fujifier", "settings.json"));
                    candidates.Add(Path.Combine(localApp, "Fujifier", "settings.json.bak"));
                }
            }
            catch { }

            // 5. UserProfile hidden directory mirror (~/.fujifier/settings.json)
            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile))
                {
                    candidates.Add(Path.Combine(userProfile, ".fujifier", "settings.json"));
                }
            }
            catch { }

            // 6. Legacy Fujify folder in ApplicationData (Fujify -> Fujifier migration)
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrWhiteSpace(appData))
                {
                    candidates.Add(Path.Combine(appData, "Fujify", "settings.json"));
                }
            }
            catch { }

            // 7. Legacy Fujify folder in LocalApplicationData
            try
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localApp))
                {
                    candidates.Add(Path.Combine(localApp, "Fujify", "settings.json"));
                }
            }
            catch { }

            // 8. Portable directory next to Fujifier.exe
            try
            {
                string appDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrWhiteSpace(appDir))
                {
                    candidates.Add(Path.Combine(appDir, "settings.json"));
                }
            }
            catch { }

            return candidates;
        }

        public void Load()
        {
            lock (_ioLock)
            {
                LoadInternal();
            }
        }

        private void LoadInternal()
        {
            AppSettings? loadedSettings = null;
            string? loadedSourcePath = null;
            bool primaryFileWasCorrupt = false;

            foreach (var candidatePath in GetCandidateSettingsPaths())
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(candidatePath) || !File.Exists(candidatePath))
                    {
                        continue;
                    }

                    var fileInfo = new FileInfo(candidatePath);
                    if (fileInfo.Length == 0)
                    {
                        continue;
                    }

                    string json = File.ReadAllText(candidatePath);
                    if (string.IsNullOrWhiteSpace(json))
                    {
                        continue;
                    }

                    var parsed = DeserializeSettingsTolerant(json);
                    if (parsed != null)
                    {
                        MigrateLegacyViewportRendering(json, parsed);
                        MigrateLegacyCameraFlash(json, parsed);
                        loadedSettings = parsed;
                        loadedSourcePath = candidatePath;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Settings", $"Failed to load candidate '{candidatePath}'", ex);
                    if (string.Equals(candidatePath, _settingsFilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        primaryFileWasCorrupt = true;
                    }
                }
            }

            if (loadedSettings != null)
            {
                _settings = loadedSettings;

                // If loaded from a fallback/backup or legacy path, restore it to the primary path
                if (loadedSourcePath != null && !string.Equals(Path.GetFullPath(loadedSourcePath), Path.GetFullPath(_settingsFilePath), StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Save();
                    }
                    catch { }
                }
            }
            else
            {
                // Preserve corrupted file for recovery instead of silently wiping it
                if (primaryFileWasCorrupt && File.Exists(_settingsFilePath))
                {
                    try
                    {
                        string corruptBackup = _settingsFilePath + $".corrupt_{DateTime.UtcNow:yyyyMMddHHmmss}";
                        File.Copy(_settingsFilePath, corruptBackup, overwrite: true);
                    }
                    catch { }
                }

                _settings = new AppSettings();
            }
        }

        /// <summary>
        /// Deserializes the settings object one top-level property at a time. A wrong-typed
        /// property (for example <c>"WindowWidth": "wide"</c>) or an unknown enum value only
        /// falls back to the default for that property; every other valid setting, including
        /// license state and library folders, is kept. Malformed JSON still throws so the
        /// existing backup/corrupt-file recovery in <see cref="LoadInternal"/> can run.
        /// </summary>
        private static AppSettings DeserializeSettingsTolerant(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("Settings JSON root must be an object.");
            }

            var settings = new AppSettings();
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!SettingsProperties.TryGetValue(property.Name, out PropertyInfo? target))
                {
                    continue;
                }

                try
                {
                    string singleJson = "{" + JsonSerializer.Serialize(property.Name) + ":" +
                                        property.Value.GetRawText() + "}";
                    AppSettings? partial = JsonSerializer.Deserialize<AppSettings>(singleJson, SerializerOptions);
                    if (partial != null)
                    {
                        target.SetValue(settings, target.GetValue(partial));
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Settings", $"Ignoring invalid value for '{property.Name}'", ex);
                }
            }

            return settings;
        }

        private static void MigrateLegacyViewportRendering(string json, AppSettings settings)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return;
                }

                bool hasCurrentSetting = false;
                bool legacyHost = false;
                bool legacyTwoPass = false;
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    if (property.Name.Equals("ViewportRendering", StringComparison.OrdinalIgnoreCase))
                    {
                        hasCurrentSetting = true;
                    }
                    else if (property.Name.Equals("EditorViewportHost", StringComparison.OrdinalIgnoreCase))
                    {
                        legacyHost = property.Value.ValueKind == JsonValueKind.True;
                    }
                    else if (property.Name.Equals("EditorViewportHostTwoPass", StringComparison.OrdinalIgnoreCase))
                    {
                        legacyTwoPass = property.Value.ValueKind == JsonValueKind.True;
                    }
                }

                if (!hasCurrentSetting && legacyHost)
                {
                    settings.ViewportRendering = ViewportRenderingPreference.Auto;
                    settings.LegacyViewportTwoPass = legacyTwoPass;
                }
                // A legacy "EditorViewportHost": false (or an absent key)
                // stays null: the old false meant the user never enabled the
                // host, so it is "never chosen" and follows the platform
                // default rather than pinning CPU.
            }
            catch (JsonException)
            {
                // The outer loader already treats malformed JSON as a bad
                // candidate; this helper only adds the old-boolean migration.
            }
        }

        /// <summary>
        /// Maps the pre-FlashMode camera defaults to the three-way string. A settings file with
        /// <c>Camera.Flash = true</c> and no <c>FlashMode</c> property loads as "On"; files that
        /// already carry a FlashMode (including "Off") are left untouched.
        /// </summary>
        private static void MigrateLegacyCameraFlash(string json, AppSettings settings)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return;
                }

                bool hasCamera = false;
                JsonElement camera = default;
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    if (property.Name.Equals("Camera", StringComparison.OrdinalIgnoreCase) &&
                        property.Value.ValueKind == JsonValueKind.Object)
                    {
                        camera = property.Value;
                        hasCamera = true;
                        break;
                    }
                }
                if (!hasCamera)
                {
                    return;
                }

                bool hasFlashMode = false;
                bool legacyFlash = false;
                foreach (JsonProperty property in camera.EnumerateObject())
                {
                    if (property.Name.Equals("FlashMode", StringComparison.OrdinalIgnoreCase))
                    {
                        hasFlashMode = true;
                    }
                    else if (property.Name.Equals("Flash", StringComparison.OrdinalIgnoreCase))
                    {
                        legacyFlash = property.Value.ValueKind == JsonValueKind.True;
                    }
                }

                if (!hasFlashMode && legacyFlash && settings.Camera != null)
                {
                    settings.Camera.FlashMode = "On";
                }
            }
            catch (JsonException)
            {
                // Same contract as the viewport migration: malformed JSON is handled by LoadInternal.
            }
        }

        public void Save()
        {
            CancelPendingSave();
            SaveNow();
        }

        /// <summary>
        /// Coalesces a burst of settings changes into one write after
        /// <see cref="_saveDebounceDelay"/>. The timer needs a UI thread, so
        /// background callers and plain (non-Avalonia) hosts keep the immediate
        /// save they had before.
        /// </summary>
        public void SaveDebounced()
        {
            Func<TimeSpan, Action, IDisposable>? scheduler = SaveScheduler;
            if (scheduler == null)
            {
                if (Avalonia.Application.Current == null ||
                    !Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                {
                    Save();
                    return;
                }
                scheduler = ScheduleOnDispatcher;
            }

            int generation;
            lock (_saveLock)
            {
                _savePending = true;
                generation = ++_saveGeneration;
                _pendingSaveHandle?.Dispose();
                _pendingSaveHandle = null;
            }

            IDisposable handle = scheduler(
                _saveDebounceDelay,
                () => CompleteDebouncedSave(generation));

            lock (_saveLock)
            {
                if (generation != _saveGeneration || !_savePending)
                {
                    handle.Dispose();
                    return;
                }
                _pendingSaveHandle = handle;
            }
        }

        /// <summary>Writes a pending debounced save now; a no-op when nothing is pending.</summary>
        public void FlushPendingSave()
        {
            bool pending;
            IDisposable? handle;
            lock (_saveLock)
            {
                _saveGeneration++;
                pending = _savePending;
                _savePending = false;
                handle = _pendingSaveHandle;
                _pendingSaveHandle = null;
            }
            handle?.Dispose();
            if (pending)
            {
                SaveNow();
            }
        }

        private void CompleteDebouncedSave(int generation)
        {
            lock (_saveLock)
            {
                if (!_savePending || generation != _saveGeneration)
                {
                    return;
                }
                _savePending = false;
                _pendingSaveHandle?.Dispose();
                _pendingSaveHandle = null;
            }
            SaveNow();
        }

        private void CancelPendingSave()
        {
            IDisposable? handle;
            lock (_saveLock)
            {
                _saveGeneration++;
                _savePending = false;
                handle = _pendingSaveHandle;
                _pendingSaveHandle = null;
            }
            handle?.Dispose();
        }

        private void SaveNow()
        {
            lock (_ioLock)
            {
                SaveInternal();
            }
        }

        private static IDisposable ScheduleOnDispatcher(TimeSpan delay, Action callback)
        {
            var timer = new Avalonia.Threading.DispatcherTimer { Interval = delay };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                callback();
            };
            timer.Start();
            return new DispatcherTimerHandle(timer);
        }

        private sealed class DispatcherTimerHandle : IDisposable
        {
            private readonly Avalonia.Threading.DispatcherTimer _timer;

            public DispatcherTimerHandle(Avalonia.Threading.DispatcherTimer timer)
            {
                _timer = timer;
            }

            public void Dispose()
            {
                if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                {
                    _timer.Stop();
                }
                else
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(_timer.Stop);
                }
            }
        }

        private void SaveInternal()
        {
            string tempPath = _settingsFilePath + ".tmp";
            try
            {
                string json = JsonSerializer.Serialize(_settings, SerializerOptions);
                string? primaryDir = Path.GetDirectoryName(_settingsFilePath);
                if (!string.IsNullOrEmpty(primaryDir) && !Directory.Exists(primaryDir))
                {
                    Directory.CreateDirectory(primaryDir);
                }

                string bakPath = _settingsFilePath + ".bak";

                // 1. Write to temporary file and flush the data to disk before the rename.
                // Without the flush a power loss can leave the renamed file zero-length or
                // truncated even though the directory entry for the new name survived.
                WriteAllTextDurable(tempPath, json);

                // 2. Backup previous valid settings file
                if (File.Exists(_settingsFilePath))
                {
                    try
                    {
                        var info = new FileInfo(_settingsFilePath);
                        if (info.Length > 0)
                        {
                            File.Copy(_settingsFilePath, bakPath, overwrite: true);
                        }
                    }
                    catch { }
                }

                // 3. Atomically commit temp file to primary settings file
                File.Move(tempPath, _settingsFilePath, overwrite: true);
                RestrictFilePermissionsIfUnix(_settingsFilePath);

                // If custom path (e.g. unit tests in temp directory), do not touch user directories
                bool isCustomTestPath = !string.IsNullOrEmpty(primaryDir) &&
                                       primaryDir.Contains(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

                if (!isCustomTestPath)
                {
                    // Strip transient OAuth bearer tokens from secondary backup mirrors
                    string mirrorJson = CreateRedactedMirrorJson(json);

                    // 4. Mirror to LocalApplicationData
                    try
                    {
                        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                        if (!string.IsNullOrWhiteSpace(localApp))
                        {
                            string localDir = Path.Combine(localApp, "Fujifier");
                            Directory.CreateDirectory(localDir);
                            string localPath = Path.Combine(localDir, "settings.json");
                            WriteMirrorAtomically(localPath, mirrorJson);
                            RestrictFilePermissionsIfUnix(localPath);
                        }
                    }
                    catch { }

                    // 5. Mirror to UserProfile (~/.fujifier/settings.json)
                    try
                    {
                        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                        if (!string.IsNullOrWhiteSpace(userProfile))
                        {
                            string userDir = Path.Combine(userProfile, ".fujifier");
                            Directory.CreateDirectory(userDir);
                            string userPath = Path.Combine(userDir, "settings.json");
                            WriteMirrorAtomically(userPath, mirrorJson);
                            RestrictFilePermissionsIfUnix(userPath);
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Settings", "Failed to save settings", ex);
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                UserAlerts.WarnOnce("AlertSettingsSaveFailed");
            }
        }

        private static string CreateRedactedMirrorJson(string json)
        {
            try
            {
                var clone = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
                if (clone != null)
                {
                    clone.AccessToken = null;
                    clone.RefreshToken = null;
                    clone.OfflineToken = null;
                    return JsonSerializer.Serialize(clone, SerializerOptions);
                }
            }
            catch { }
            return json;
        }

        /// <summary>
        /// Writes UTF-8 (no BOM) contents and forces them to disk before returning. Mirrors
        /// and the primary settings file use this so a rename never commits data that the
        /// OS still holds only in its write cache.
        /// </summary>
        private static void WriteAllTextDurable(string path, string contents)
        {
            byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(contents);
            using var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            });
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }

        private static void WriteMirrorAtomically(string path, string contents)
        {
            string tempPath = path + ".tmp";
            try
            {
                WriteAllTextDurable(tempPath, contents);
                File.Move(tempPath, path, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }

        private static void RestrictFilePermissionsIfUnix(string filePath)
        {
            if (OperatingSystem.IsWindows()) return;
            try
            {
                File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch { }
        }
    }
}
