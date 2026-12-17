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
using Avalonia.Controls;
using Avalonia.Threading;
using Fujify.Services;

namespace Fujify.Controls
{
    /// <summary>
    /// Shows <see cref="UserAlerts"/> warnings as a queued, auto-hiding toast. One
    /// host lives in each window root; it subscribes only while attached and
    /// marshals alerts raised on worker threads (settings/catalog saves) onto the
    /// UI thread.
    /// </summary>
    public partial class WarningToastHost : UserControl
    {
        /// <summary>How long one warning stays visible before the next one shows.</summary>
        public static readonly TimeSpan DisplayDuration = TimeSpan.FromSeconds(6);

        private readonly Queue<string> _pending = new();
        private readonly DispatcherTimer _hideTimer;
        private bool _subscribed;

        public WarningToastHost()
        {
            InitializeComponent();
            _hideTimer = new DispatcherTimer { Interval = DisplayDuration };
            _hideTimer.Tick += (_, _) => HideCurrent();
            AttachedToVisualTree += (_, _) => Subscribe();
            DetachedFromVisualTree += (_, _) => Unsubscribe();
        }

        internal string CurrentMessage => ToastText.Text ?? string.Empty;

        internal int PendingCount => _pending.Count;

        private void Subscribe()
        {
            if (_subscribed)
            {
                return;
            }
            _subscribed = true;
            UserAlerts.Raised += OnAlert;
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
            {
                return;
            }
            _subscribed = false;
            UserAlerts.Raised -= OnAlert;
            _hideTimer.Stop();
            _pending.Clear();
            ToastCard.IsVisible = false;
            ToastText.Text = string.Empty;
        }

        private void OnAlert(UserAlert alert)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Show(alert.Message);
            }
            else
            {
                Dispatcher.UIThread.Post(() => Show(alert.Message));
            }
        }

        internal void Show(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            if (ToastCard.IsVisible)
            {
                // Keep the queue short and never repeat what is already showing.
                if (ToastText.Text == message || _pending.Contains(message))
                {
                    return;
                }
                _pending.Enqueue(message);
                return;
            }

            ToastText.Text = message;
            ToastCard.IsVisible = true;
            _hideTimer.Stop();
            _hideTimer.Start();
        }

        internal void HideCurrent()
        {
            _hideTimer.Stop();
            if (_pending.Count > 0)
            {
                ToastText.Text = _pending.Dequeue();
                _hideTimer.Start();
            }
            else
            {
                ToastText.Text = string.Empty;
                ToastCard.IsVisible = false;
            }
        }
    }
}
