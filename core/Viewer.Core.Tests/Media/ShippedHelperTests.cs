// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

extern alias MediaHelperProgram;

using System.Text.RegularExpressions;
using Mono.Cecil;
using MediaHelperProgram::Viewer.MediaHelper;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// The media helper is carried in every release package, but with no video pack nothing of it runs: no process, no engine, no test picture.
/// A release build of the helper takes no test switches.
/// </summary>
public sealed class ShippedHelperTests
{
    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine([TestPaths.RepoRoot, .. parts]));

    private static string Scratch()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "shipped-helper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Theory]
    [InlineData(true, "Viewer.MediaHelper.exe")]
    [InlineData(false, "Viewer.MediaHelper")]
    public void The_helper_is_four_files_named_after_it(bool windows, string launcher)
    {
        var files = ShippedMediaHelper.Files(windows);
        Assert.Equal([launcher, "Viewer.MediaHelper.dll", "Viewer.MediaHelper.deps.json", "Viewer.MediaHelper.runtimeconfig.json"], files);
    }

    [Fact]
    public void The_helper_is_found_only_where_all_its_files_are_and_looking_starts_nothing()
    {
        string whole = Scratch(), partial = Scratch(), empty = Scratch();
        foreach (var f in ShippedMediaHelper.Files(true)) File.WriteAllText(Path.Combine(whole, f), "x");
        File.WriteAllText(Path.Combine(partial, "Viewer.MediaHelper.exe"), "x");   // a launcher alone is not a helper
        Assert.Equal(Path.Combine(whole, "Viewer.MediaHelper.exe"), ShippedMediaHelper.Find(true, whole));
        Assert.Null(ShippedMediaHelper.Find(true, partial));
        Assert.Null(ShippedMediaHelper.Find(true, empty));
        Assert.Null(ShippedMediaHelper.Find(true, null, "", "relative"));   // no folder, or no full path: nothing
        Assert.Equal(Path.Combine(whole, "Viewer.MediaHelper.exe"), ShippedMediaHelper.Find(true, empty, whole));   // the first folder that has it
        Assert.Null(ShippedMediaHelper.Find(false, whole));   // the Linux names are not the Windows ones
    }

    [Fact]
    public void A_release_helper_refuses_every_argument_and_a_test_build_accepts_only_the_test_switches()
    {
        foreach (var switchName in new[] { "--test-trust-root", "--ignore-input-end" })
            Assert.NotNull(HelperOptions.Refusal([switchName, "x.pem"], testBuild: false));
        Assert.NotNull(HelperOptions.Refusal(["--anything"], testBuild: false));
        Assert.Null(HelperOptions.Refusal([], testBuild: false));
        Assert.Null(HelperOptions.Refusal([], testBuild: true));
#if DEBUG
        Assert.Null(HelperOptions.Refusal(["--test-trust-root", "x.pem"], testBuild: true));
        Assert.Null(HelperOptions.Refusal(["--ignore-input-end"], testBuild: true));
        Assert.NotNull(HelperOptions.Refusal(["--anything"], testBuild: true));
        Assert.NotNull(HelperOptions.Refusal(["--test-trust-root"], testBuild: true));   // a root with no file named
#endif
    }

    // ---- the export scan, shown to see what it should see (the real exports are scanned by the packaging script) ----

    /// <summary>An export folder as a good package has it: the helper's four files and one runtime file in the data folder.</summary>
    private static (string Export, string Data) GoodExport()
    {
        string export = Scratch();
        string data = Path.Combine(export, "data_Viewer.Godot_windows_x86_64");
        Directory.CreateDirectory(data);
        var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Viewer.MediaHelper", new Version(1, 0)), "Viewer.MediaHelper", ModuleKind.Console);
        asm.Write(Path.Combine(data, "Viewer.MediaHelper.dll"));   // no debug attribute and no test name: a release build looks like this
        File.WriteAllText(Path.Combine(data, "Viewer.MediaHelper.exe"), "x");
        File.WriteAllText(Path.Combine(data, "Viewer.MediaHelper.runtimeconfig.json"), "{}");
        File.WriteAllText(Path.Combine(data, "System.Runtime.dll"), "x");
        File.WriteAllText(Path.Combine(data, "Viewer.MediaHelper.deps.json"),
            """{"targets":{".NETCoreApp,Version=v10.0/win-x64":{"Viewer.MediaHelper/1.0":{"runtime":{"Viewer.MediaHelper.dll":{}}},"runtimepack.x/10.0.11":{"runtime":{"System.Runtime.dll":{}}}}}}""");
        return (export, data);
    }

    [Fact]
    public void The_export_scan_asks_for_the_helper_and_finds_it_in_a_good_export()
    {
        string empty = Scratch();
        Directory.CreateDirectory(Path.Combine(empty, "data"));
        Assert.Equal(4, ExportHelperScan.Problems(empty, Path.Combine(empty, "data"), windows: true).Count);   // each of the four files is asked for
        var (export, data) = GoodExport();
        Assert.Empty(ExportHelperScan.Problems(export, data, windows: true));
    }

    [Fact]
    public void The_export_scan_refuses_a_debug_helper_by_its_test_names_and_its_build()
    {
        var (export, data) = GoodExport();
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Viewer.MediaHelper.dll"), Path.Combine(data, "Viewer.MediaHelper.dll"), overwrite: true);   // the test build's helper
        var problems = ExportHelperScan.Problems(export, data, windows: true);
#if DEBUG
        Assert.Contains(problems, p => p.Contains("test-trust-root"));
        Assert.Contains(problems, p => p.Contains("debug build"));
#else
        Assert.Empty(problems);
#endif
    }

    [Theory]
    [InlineData("libvlc.dll")]
    [InlineData("libvlccore.dll")]
    [InlineData("video-pack-win-x64-3.0.24-4.zip")]
    [InlineData("any.zip")]
    [InlineData("clip.mp4")]
    [InlineData("clip.webm")]
    [InlineData("plugins/codec/libx.dll")]
    public void The_export_scan_refuses_an_engine_a_pack_or_a_test_clip_anywhere_in_the_export(string relative)
    {
        var (export, data) = GoodExport();
        string path = Path.Combine(export, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        Assert.NotEmpty(ExportHelperScan.Problems(export, data, windows: true));
    }

    [Fact]
    public void The_export_scan_refuses_a_helper_that_names_a_runtime_file_the_export_lacks()
    {
        var (export, data) = GoodExport();
        File.WriteAllText(Path.Combine(data, "Viewer.MediaHelper.deps.json"),
            """{"targets":{"t":{"runtimepack.x/10.0.11":{"runtime":{"System.Missing.dll":{}},"native":{"coreclr.dll":{}}}}}}""");
        var problems = ExportHelperScan.Problems(export, data, windows: true);
        Assert.Equal(2, problems.Count);
        Assert.All(problems, p => Assert.Contains("runtime file the export does not hold", p));
    }

    [Fact]
    public void The_packaging_script_builds_the_helper_as_a_release_and_the_scan_expects_what_it_adds()
    {
        // the helper is built and its four files named in the step the shipping export and the package script share
        string shared = Source("tools", "add-media-helper.ps1");
        string package = Source("tools", "package.ps1");
        Assert.Contains("host\\Viewer.MediaHelper\\Viewer.MediaHelper.csproj\") -c Release -r $Rid --self-contained true", shared);
        foreach (var file in ShippedMediaHelper.Files(windows: true).Concat(ShippedMediaHelper.Files(windows: false)))
            Assert.Contains("\"" + file + "\"", shared);
        Assert.Contains("($f.Name -eq \"Viewer.MediaHelper\")", package);   // the Linux launcher is packed as an executable
        // the scan's count of passed tests: the five shipping tests of the class and the three of the helper
        Assert.Matches(new Regex(@"notmatch ""Passed:\\s\+8,"""), package);
    }

    [Fact]
    public void A_development_build_started_with_no_test_helper_plays_with_the_packaged_one()
    {
        // started plainly, a development build has no NV_MEDIA_TEST_HELPER: a click on a face with video must find the helper where a shipping build finds it
        string surfaces = Source("host", "Viewer.Godot", "Main.MediaSurfaces.cs");
        var development = Regex.Match(surfaces, @"void LookForMediaHelper\(\).*?#if NV_AUTOMATION(?<body>[^#]*)#else", RegexOptions.Singleline).Groups["body"].Value;
        Assert.Matches(new Regex(@"NV_MEDIA_TEST_HELPER.*else if \(VideoPackFolder\(\) is not null\s*&& ShippedMediaHelper\.Find\(.*MediaHelperClient\.ForProgram\(", RegexOptions.Singleline), development);
    }

    [Fact]
    public void The_development_export_is_given_the_helper_by_the_step_the_shipping_export_uses()
    {
        string s1 = Source("tools", "s1.ps1");
        int export = s1.IndexOf("--export-debug windows-dev", StringComparison.Ordinal);
        Assert.True(export >= 0);
        Assert.Matches(new Regex(@"& powershell -NoProfile -ExecutionPolicy Bypass -File \$helperScript -Repo \$repo -DataFolder \(Join-Path \$devBuild ""data_Viewer\.Godot_windows_x86_64""\)"), s1[export..]);
        Assert.Contains("Add-Case \"helper_files_dev\" \"FAIL\"", s1[export..]);
    }

    [Fact]
    public void A_click_that_finds_no_helper_to_play_with_says_so()
    {
        string packs = Source("host", "Viewer.Godot", "Main.MediaPacks.cs");
        Assert.Matches(new Regex(@"Log\.Info\(""media\.pack\.resume-failed""\);\s*_mediaNotes\.Enqueue\(\(""media\.note\.noplayer"", 0\)\);"), packs);
        Assert.Matches("\"media.note.noplayer\": \"[^\"]{10,}", Source("host", "Viewer.Shell", "Strings", "en.json"));
    }

    [Fact]
    public void The_helpers_test_only_ways_exist_in_a_debug_build_alone()
    {
        string program = Source("host", "Viewer.MediaHelper", "Program.cs");
        // the refusal runs first, before the helper reads its input or touches anything
        Assert.Matches(new Regex(@"HelperOptions\.Refusal\(args, testBuild: (testBuild|true|false)\)"), program);
        Assert.Matches(new Regex(@"#if DEBUG[^#]*?--test-trust-root"), program);
        // the trust root and the stay-on switch are named only inside a DEBUG block
        foreach (var name in new[] { "NV_MEDIA_TEST_TRUST_ROOT", "TestRoots =", "\"--ignore-input-end\"" })
            foreach (Match m in Regex.Matches(program, Regex.Escape(name)))
            {
                string before = program[..m.Index];
                int open = before.LastIndexOf("#if DEBUG", StringComparison.Ordinal);
                int close = before.LastIndexOf("#endif", StringComparison.Ordinal);
                Assert.True(open > close, name + " is outside #if DEBUG");
            }
    }

    [Fact]
    public void With_no_pack_the_shipping_build_makes_no_helper_client_and_draws_no_test_pattern()
    {
        string surfaces = Source("host", "Viewer.Godot", "Main.MediaSurfaces.cs");
        // the helper from the environment variable is a development build's way, and the packaged helper is used only when a pack is installed
        Assert.Matches(new Regex(@"#if NV_AUTOMATION[^#]*NV_MEDIA_TEST_HELPER[^#]*#else"), surfaces);
        Assert.Matches(new Regex(@"#else[^#]*VideoPackFolder\(\) is not null[^#]*ShippedMediaHelper\.Find\([^#]*#endif"), surfaces);
        // the plan with no pack (the test pattern on every face) is a development build's alone
        string plan = surfaces[surfaces.IndexOf("if (media.Video is null)", StringComparison.Ordinal)..];
        plan = plan[..plan.IndexOf("int side = TestSurfaceSide", StringComparison.Ordinal)];
        Assert.Matches(new Regex(@"#if NV_AUTOMATION\s*wanted = session is null \? \[\] : MediaSurfacePlan\.Wanted\(parcel, objects, id => session\.World\.ObjectByFullId\(id\) is not null\);\s*#else\s*wanted = \[\];\s*#endif"), plan);
        Assert.Single(Regex.Matches(surfaces, @"MediaSurfacePlan\.Wanted\(parcel, objects, id => session\.World\.ObjectByFullId\(id\) is not null\)"));
    }
}
