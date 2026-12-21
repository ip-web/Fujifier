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
using System.Windows.Input;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Full-screen photo viewer hosted by the Library catalog (and any screen implementing
    /// <see cref="IPhotoViewerHost"/>). It pages through the host's ordered items (swipe, keyboard, buttons), decodes a viewer-sized
    /// preview, drives pinch/pan/double-tap zoom through <see cref="PhotoViewerZoomState"/>, and
    /// delegates delete, share and open-in-editor policy to the <see cref="IPhotoViewerHost"/>.
    /// </summary>
    public sealed partial class PhotoViewerViewModel : ViewModelBase
    {
        /// <summary>Viewer decode bound: large enough for pinch detail, small enough for mobile memory.</summary>
        public const int PreviewMaxDimension = 2048;

        private readonly IPhotoViewerHost _host;
        private readonly IThumbnailService _thumbnailService;

        private int _index = -1;
        private bool _isOpen;
        private IPhotoViewerItem? _currentItem;
        private bool _isInfoOpen;
        private PhotoViewerTransitionDirection _transitionDirection = PhotoViewerTransitionDirection.None;
        private int _transitionVersion;

        public PhotoViewerViewModel(IPhotoViewerHost host, IThumbnailService thumbnailService)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _thumbnailService = thumbnailService ?? throw new ArgumentNullException(nameof(thumbnailService));

            CloseCommand = new RelayCommand(Close);
            NextCommand = new RelayCommand(Next, () => CanGoNext);
            PreviousCommand = new RelayCommand(Previous, () => CanGoPrevious);
            OpenInEditorCommand = new RelayCommand(OpenInEditor, () => CanOpenInEditor);
            ShareCommand = new RelayCommand(Share, () => CanShareSelected);
            DeleteCommand = new AsyncRelayCommand(DeleteCurrentAsync, () => CurrentItem != null);
            OpenInfoCommand = new RelayCommand(OpenInfo, () => CurrentItem != null && IsOpen);
            CloseInfoCommand = new RelayCommand(CloseInfo);
        }

        public ICommand CloseCommand { get; }
        public ICommand NextCommand { get; }
        public ICommand PreviousCommand { get; }
        public ICommand OpenInEditorCommand { get; }
        public ICommand ShareCommand { get; }
        public ICommand DeleteCommand { get; }
        public ICommand OpenInfoCommand { get; }
        public ICommand CloseInfoCommand { get; }

        /// <summary>Pinch / pan / double-tap state applied by the view's render transform.</summary>
        public PhotoViewerZoomState Zoom { get; } = new();

        /// <summary>Whether the full-screen viewer is shown. The grid stays behind it.</summary>
        public bool IsOpen
        {
            get => _isOpen;
            private set
            {
                if (SetProperty(ref _isOpen, value))
                {
                    OnPropertyChanged(nameof(HasViewerActions));
                    NotifyCommandStates();
                }
            }
        }

        /// <summary>The item shown by the viewer, or <c>null</c> while it is closed.</summary>
        public IPhotoViewerItem? CurrentItem
        {
            get => _currentItem;
            private set
            {
                if (SetProperty(ref _currentItem, value))
                {
                    if (_isInfoOpen)
                    {
                        IsInfoOpen = false;
                    }

                    OnPropertyChanged(nameof(HasSelection));
                    OnPropertyChanged(nameof(HasNoPreview));
                    OnPropertyChanged(nameof(CanOpenInEditor));
                    OnPropertyChanged(nameof(CanShareSelected));
                    OnPropertyChanged(nameof(HasViewerActions));
                    // The position label and both paging bounds read the host list, which can
                    // change without the index changing (deleting a non-tail item). Raised from
                    // the item setter as well so the chrome never goes stale.
                    RaiseNavigationProperties();
                }
            }
        }

        public bool HasSelection => _currentItem != null;

        /// <summary>Index of the current item in the host's ordering, or -1.</summary>
        public int Index
        {
            get => _index;
            private set
            {
                if (SetProperty(ref _index, value))
                {
                    RaiseNavigationProperties();
                }
            }
        }

        /// <summary>One-based viewer position, e.g. "2 / 8". Empty while closed.</summary>
        public string PositionLabel => _index >= 0 && _host.ViewerItems.Count > 0
            ? $"{_index + 1} / {_host.ViewerItems.Count}"
            : string.Empty;

        public bool CanGoPrevious => PhotoViewerNavigation.CanGoPrevious(_index, _host.ViewerItems.Count);

        public bool CanGoNext => PhotoViewerNavigation.CanGoNext(_index, _host.ViewerItems.Count);

        /// <summary>Direction of the most recent page change; consumed by the view's slide animation.</summary>
        public PhotoViewerTransitionDirection TransitionDirection
        {
            get => _transitionDirection;
            private set => SetProperty(ref _transitionDirection, value);
        }

        /// <summary>Incremented after each animated page change so the view starts one slide per navigation.</summary>
        public int TransitionVersion
        {
            get => _transitionVersion;
            private set => SetProperty(ref _transitionVersion, value);
        }

        /// <summary>Whether the dismissible info sheet for the current item is open.</summary>
        public bool IsInfoOpen
        {
            get => _isInfoOpen;
            private set => SetProperty(ref _isInfoOpen, value);
        }

        /// <summary>The viewer's single bottom action panel is shown for every current item.</summary>
        public bool HasViewerActions => _currentItem != null;

        /// <summary>Share is only offered when the host's platform hook exists.</summary>
        public bool CanShare => _host.CanShare;

        public bool CanShareSelected => CanShare && _currentItem != null;

        public bool CanOpenInEditor => _currentItem != null && _host.CanOpenInEditor(_currentItem);

        /// <summary>Opens the viewer at a position in the host's current ordering.</summary>
        public bool OpenAt(int index, PhotoViewerTransitionDirection direction = PhotoViewerTransitionDirection.None)
        {
            if (index < 0 || index >= _host.ViewerItems.Count)
            {
                Close();
                return false;
            }

            var item = _host.ViewerItems[index];
            Zoom.Reset();
            TransitionDirection = direction;
            Index = index;
            CurrentItem = item;
            IsOpen = true;
            // Even when the index is unchanged (a non-tail delete), the list length changed:
            // re-raise the position and bounds so the chrome and the next/previous buttons update.
            RaiseNavigationProperties();
            if (direction != PhotoViewerTransitionDirection.None)
            {
                // Raised after the selection changed so the view slides the newly selected picture.
                TransitionVersion++;
            }

            StartPreviewLoad(item);
            return true;
        }

        /// <summary>Opens the viewer on an item already in the host's ordering.</summary>
        public bool Open(IPhotoViewerItem? item, PhotoViewerTransitionDirection direction = PhotoViewerTransitionDirection.None)
        {
            if (item == null)
            {
                return false;
            }

            var items = _host.ViewerItems;
            for (int i = 0; i < items.Count; i++)
            {
                if (ReferenceEquals(items[i], item))
                {
                    return OpenAt(i, direction);
                }
            }

            return false;
        }

        /// <summary>Closes the viewer and releases the preview decode.</summary>
        public void Close()
        {
            IsInfoOpen = false;
            TransitionDirection = PhotoViewerTransitionDirection.None;
            CancelPreviewLoad();
            Zoom.Reset();
            IsOpen = false;
            CurrentItem = null;
            Index = -1;
        }

        private void Next()
        {
            if (CanGoNext)
            {
                OpenAt(_index + 1, PhotoViewerTransitionDirection.Next);
            }
        }

        private void Previous()
        {
            if (CanGoPrevious)
            {
                OpenAt(_index - 1, PhotoViewerTransitionDirection.Previous);
            }
        }

        /// <summary>
        /// Keyboard paging for the full-screen viewer. Returns true when the key was consumed so
        /// the view can mark the event handled.
        /// </summary>
        public bool HandleViewerKey(Key key)
        {
            if (!IsOpen)
            {
                return false;
            }

            switch (key)
            {
                case Key.Left:
                case Key.PageUp:
                    Previous();
                    return true;
                case Key.Right:
                case Key.PageDown:
                    Next();
                    return true;
                default:
                    return false;
            }
        }

        private void OpenInfo()
        {
            if (_currentItem == null || !IsOpen)
            {
                return;
            }

            IsInfoOpen = true;
        }

        private void CloseInfo()
        {
            IsInfoOpen = false;
        }

        private void RaiseNavigationProperties()
        {
            OnPropertyChanged(nameof(PositionLabel));
            OnPropertyChanged(nameof(CanGoPrevious));
            OnPropertyChanged(nameof(CanGoNext));
            NotifyCommandStates();
        }

        private void NotifyCommandStates()
        {
            (NextCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (PreviousCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (OpenInEditorCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ShareCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (DeleteCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (OpenInfoCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }
    }
}
