// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Media.Packs;

/// <summary>
/// The list of optional packs this viewer can offer, built into the viewer so that the hash a download is checked against is covered by
/// whatever protects the viewer's own package. Nothing reads a list from anywhere else in a shipping build. A build that offers a pack has
/// its entry here: an https address, the exact size and the SHA-256 of the published file. With no entry nothing is offered.
/// </summary>
public static class EmbeddedPackManifest
{
    /// <summary>The manifest text (see <see cref="PackManifest"/> for its shape). It lists no pack yet.</summary>
    public const string Json = "{\"packs\":[],\"withdrawn\":[]}";

    /// <summary>The built-in list as it applies to <paramref name="platform"/>. Plain http is never accepted from it.</summary>
    public static PackManifest Load(string? platform) => PackManifest.Parse(Json, platform ?? "", allowLoopbackHttp: false);
}
