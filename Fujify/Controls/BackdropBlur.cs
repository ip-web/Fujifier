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
using Avalonia;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Fujify.Controls
{
    /// <summary>
    /// Opt-in native backdrop blur for overlay surfaces (Avalonia 12.2
    /// backdrop effects). Attached to a visual, it applies a
    /// <see cref="BlurEffect"/> to that visual's backdrop only when the policy
    /// allows it: the user setting is on, the system is not in high contrast,
    /// and the target neither contains nor overlaps a live image surface
    /// (viewport, histogram/scopes, camera preview) marked with
    /// <see cref="BlocksProperty"/>.
    ///
    /// Unsupported renderers are a silent no-op in Avalonia, so every target
    /// keeps its translucent tint brush: the blur is never required for
    /// legibility. Rounded corners are clipped by the target's own clip, not by
    /// the effect, so targets should keep their corner radius on the element
    /// that clips them.
    /// </summary>
    public static class BackdropBlur
    {
        private static readonly List<WeakReference<Visual>> Targets = new();
        private static readonly List<WeakReference<Visual>> Blockers = new();

        private static bool _userEnabled = DefaultEnabled;
        private static bool _isEnabled = DefaultEnabled;
        private static bool? _userSetting;
        private static bool? _highContrastOverride;

        /// <summary>Backdrop blur is on by default on desktop and off on mobile
        /// until the GPU cost is measured there.</summary>
        public static bool DefaultEnabled =>
            !(OperatingSystem.IsAndroid() || OperatingSystem.IsIOS());

        /// <summary>True when the policy currently allows backdrop blur.</summary>
        public static bool IsEnabled => _isEnabled;

        public static readonly AttachedProperty<bool> EnabledProperty =
            AvaloniaProperty.RegisterAttached<Visual, bool>("Enabled", typeof(BackdropBlur));

        public static readonly AttachedProperty<double> RadiusProperty =
            AvaloniaProperty.RegisterAttached<Visual, double>("Radius", typeof(BackdropBlur), 18.0);

        /// <summary>Marks a visual whose area is a live image surface (viewport,
        /// histogram/scopes, camera preview) where backdrop blur must never
        /// sample. Any blur target inside it or overlapping it is disabled.</summary>
        public static readonly AttachedProperty<bool> BlocksProperty =
            AvaloniaProperty.RegisterAttached<Visual, bool>("Blocks", typeof(BackdropBlur));

        static BackdropBlur()
        {
            EnabledProperty.Changed.AddClassHandler<Visual>(static (visual, _) => OnTargetPropertyChanged(visual));
            RadiusProperty.Changed.AddClassHandler<Visual>(static (visual, _) => OnTargetPropertyChanged(visual));
            BlocksProperty.Changed.AddClassHandler<Visual>(static (visual, _) => OnBlockPropertyChanged(visual));
        }

        public static bool GetEnabled(Visual visual) => visual.GetValue(EnabledProperty);

        public static void SetEnabled(Visual visual, bool value) => visual.SetValue(EnabledProperty, value);

        public static double GetRadius(Visual visual) => visual.GetValue(RadiusProperty);

        public static void SetRadius(Visual visual, double value) => visual.SetValue(RadiusProperty, value);

        public static bool GetBlocks(Visual visual) => visual.GetValue(BlocksProperty);

        public static void SetBlocks(Visual visual, bool value) => visual.SetValue(BlocksProperty, value);

        /// <summary>Resolves the global switch from the persisted user setting
        /// (null = platform default) and the system high-contrast preference,
        /// then re-applies every registered target.</summary>
        public static void Configure(bool? userSetting)
        {
            _userSetting = userSetting;
            _userEnabled = userSetting ?? DefaultEnabled;
            bool highContrast = _highContrastOverride ?? ReadHighContrast();
            bool next = _userEnabled && !highContrast;
            if (next == _isEnabled)
            {
                return;
            }

            _isEnabled = next;
            ReapplyAll();
        }

        /// <summary>Test hook: simulates the system high-contrast preference
        /// (null restores the real platform value).</summary>
        internal static void SetHighContrastForTests(bool? highContrast)
        {
            _highContrastOverride = highContrast;
            Configure(_userSetting);
        }

        private static bool ReadHighContrast()
        {
            try
            {
                return Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference
                    == Avalonia.Platform.ColorContrastPreference.High;
            }
            catch
            {
                return false;
            }
        }

        private static void OnTargetPropertyChanged(Visual visual)
        {
            if (GetEnabled(visual))
            {
                Register(Targets, visual);
                WatchBounds(visual, Apply);
            }
            else
            {
                Unregister(Targets, visual);
            }

            Apply(visual);
        }

        private static void OnBlockPropertyChanged(Visual visual)
        {
            if (GetBlocks(visual))
            {
                Register(Blockers, visual);
                WatchBounds(visual, static changed =>
                {
                    // The handler stays subscribed after Blocks is cleared, so
                    // re-check instead of trusting the registration.
                    if (GetBlocks(changed))
                    {
                        ReapplyAll();
                    }
                });
            }
            else
            {
                Unregister(Blockers, visual);
            }

            ReapplyAll();
        }

        private static void WatchBounds(Visual visual, Action<Visual> onBoundsChanged)
        {
            // Bounds changes cover both size and position changes; a laid-out
            // overlay then re-evaluates its overlap with live image surfaces.
            visual.PropertyChanged += (sender, e) =>
            {
                if (e.Property == Visual.BoundsProperty && sender is Visual changed)
                {
                    onBoundsChanged(changed);
                }
            };
        }

        private static void Apply(Visual target)
        {
            if (!GetEnabled(target) || !_isEnabled || IsBlocked(target))
            {
                Clear(target);
                return;
            }

            double radius = Math.Clamp(GetRadius(target), 0.0, 60.0);
            if (radius <= 0)
            {
                Clear(target);
                return;
            }

            if (target.BackdropEffect is BlurEffect current &&
                Math.Abs(current.Radius - radius) < 0.01)
            {
                return;
            }

            target.BackdropEffectBoundsSource = BackdropEffectBoundsSource.Layout;
            target.BackdropEffect = new BlurEffect { Radius = radius };
        }

        private static void Clear(Visual target)
        {
            if (target.BackdropEffect != null)
            {
                target.BackdropEffect = null;
            }
        }

        private static bool IsBlocked(Visual target)
        {
            for (Visual? parent = target.GetVisualParent(); parent != null; parent = parent.GetVisualParent())
            {
                if (GetBlocks(parent) && parent.IsEffectivelyVisible)
                {
                    return true;
                }
            }

            Visual root = GetVisualRoot(target);
            if (!TryGetRect(target, out Rect targetRect))
            {
                return false;
            }

            foreach (Visual blocker in Snapshot(Blockers))
            {
                if (ReferenceEquals(blocker, target) || !ReferenceEquals(GetVisualRoot(blocker), root))
                {
                    continue;
                }

                if (TryGetRect(blocker, out Rect blockerRect) && blockerRect.Intersects(targetRect))
                {
                    return true;
                }
            }

            return false;
        }

        private static Visual GetVisualRoot(Visual visual)
        {
            Visual root = visual;
            while (root.GetVisualParent() is { } parent)
            {
                root = parent;
            }

            return root;
        }

        private static bool TryGetRect(Visual visual, out Rect rect)
        {
            rect = default;
            if (!visual.IsEffectivelyVisible || visual.Bounds.Width <= 0 || visual.Bounds.Height <= 0)
            {
                return false;
            }

            // TransformedBounds carries the full local-to-global transform, so a
            // rotated or scaled live-image surface (camera HUD, render-transformed
            // viewport) yields its real axis-aligned box instead of the raw layout
            // rect placed at a transformed origin.
            if (visual.GetTransformedBounds() is not { } transformed)
            {
                return false;
            }

            rect = transformed.Bounds.TransformToAABB(transformed.Transform);
            return true;
        }

        private static void Register(List<WeakReference<Visual>> list, Visual visual)
        {
            foreach (WeakReference<Visual> reference in list)
            {
                if (reference.TryGetTarget(out Visual? existing) && ReferenceEquals(existing, visual))
                {
                    return;
                }
            }

            list.Add(new WeakReference<Visual>(visual));
        }

        private static void Unregister(List<WeakReference<Visual>> list, Visual visual)
        {
            list.RemoveAll(reference =>
                !reference.TryGetTarget(out Visual? existing) || ReferenceEquals(existing, visual));
        }

        private static List<Visual> Snapshot(List<WeakReference<Visual>> list)
        {
            var alive = new List<Visual>(list.Count);
            list.RemoveAll(reference =>
            {
                if (reference.TryGetTarget(out Visual? visual))
                {
                    alive.Add(visual);
                    return false;
                }

                return true;
            });
            return alive;
        }

        private static void ReapplyAll()
        {
            foreach (Visual target in Snapshot(Targets))
            {
                Apply(target);
            }
        }
    }
}
