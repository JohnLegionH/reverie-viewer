// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;

namespace Viewer.Core.Tests;

/// <summary>The texture fuzz driver of the decode probe (<c>fuzz</c>): it runs its cases in children of itself.</summary>
public sealed class TextureFuzzDriverTests
{
    /// <summary>The probe's own executable is what <c>dotnet run</c> starts; the driver's children must run their cases from there too.</summary>
    [Fact]
    public void The_fuzz_driver_started_as_its_own_executable_runs_cases()
    {
        var (exit, output) = Drive("5");
        Assert.DoesNotContain("HIT crash", output);
        Assert.DoesNotContain("\"cases\": 0,", output);
        Assert.True(exit == 0, output);
    }

    [Fact]
    public void A_fuzz_run_that_runs_no_case_fails()
    {
        var (exit, output) = Drive("0");
        Assert.Contains("\"cases\": 0,", output);
        Assert.True(exit != 0, output);
    }

    private static (int Exit, string Output) Drive(string seconds)
    {
        Assert.True(File.Exists(TestPaths.DecodeProbeDll), $"probe not built: {TestPaths.DecodeProbeDll}");
        var sources = Directory.CreateTempSubdirectory("texture-fuzz-sources-").FullName;
        var (made, text) = ChildProcess.Run(ChildProcess.DotnetHost, [TestPaths.DecodeProbeDll, "own", "--out", sources], TimeSpan.FromMinutes(2));
        Assert.True(made == 0, text);
        string executable = Path.ChangeExtension(TestPaths.DecodeProbeDll, OperatingSystem.IsWindows() ? ".exe" : null);
        var work = Directory.CreateTempSubdirectory("texture-fuzz-").FullName;
        return ChildProcess.Run(executable, ["fuzz", "--sources", sources, "--seconds", seconds, "--batch", "5", "--levels", "0", "--work", work],
            TimeSpan.FromMinutes(2));
    }
}
