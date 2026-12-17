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

namespace Fujify.Models
{
    /// <summary>
    /// Release metadata published in the HTTPS update manifest served from the
    /// project's own domain. The manifest is the only release metadata the
    /// updater trusts, and every asset it references must carry a SHA-256
    /// digest that is re-checked after the download.
    /// </summary>
    public sealed class UpdateManifest
    {
        public const int CurrentSchema = 1;

        public int Schema { get; set; }
        public string TagName { get; set; } = string.Empty;
        public Version? Version { get; set; }
        public string Title { get; set; } = string.Empty;
        public string ReleaseNotes { get; set; } = string.Empty;
        public string ReleaseUrl { get; set; } = string.Empty;
        public DateTime? PublishedAt { get; set; }
        public List<UpdateAsset> Assets { get; } = new();
    }
}
