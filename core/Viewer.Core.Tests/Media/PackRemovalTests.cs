// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Packs;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>Skipped, with the reason, where a folder with an open file can still be moved (only Windows refuses it).</summary>
public sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "a folder holding an open file can be moved on this system; only Windows refuses it";
    }
}

/// <summary>
/// Removing the video pack: whole or not at all, said plainly when it fails, never making the window wait, and the pack's size read once.
/// </summary>
public sealed class PackRemovalTests
{
    private const string Sha = "b9f6ab47000000000000000000000000000000000000000000000000000a3a42";

    private static PackManifest Listed() => PackManifest.Parse(
        $"{{\"packs\":[{{\"id\":\"video\",\"version\":\"1.0\",\"platform\":\"win-x64\",\"url\":\"https://downloads.example.org/video.zip\",\"bytes\":1000,\"sha256\":\"{Sha}\"}}],\"withdrawn\":[]}}", "win-x64");

    private static string MakePack(string root, int files, int bytesEach)
    {
        var folder = Path.Combine(root, "video", "1.0");
        Directory.CreateDirectory(Path.Combine(folder, "plugins"));
        File.WriteAllText(Path.Combine(folder, "installed.json"), "{}");
        for (int i = 0; i < files; i++)
            File.WriteAllBytes(Path.Combine(folder, "plugins", $"p{i}.dll"), new byte[bytesEach]);
        return folder;
    }

    // ---- a pack that cannot be removed stays whole

