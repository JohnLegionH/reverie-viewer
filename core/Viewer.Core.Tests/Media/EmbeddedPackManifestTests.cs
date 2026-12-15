// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Net;
using System.Security.Cryptography;
using System.Text;
using Viewer.Core.Media.Packs;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// The list built into the viewer: exactly the one published video pack, pinned by address, size and hash, and what a download from that
/// address does with the hand-off GitHub makes to its download host. Tests that need a list with no entry make their own
/// (<see cref="PackManifest.Parse"/> of an empty list), so they do not change when the built-in list does.
/// </summary>
public sealed class EmbeddedPackManifestTests
{
    private const string PackAddress = "https://github.com/JohnLegionH/reverie-viewer/releases/download/video-pack-3.0.24-4/video-pack-win-x64-3.0.24-4.zip";
    private const long PackBytes = 15_122_525;
    private const string PackSha256 = "b9f6ab47ae2ba43a6e30ed17cae0e3d2f46372b84734efb337de123e344d3a42";

    [Fact]
    public void The_built_in_list_holds_exactly_the_published_video_pack()
    {
        var manifest = EmbeddedPackManifest.Load("win-x64");
        var offer = manifest.Offer("video");
        Assert.NotNull(offer);
        Assert.Equal(("video", "3.0.24-4", PackAddress, PackBytes, PackSha256), (offer.Id, offer.Version, offer.Url.AbsoluteUri, offer.Bytes, offer.Sha256));
        Assert.True(manifest.ListsAnyPack);
        Assert.False(manifest.ListsOtherSystems);
    }

    [Fact]
    public void The_built_in_list_text_has_one_pack_entry_and_no_withdrawn_one()
    {
        using var document = System.Text.Json.JsonDocument.Parse(EmbeddedPackManifest.Json);
        Assert.Equal(1, document.RootElement.GetProperty("packs").GetArrayLength());
        Assert.Equal(0, document.RootElement.GetProperty("withdrawn").GetArrayLength());
        var entry = document.RootElement.GetProperty("packs")[0];
        Assert.Equal("win-x64", entry.GetProperty("platform").GetString());
        Assert.Equal(PackAddress, entry.GetProperty("url").GetString());
        Assert.Equal(PackBytes, entry.GetProperty("bytes").GetInt64());
        Assert.Equal(PackSha256, entry.GetProperty("sha256").GetString());
    }

    [Theory]
    [InlineData("win-arm64")]
    [InlineData("linux-x64")]
    [InlineData("osx-arm64")]
    [InlineData(null)]
    public void On_another_system_the_list_names_no_offer_but_says_video_is_there_for_others(string? platform)
    {
        var manifest = EmbeddedPackManifest.Load(platform);
        Assert.Null(manifest.Offer("video"));
        Assert.True(manifest.ListsOtherSystemsFor("video") || platform is null);
    }

    [Fact]
    public void The_offer_names_github_com_as_the_site()
    {
        var offer = EmbeddedPackManifest.Load("win-x64").Offer("video")!;
        Assert.Equal("github.com", offer.Url.Host);
    }

    /// <summary>A handler that answers by address from a table, so a redirect can be tried without a certificate and without a network.</summary>
    private sealed class Answers : HttpMessageHandler
    {
        public readonly List<Uri> Asked = [];
        public Func<Uri, HttpResponseMessage> Reply = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Asked.Add(request.RequestUri!);
            return Task.FromResult(Reply(request.RequestUri!));
        }
    }

    private static HttpResponseMessage Moved(string to) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(to, UriKind.Absolute) } };

    private static (byte[] Zip, PackOffer Offer) PackFile()
    {
        var memory = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("engine.txt").Open(), new UTF8Encoding(false)))
            writer.Write("engine");
        var bytes = memory.ToArray();
        return (bytes, new PackOffer("video", "3.0.24-4", new Uri(PackAddress), bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()));
    }

    private PackStore Store(Answers answers, out string root)
    {
        root = TestTemp.NewFolder("embedded-pack");
        return new PackStore(root, allowLoopbackHttp: false) { HandlerFactory = () => answers };
    }

    [Fact]
    public async Task The_hand_off_from_the_release_address_to_its_https_download_host_is_followed_and_the_file_installs()
    {
        var (zip, offer) = PackFile();
        var answers = new Answers();
        answers.Reply = uri => uri.Host == "github.com"
            ? Moved("https://release-assets.githubusercontent.com/github-production-release-asset/1/video-pack.zip?sig=abc&n=1")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        var store = Store(answers, out _);
        Assert.Equal(PackInstallResult.Installed, await store.InstallAsync(offer).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(["github.com", "release-assets.githubusercontent.com"], answers.Asked.Select(a => a.Host));
        Assert.All(answers.Asked, a => Assert.Equal(Uri.UriSchemeHttps, a.Scheme));
    }

    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/video-pack.zip")]
    [InlineData("http://127.0.0.1:8766/video-pack.zip")]
    [InlineData("ftp://release-assets.githubusercontent.com/video-pack.zip")]
    [InlineData("https://user:word@release-assets.githubusercontent.com/video-pack.zip")]
    public async Task A_hand_off_to_anything_that_is_not_plain_https_is_refused_with_the_plain_message_and_nothing_is_asked_there(string to)
    {
        var (zip, offer) = PackFile();
        var answers = new Answers();
        answers.Reply = uri => uri.Host == "github.com" ? Moved(to) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        var store = Store(answers, out var root);
        var result = await store.InstallAsync(offer).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PackInstallResult.DownloadFailed, result);
        Assert.Equal("failed", PackWords.Outcome(result));   // the word that picks "The video pack was not added: ..."
        Assert.Single(answers.Asked);
        Assert.Null(store.Find("video"));
        Assert.Empty(Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task A_hand_off_on_to_a_second_hand_off_is_followed_when_it_stays_on_https_and_stops_at_the_limit()
    {
        var (zip, offer) = PackFile();
        var answers = new Answers();
        int hops = 0;
        answers.Reply = uri => ++hops <= 2 ? Moved($"https://hop{hops}.example.org/pack.zip") : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        Assert.Equal(PackInstallResult.Installed, await Store(answers, out _).InstallAsync(offer).WaitAsync(TimeSpan.FromSeconds(30)));

        var endless = new Answers { Reply = _ => Moved("https://again.example.org/pack.zip") };
        Assert.Equal(PackInstallResult.DownloadFailed, await Store(endless, out _).InstallAsync(offer).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(6, endless.Asked.Count);   // the first address and five hand-offs, then it gives up
    }
}
