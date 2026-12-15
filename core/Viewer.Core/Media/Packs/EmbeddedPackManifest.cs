// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Media.Packs;

/// <summary>
/// The list of optional packs this viewer can offer, built into the viewer so that the hash a download is checked against is covered by
/// whatever protects the viewer's own package. Nothing reads a list from anywhere else in a shipping build. A build that offers a pack has
/// its entry here: an https address, the exact size and the SHA-256 of the published file. A list with no entry offers nothing.
/// </summary>
public static class EmbeddedPackManifest
{
    /// <summary>The manifest text (see <see cref="PackManifest"/> for its shape): the video pack for Windows x64, the file published as the
    /// release <c>video-pack-3.0.24-4</c>. The address, size and hash are those of that file; a new pack is a new entry here.</summary>
    public const string Json = "{\"packs\":[{\"id\":\"video\",\"version\":\"3.0.24-4\",\"platform\":\"win-x64\","
        + "\"url\":\"https://github.com/JohnLegionH/reverie-viewer/releases/download/video-pack-3.0.24-4/video-pack-win-x64-3.0.24-4.zip\","
        + "\"bytes\":15122525,\"sha256\":\"b9f6ab47ae2ba43a6e30ed17cae0e3d2f46372b84734efb337de123e344d3a42\"}],\"withdrawn\":[]}";

    /// <summary>The built-in list as it applies to <paramref name="platform"/>. Plain http is never accepted from it.</summary>
    public static PackManifest Load(string? platform) => PackManifest.Parse(Json, platform ?? "", allowLoopbackHttp: false);
}