    [WindowsOnlyFact]
    public void A_pack_with_a_file_in_use_is_not_removed_and_stays_whole_and_usable()
    {
        string root = TestTemp.NewFolder("remove-inuse");
        string folder = MakePack(root, 3, 2000);
        var store = new PackStore(root);
        long before = store.SizeOf(store.Find("video")!);
        using (new FileStream(Path.Combine(folder, "plugins", "p2.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))   // the helper's open library
        {
            Assert.False(store.Remove("video"));
            Assert.NotNull(store.Find("video"));                                                 // still there ...
            Assert.Equal(PackState.Ready, store.State("video", Listed()));
            foreach (var name in new[] { "installed.json", "plugins/p0.dll", "plugins/p1.dll", "plugins/p2.dll" })
                Assert.True(File.Exists(Path.Combine(folder, name)), name);                      // ... with every file: nothing is half removed
            Assert.Equal(before, new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));
        }
        Assert.True(store.Remove("video"));                                                       // once the file is free the removal works
        Assert.Null(store.Find("video"));
        Assert.False(Directory.Exists(Path.Combine(root, "video")));
    }

    [Fact]
    public void A_pack_that_is_removed_leaves_nothing_in_the_packs_folder()
    {
        string root = TestTemp.NewFolder("remove-clean");
        MakePack(root, 2, 100);
        var store = new PackStore(root);
        Assert.True(store.Remove("video"));
        Assert.Null(store.Find("video"));
        Assert.Empty(Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories));
        Assert.False(store.Remove("video"));   // nothing left to remove
    }

    [Fact]
    public void The_remover_tries_again_on_the_next_frames_until_the_files_are_free()
    {
        int tries = 0;
        var steps = new List<string>();
        var remover = new VideoPackRemover();
        remover.Begin(() => steps.Add("faces"), () => steps.Add("helper"), () => { steps.Add("pack"); return ++tries >= 4; });
        Assert.Equal(["faces", "helper", "pack"], steps);
        Assert.Equal(VideoPackRemoveStatus.Removing, remover.Status);
        int frames = 0;
        while (remover.Status == VideoPackRemoveStatus.Removing && frames++ < 1000)
            remover.Poll(0.016);
        Assert.Equal(VideoPackRemoveStatus.Idle, remover.Status);
        Assert.Equal(4, tries);
        Assert.InRange(frames, 15, 40);   // a try every tenth of a second, not every frame
    }

    [Fact]
    public void The_remover_gives_up_after_its_patience_and_says_failed_and_a_new_removal_starts_clean()
    {
        int tries = 0;
        var remover = new VideoPackRemover();
        remover.Begin(() => { }, () => { }, () => { tries++; return false; });
        double seconds = 0;
        bool ended = false;
        while (remover.Status == VideoPackRemoveStatus.Removing && seconds < 60)
        {
            ended = remover.Poll(0.016);
            seconds += 0.016;
        }
        Assert.True(ended);
        Assert.Equal(VideoPackRemoveStatus.Failed, remover.Status);
        Assert.InRange(seconds, VideoPackRemover.Patience - 0.2, VideoPackRemover.Patience + 0.3);
        Assert.InRange(tries, 40, 60);
        int after = tries;
        Assert.False(remover.Poll(1));   // ended: no more tries
        Assert.Equal(after, tries);
        remover.Begin(() => { }, () => { }, () => true);
        Assert.Equal(VideoPackRemoveStatus.Idle, remover.Status);
    }

    [Fact]
    public void A_step_that_throws_leaves_the_pack_and_the_status_alone()
    {
        var remover = new VideoPackRemover();
        bool removed = false;
        Assert.Throws<InvalidOperationException>(() => remover.Begin(() => { }, () => throw new InvalidOperationException("helper"), () => removed = true));
        Assert.False(removed);
        Assert.Equal(VideoPackRemoveStatus.Idle, remover.Status);
    }

    [Fact]
    public void The_row_says_removing_while_it_waits_and_that_the_removal_failed_while_the_pack_is_still_there()
    {
        string root = TestTemp.NewFolder("remove-row");
        MakePack(root, 1, 10);
        var store = new PackStore(root);
        var manifest = Listed();
        Assert.Equal(VideoPackRowState.Removing, VideoPackRow.For(manifest, store, false, VideoPackRemoveStatus.Removing).State);
        var failed = VideoPackRow.For(manifest, store, false, VideoPackRemoveStatus.Failed);
        Assert.Equal(VideoPackRowState.Installed, failed.State);
        Assert.True(failed.RemoveFailed);
        Assert.False(VideoPackRow.For(manifest, store, false).RemoveFailed);
        // nothing listed: no row, whatever a removal did
        Assert.Equal(VideoPackRowState.Hidden, VideoPackRow.For(PackManifest.Parse("{\"packs\":[],\"withdrawn\":[]}", "win-x64"), store, false, VideoPackRemoveStatus.Removing).State);
        // a failure with no pack there any more shows the ordinary row
        Assert.True(store.Remove("video"));
        Assert.Equal(VideoPackRowState.NotInstalled, VideoPackRow.For(manifest, store, false, VideoPackRemoveStatus.Failed).State);
    }

    // ---- the size is worked out once

    [Fact]
    public void The_size_is_read_from_the_disk_once_and_again_only_for_a_pack_that_was_removed_and_installed_again()
    {
        string root = TestTemp.NewFolder("size-once");
        string folder = MakePack(root, 3, 2500);
        var store = new PackStore(root);
        var manifest = Listed();
        long first = VideoPackRow.For(manifest, store, false).Bytes;
        Assert.True(first >= 7500);
        File.WriteAllBytes(Path.Combine(folder, "plugins", "later.dll"), new byte[50_000]);   // a change on disk that a second read would show
        Assert.Equal(first, VideoPackRow.For(manifest, store, false).Bytes);
        Assert.Equal(first, VideoPackRow.For(manifest, store, false).Bytes);
        Assert.True(store.Remove("video"));
        MakePack(root, 1, 40_000);
        Assert.True(VideoPackRow.For(manifest, store, false).Bytes >= 40_000);               // another pack in that place: read again
        Assert.NotEqual(first, VideoPackRow.For(manifest, store, false).Bytes);
    }

    // ---- the helper's shutdown does not wait

    [Fact]
    public void Shutting_the_helper_down_ends_it_and_does_not_wait_for_it_on_the_calling_thread()
    {
        string program = Path.Combine(Environment.SystemDirectory, "ping.exe");
        if (!OperatingSystem.IsWindows())
            return;   // the stand-in child is a Windows program; the shutdown code is the same on every system (no wait in it, see the next test)
        var link = HelperProcessLink.Start(program, "-n", "60", "127.0.0.1");
        int id = link.ProcessId;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        link.Dispose();
        watch.Stop();
        Assert.True(watch.ElapsedMilliseconds < 1000, $"Dispose took {watch.ElapsedMilliseconds} ms");
        var gone = SpinWait.SpinUntil(() => { try { using var p = System.Diagnostics.Process.GetProcessById(id); return p.HasExited; } catch (ArgumentException) { return true; } }, TimeSpan.FromSeconds(30));
        Assert.True(gone, "the helper's process ended");
    }

    [Fact]
    public void The_helpers_shutdown_code_has_no_wait_for_the_process_to_end()
    {
        string text = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "core", "Viewer.Core", "Media", "Helper", "HelperProcessLink.cs"));
        int start = text.IndexOf("public void Dispose()", StringComparison.Ordinal);
        Assert.True(start > 0);
        string dispose = text[start..text.IndexOf("private static IntPtr KillOnCloseJob", StringComparison.Ordinal)];
        Assert.DoesNotContain("WaitForExit", dispose);   // a wait here is a wait of the window (the quit and the Remove button both end the helper from the main thread)
    }
}
