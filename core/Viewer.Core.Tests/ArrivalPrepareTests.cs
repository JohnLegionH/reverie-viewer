// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.World;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

public class ArrivalPrepareTests
{
    [Fact]
    public void A_prepared_file_is_read_off_the_calling_thread_and_only_once()
    {
        var threads = new List<int>();
        var file = new PreparedFile<string>(path => { lock (threads) threads.Add(Environment.CurrentManagedThreadId); return "read " + path; });
        file.Prepare("a");
        file.Prepare("a");
        var first = file.Get("a");
        var second = file.Get("a");
        Assert.Same(first, second);
        Assert.NotEqual(Environment.CurrentManagedThreadId, Assert.Single(threads));
    }

    [Fact]
    public void A_file_not_prepared_or_a_different_path_is_read_when_asked()
    {
        int reads = 0;
        var file = new PreparedFile<string>(path => { reads++; return path; });
        Assert.Equal("a", file.Get("a"));
        file.Prepare("a");
        Assert.Equal("b", file.Get("b"));
        Assert.Equal(2, reads);
    }

    [Fact]
    public void A_failure_while_preparing_reaches_the_caller_as_itself_and_the_next_ask_reads_again()
    {
        int reads = 0;
        var file = new PreparedFile<string>(path => ++reads == 1 ? throw new IOException("no") : path);
        file.Prepare("a");
        Assert.Throws<IOException>(() => file.Get("a"));
        Assert.Equal("a", file.Get("a"));
    }

    [Fact]
    public void The_water_normal_map_is_made_once_and_equals_the_generated_one()
    {
        Assert.Same(WaterNormalMap.Default, WaterNormalMap.Default);
        Assert.Equal(WaterNormalMap.Generate(WaterNormalMap.DefaultSize), WaterNormalMap.Default);
    }

    [Fact]
    public void The_host_prepares_both_while_the_login_is_in_progress()
    {
        var root = HostRoot();
        var prebuild = File.ReadAllText(Path.Combine(root, "Main.Prebuild.cs"));
        Assert.Matches(@"if \(model\.Busy\)\s+PrepareArrivalData\(\);", prebuild);   // the call, not only the method
        Assert.Contains("WaterNormalMap.Default", prebuild);
        Assert.Contains(".Prepare(", prebuild);
        Assert.Contains("WaterNormalMap.Default", File.ReadAllText(Path.Combine(root, "Presentation", "EnvironmentLayer.cs")));
        Assert.Contains("_editCatalogFile.Get(", File.ReadAllText(Path.Combine(root, "Main.Appearance.cs")));
    }

    private static string HostRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Viewer.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "host", "Viewer.Godot");
    }
}
