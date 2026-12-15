// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Security.Cryptography;
using Viewer.Core.Media.Packs;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>A fact that needs the built pack as a zip: skipped, with the reason stated, when NV_VIDEO_PACK_ZIP does not name one.</summary>
public sealed class VideoPackZipFactAttribute : FactAttribute
{
    public const string Variable = "NV_VIDEO_PACK_ZIP";

    public VideoPackZipFactAttribute()
    {
        if (Zip is null) Skip = $"needs the built video pack zip: {Variable} is not set (made by tools/build-video-pack.ps1 -Zip)";
    }

    public static string? Zip
    {
        get
        {
            string? value = Environment.GetEnvironmentVariable(Variable);
            if (string.IsNullOrEmpty(value)) return null;
            if (!Path.IsPathFullyQualified(value) || !File.Exists(value)) throw new InvalidOperationException($"{Variable} is set but is not an existing file");
            return value;
        }
    }
}

/// <summary>The video pack's entry in the pack manifest (tools/media-pack/video-pack-manifest.json). Nothing is published by it.</summary>
public sealed class VideoPackManifestTests
{
    private static string ManifestFile => Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "video-pack-manifest.json");

    [Fact]
    public void The_manifest_lists_the_video_pack_for_windows_x64_as_the_pack_store_reads_it()
    {
        var offer = PackManifest.Parse(File.ReadAllText(ManifestFile), "win-x64").Offer("video");
        Assert.NotNull(offer);
        Assert.Matches("^3\\.0\\.24-[0-9]+$", offer.Version);          // the VLC release the pack is built from, and the pack's own revision
        Assert.InRange(offer.Bytes, 10_000_000, 60_000_000);           // the plan's estimate was 40 to 60 MB; the subset zips smaller
        Assert.Matches("^[0-9a-f]{64}$", offer.Sha256);
        Assert.Equal(Uri.UriSchemeHttps, offer.Url.Scheme);
        Assert.Null(PackManifest.Parse(File.ReadAllText(ManifestFile), "linux-x64").Offer("video"));   // only the platform the pack was built for
        Assert.Null(PackManifest.Parse(File.ReadAllText(ManifestFile), "win-x64").Offer("web"));
    }

    [Fact]
    public void The_manifest_file_holds_the_entry_built_into_the_viewer()
    {
        var file = PackManifest.Parse(File.ReadAllText(ManifestFile), "win-x64").Offer("video")!;
        var built = EmbeddedPackManifest.Load("win-x64").Offer("video")!;
        Assert.Equal(built, file);   // address, version, size and hash: one entry, kept in step
    }

    [Fact]
    public void The_manifest_entry_names_the_vlc_release_the_plugin_list_is_pinned_to_and_withdraws_nothing()
    {
        string pinned = File.ReadAllLines(Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "video-plugins.tsv"))
            .Single(l => l.StartsWith("@version\t", StringComparison.Ordinal)).Split('\t')[1];
        var manifest = PackManifest.Parse(File.ReadAllText(ManifestFile), "win-x64");
        Assert.StartsWith(pinned + "-", manifest.Offer("video")!.Version, StringComparison.Ordinal);
        Assert.False(manifest.IsWithdrawn("video", manifest.Offer("video")!.Version));
    }

    [VideoPackZipFact]
    public void The_manifest_entry_has_the_size_and_hash_of_the_pack_zip_that_was_built()
    {
        var offer = PackManifest.Parse(File.ReadAllText(ManifestFile), "win-x64").Offer("video")!;
        byte[] zip = File.ReadAllBytes(VideoPackZipFactAttribute.Zip!);
        Assert.Equal(offer.Bytes, zip.Length);
        Assert.Equal(offer.Sha256, Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant());
    }
}
