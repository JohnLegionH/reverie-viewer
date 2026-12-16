// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media.Packs;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The video pack row in Preferences: when it shows, what it says, and the order a removal runs in.</summary>
public sealed class VideoPackRowTests
{
    private const string Sha = "b9f6ab47000000000000000000000000000000000000000000000000000a3a42";

    private static PackManifest Listed(string forPlatform, string current) => PackManifest.Parse(
        $"{{\"packs\":[{{\"id\":\"video\",\"version\":\"1.0\",\"platform\":\"{forPlatform}\",\"url\":\"https://downloads.example.org/video.zip\",\"bytes\":1000,\"sha256\":\"{Sha}\"}}],\"withdrawn\":[]}}", current);

    private static PackStore StoreWithPack(string name, int files, int bytesEach)
    {
        var root = TestTemp.NewFolder(name);
        var folder = Path.Combine(root, "video", "1.0");
        Directory.CreateDirectory(Path.Combine(folder, "plugins"));
        File.WriteAllText(Path.Combine(folder, "installed.json"), "{}");
        for (int i = 0; i < files; i++)
            File.WriteAllBytes(Path.Combine(folder, "plugins", $"p{i}.dll"), new byte[bytesEach]);
        return new PackStore(root);
    }

    [Fact]
    public void With_no_pack_entry_for_any_system_the_row_is_not_shown()
    {
        var none = PackManifest.Parse("{\"packs\":[],\"withdrawn\":[]}", "win-x64");
        var info = VideoPackRow.For(none, store: null, downloading: false);
        Assert.Equal(VideoPackRowState.Hidden, info.State);
        // even with a pack folder on disk (an older viewer's), a list with no entry shows no row
        Assert.Equal(VideoPackRowState.Hidden, VideoPackRow.For(none, StoreWithPack("row-hidden", 1, 10), false).State);
    }

    [Fact]
    public void An_entry_for_other_systems_only_says_it_is_not_available_here()
    {
        Assert.Equal(VideoPackRowState.NotAvailableHere, VideoPackRow.For(Listed("win-x64", "linux-x64"), new PackStore(TestTemp.NewFolder("row-other")), false).State);
    }

    [Fact]
    public void An_entry_and_no_pack_says_not_installed_so_the_row_offers_Download()
    {
        var info = VideoPackRow.For(Listed("win-x64", "win-x64"), new PackStore(TestTemp.NewFolder("row-none")), false);
        Assert.Equal(VideoPackRowState.NotInstalled, info.State);
        Assert.Null(info.Version);
    }

    [Fact]
    public void An_installed_pack_shows_its_version_and_the_size_of_its_files_so_the_row_offers_Remove()
    {
        var info = VideoPackRow.For(Listed("win-x64", "win-x64"), StoreWithPack("row-installed", 3, 2500), false);
        Assert.Equal(VideoPackRowState.Installed, info.State);
        Assert.Equal("1.0", info.Version);
        Assert.True(info.Bytes >= 7500, $"the three 2,500 byte files count: {info.Bytes}");
    }

    [Fact]
    public void A_download_that_runs_shows_as_downloading()
    {
        Assert.Equal(VideoPackRowState.Downloading, VideoPackRow.For(Listed("win-x64", "win-x64"), new PackStore(TestTemp.NewFolder("row-run")), downloading: true).State);
    }

    [Fact]
    public void Remove_stops_the_faces_then_the_helper_then_removes_the_pack()
    {
        var steps = new List<string>();
        var store = StoreWithPack("row-remove", 2, 100);
        bool removed = VideoPackRemoval.Run(() => steps.Add("faces"), () => steps.Add("helper"), () => { steps.Add("pack"); return store.Remove("video"); });
        Assert.True(removed);
        Assert.Equal(["faces", "helper", "pack"], steps);
        Assert.Null(store.Find("video"));
    }

    [Fact]
    public void A_remove_that_cannot_stop_the_helper_leaves_the_pack_in_place()
    {
        var store = StoreWithPack("row-keep", 1, 100);
        Assert.Throws<InvalidOperationException>(() => VideoPackRemoval.Run(() => { }, () => throw new InvalidOperationException("helper"), () => store.Remove("video")));
        Assert.NotNull(store.Find("video"));
    }

    [Fact]
    public void After_a_removal_the_next_click_offers_the_pack_again()
    {
        var manifest = Listed("win-x64", "win-x64");
        var store = StoreWithPack("row-again", 1, 100);
        var asker = new Counting();
        var offers = new PackOffers(manifest, store, new SessionPackAnswers(), asker);
        Assert.Equal(PackWant.Ready, offers.Want("video"));
        Assert.True(offers.Remove("video"));
        Assert.Equal(PackWant.Asking, offers.AskAgain("video"));
        Assert.Equal(1, asker.Asked);
    }

    private sealed class Counting : IPackAsker
    {
        public int Asked;
        public void Ask(PackOffer offer, Action<bool> answered) => Asked++;
        public void Cancel() { }
    }

    [Fact]
    public void The_row_states_are_chosen_in_this_order_no_entry_then_installed_then_downloading_then_not_available_then_not_installed()
    {
        var here = Listed("win-x64", "win-x64");
        var other = Listed("win-x64", "linux-x64");
        var empty = PackManifest.Parse("{\"packs\":[],\"withdrawn\":[]}", "win-x64");
        // nothing listed beats everything, a pack on disk and a download included
        Assert.Equal(VideoPackRowState.Hidden, VideoPackRow.For(empty, StoreWithPack("row-order-a", 1, 10), downloading: true).State);
        // a pack on disk beats a download that runs (a reinstall leaves the old pack in place until the new one is ready)
        var installed = VideoPackRow.For(here, StoreWithPack("row-order-b", 1, 10), downloading: true);
        Assert.Equal(VideoPackRowState.Installed, installed.State);
        Assert.Equal("1.0", installed.Version);
        // a download that runs beats "not installed"
        Assert.Equal(VideoPackRowState.Downloading, VideoPackRow.For(here, new PackStore(TestTemp.NewFolder("row-order-c")), downloading: true).State);
        // for another system only: not available; a pack on disk still shows as installed
        Assert.Equal(VideoPackRowState.NotAvailableHere, VideoPackRow.For(other, new PackStore(TestTemp.NewFolder("row-order-d")), downloading: false).State);
        Assert.Equal(VideoPackRowState.Installed, VideoPackRow.For(other, StoreWithPack("row-order-e", 1, 10), downloading: false).State);
        Assert.Equal(VideoPackRowState.NotInstalled, VideoPackRow.For(here, null, downloading: false).State);
    }
}
