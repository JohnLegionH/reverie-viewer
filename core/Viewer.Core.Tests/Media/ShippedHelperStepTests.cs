// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// The export folder of a shipping build and the one a package is made from get the media helper through one script, so the two cannot differ,
/// and a shipping build that lacks a helper file fails its own check.
/// </summary>
public sealed class ShippedHelperStepTests
{
    private static string Tool(string name) => File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "tools", name));

    /// <summary>A script's lines without the comment lines, so a comment that names the helper script cannot stand in for the call.</summary>
    private static string Code(string name) =>
        string.Join("\n", Tool(name).Split('\n').Where(line => !line.TrimStart().StartsWith('#')));

    [Theory]
    [InlineData("package.ps1")]
    [InlineData("s1.ps1")]
    public void Both_the_package_script_and_the_shipping_export_add_the_helper_through_the_shared_script(string script)
    {
        string text = Tool(script);
        Assert.Contains("add-media-helper.ps1", Code(script));   // in a line of code, not only in a comment
        // the file list lives in the shared script only, so neither can drift from the other
        Assert.DoesNotContain("Viewer.MediaHelper.runtimeconfig.json", text);
        Assert.DoesNotContain("Viewer.MediaHelper.deps.json", text);
    }

    [Fact]
    public void The_shared_script_names_exactly_the_four_files_the_viewer_looks_for()
    {
        string text = Tool("add-media-helper.ps1");
        foreach (bool windows in new[] { true, false })
            foreach (var file in ShippedMediaHelper.Files(windows))
                Assert.Contains($"\"{file}\"", text);
        Assert.Contains("-c Release", text);
        Assert.Contains("--self-contained true", text);
    }

    [Fact]
    public void The_shipping_export_stage_fails_when_a_helper_file_is_missing()
    {
        string s1 = Tool("s1.ps1");
        var check = Regex.Match(s1, "Add-Case \"helper_files\" \"FAIL\"");
        Assert.True(check.Success, "s1.ps1 must record a failing case when the export lacks a helper file");
        Assert.Contains("Viewer.MediaHelper.dll", Tool("add-media-helper.ps1"));
        Assert.Contains("-Test", s1);   // it asks the shared script to check the folder (the same four names), not a list of its own
    }

    [Fact]
    public void The_notice_for_the_helpers_launcher_does_not_say_host_program_twice()
    {
        string notices = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "THIRD-PARTY-NOTICES.md"));
        Assert.DoesNotMatch(new Regex(@"host program[\s,.)]+host program", RegexOptions.IgnoreCase), notices);
        Assert.Contains("Microsoft.NETCore.App.Host", notices);
    }

    // ---- the step itself, run for real (it is asked to check a folder, never to build)

    private static (int ExitCode, string Output) RunStep(string dataFolder, string os) =>
        ChildProcess.Run("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(TestPaths.RepoRoot, "tools", "add-media-helper.ps1"),
             "-Repo", TestPaths.RepoRoot, "-DataFolder", dataFolder, "-Os", os, "-Test"],
            TimeSpan.FromMinutes(2), new Dictionary<string, string?>());

    private static string FolderWith(bool windows, string? without = null)
    {
        string folder = TestTemp.NewFolder("helper-step");
        foreach (var file in ShippedMediaHelper.Files(windows).Where(f => f != without))
            File.WriteAllText(Path.Combine(folder, file), "x");
        return folder;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_step_accepts_a_folder_that_holds_the_four_files_the_viewer_looks_for(bool windows)
    {
        var run = RunStep(FolderWith(windows), windows ? "windows" : "linux");
        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Contains("4 files", run.Output);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    public void The_step_fails_and_names_the_file_when_any_one_of_the_four_is_missing(bool windows, int which)
    {
        string dropped = ShippedMediaHelper.Files(windows)[which];
        var run = RunStep(FolderWith(windows, without: dropped), windows ? "windows" : "linux");
        Assert.Equal(1, run.ExitCode);
        Assert.Contains("add-media-helper: missing from", run.Output);   // the step's own message, not a later error of the script
        Assert.Contains(dropped, run.Output);
        Assert.DoesNotContain("Cannot find path", run.Output);   // it stopped at its own check, it did not go on to fail on the missing file
    }

    [Fact]
    public void The_step_fails_for_a_system_whose_files_are_not_the_ones_in_the_folder()
    {
        Assert.Equal(1, RunStep(FolderWith(windows: false), "windows").ExitCode);   // the launcher's name differs between the systems
        Assert.Equal(1, RunStep(FolderWith(windows: true), "linux").ExitCode);
    }

    [Fact]
    public void The_step_fails_when_the_runtime_folder_is_not_there()
    {
        var run = RunStep(TestTemp.NewFolderPath("helper-step-none"), "windows");
        Assert.Equal(1, run.ExitCode);
        Assert.Contains("no runtime folder", run.Output);
    }

    // ---- the two calls of the step: lines of code, and what each does when the step fails

    [Fact]
    public void The_shipping_export_calls_the_step_checks_an_existing_export_with_Test_and_fails_its_own_case_when_the_step_fails()
    {
        string code = Code("s1.ps1");
        Assert.Matches(@"\$helperScript = Join-Path \$PSScriptRoot ""add-media-helper\.ps1""", code);
        Assert.Contains("if ($existing) { $helperArgs += \"-Test\" }", code);
        Assert.Matches(@"\$helperOutput = & powershell [^\n]*-File \$helperScript @helperArgs\s*\n\s*if \(\$LASTEXITCODE -ne 0\) \{\s*\n\s*Add-Case ""helper_files"" ""FAIL""[^\n]*\n\s*Write-JUnit\s*\n\s*exit 1", code);
        Assert.Contains("\"-Rid\", \"win-x64\", \"-Os\", \"windows\", \"-WorkFolder\"", code);   // the export is for Windows x64: the helper is built for it
    }

    [Fact]
    public void The_package_script_calls_the_step_for_each_system_and_stops_when_it_fails()
    {
        string code = Code("package.ps1");
        Assert.Matches(@"& powershell [^\n]*-File \(Join-Path \$PSScriptRoot ""add-media-helper\.ps1""\)[^\n]*-DataFolder \$data\[0\]\.FullName -Rid \$t\.Rid -Os \$t\.Os -WorkFolder \$helperOut[^\n]*\n\s*if \(\$LASTEXITCODE -ne 0\) \{[^\n]*exit 1", code);
    }
}
