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

    [Theory]
    [InlineData("package.ps1")]
    [InlineData("s1.ps1")]
    public void Both_the_package_script_and_the_shipping_export_add_the_helper_through_the_shared_script(string script)
    {
        string text = Tool(script);
        Assert.Contains("add-media-helper.ps1", text);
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
}
