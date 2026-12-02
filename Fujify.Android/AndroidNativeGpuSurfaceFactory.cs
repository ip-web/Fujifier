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
using Android.Graphics;
using Android.Runtime;
using Android.Views;
using Avalonia.Android;
using Avalonia.Platform;
using Fujify.Controls;

namespace Fujify.Android
{
    internal sealed class AndroidNativeGpuSurfaceFactory : INativeGpuAndroidSurfaceFactory
    {
        [DllImport("libandroid.so")]
        private static extern IntPtr ANativeWindow_fromSurface(IntPtr env, IntPtr surface);

        [DllImport("libandroid.so")]
        private static extern void ANativeWindow_release(IntPtr window);

        private sealed class Callback : Java.Lang.Object, ISurfaceHolderCallback
        {
            private readonly Action<IntPtr, int, int> _onReady;
            private readonly Action<int, int> _onResized;
            private readonly Action _onDestroyed;
            private IntPtr _aNativeWindow;

            public Callback(Action<IntPtr, int, int> onReady, Action<int, int> onResized, Action onDestroyed)
            {
                _onReady = onReady;
                _onResized = onResized;
                _onDestroyed = onDestroyed;
            }

            public void SurfaceCreated(ISurfaceHolder holder)
            {
                ReleaseWindow();
                var surface = holder.Surface;
                if (surface == null || !surface.IsValid) return;
                _aNativeWindow = ANativeWindow_fromSurface(JNIEnv.Handle, surface.Handle);
                if (_aNativeWindow != IntPtr.Zero)
                {
                    var rect = holder.SurfaceFrame;
                    int w = Math.Max(1, rect?.Width() ?? 1);
                    int h = Math.Max(1, rect?.Height() ?? 1);
                    _onReady(_aNativeWindow, w, h);
                }
            }

            public void SurfaceChanged(ISurfaceHolder holder, Format format, int width, int height)
            {
                if (_aNativeWindow == IntPtr.Zero)
                {
                    var surface = holder.Surface;
                    if (surface != null && surface.IsValid)
                    {
                        _aNativeWindow = ANativeWindow_fromSurface(JNIEnv.Handle, surface.Handle);
                        if (_aNativeWindow != IntPtr.Zero)
                        {
                            _onReady(_aNativeWindow, Math.Max(1, width), Math.Max(1, height));
                            return;
                        }
                    }
                }
                _onResized(Math.Max(1, width), Math.Max(1, height));
            }

            public void SurfaceDestroyed(ISurfaceHolder holder)
            {
                _onDestroyed();
                ReleaseWindow();
            }

            public void ReleaseWindow()
            {
                if (_aNativeWindow != IntPtr.Zero)
                {
                    ANativeWindow_release(_aNativeWindow);
                    _aNativeWindow = IntPtr.Zero;
                }
            }
        }

        public IPlatformHandle CreateAndroidSurface(
            IPlatformHandle parent,
            Action<IntPtr, int, int> onSurfaceReady,
            Action<int, int> onSurfaceResized,
            Action onSurfaceDestroyed)
        {
            var activity = MainActivity.Instance;
            if (activity == null)
            {
                return new PlatformHandle(IntPtr.Zero, "AndroidView");
            }

            var view = new SurfaceView(activity);
            view.Enabled = false;
            view.Focusable = false;
            view.FocusableInTouchMode = false;
            view.Clickable = false;
            view.SetZOrderMediaOverlay(true);
            var cb = new Callback(onSurfaceReady, onSurfaceResized, onSurfaceDestroyed);
            view.Tag = cb;
            view.Holder?.AddCallback(cb);
            return new AndroidViewControlHandle(view);
        }

        public void DestroyAndroidSurface(IPlatformHandle handle)
        {
            if (handle is AndroidViewControlHandle androidHandle && androidHandle.View is SurfaceView sv)
            {
                if (sv.Tag is Callback cb)
                {
                    sv.Holder?.RemoveCallback(cb);
                    cb.ReleaseWindow();
                }
            }
        }
    }
}
