// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using Viewer.Core.Media.Packs;

namespace Viewer.Godot;

/// <summary>What the Preferences > Sound page's video pack row asks of the viewer: how the pack stands, a download (which raises the usual offer), and a removal.</summary>
public sealed class VideoPackPrefs(Func<VideoPackRowInfo> state, Action download, Func<bool> remove)
{
    /// <summary>How the pack stands now (reads the packs folder: ask when the page shows, not every frame).</summary>
    public VideoPackRowInfo State() => state();

    /// <summary>Raises the offer to download the pack, as a click on a face with video does.</summary>
    public void Download() => download();

    /// <summary>Stops every face that plays and the helper, then removes the pack; false when it could not be removed.</summary>
    public bool Remove() => remove();
}
