// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;
using Xunit.Abstractions;

namespace Viewer.Core.Tests;

/// <summary>A run of one section of tools\render.ps1 with a failed case exits non-zero. Every section ends with Exit-Render, so
/// the function is taken out of the script as it stands and run over given cases, with nothing drawn and nothing started.</summary>
public sealed class RenderExitCodeTests
{
    private readonly ITestOutputHelper _out;
    public RenderExitCodeTests(ITestOutputHelper output) { _out = output; }

    [Theory]
    [InlineData("'PASS','FAIL'", 0, 1)]
    [InlineData("'FAIL'", 0, 1)]
    [InlineData("'PASS','SKIP'", 0, 0)]
    [InlineData("'PASS','FAIL'", 2, 2)]
    public void A_section_that_ends_with_a_failed_case_exits_non_zero(string statuses, int asked, int expected)
    {
        string script = Path.Combine(TestPaths.RepoRoot, "tools", "render.ps1").Replace("'", "''");
        string run = string.Join("; ",
            "$ast = [System.Management.Automation.Language.Parser]::ParseFile('" + script + "', [ref]$null, [ref]$null)",
            "$f = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Exit-Render' }, $true)",
            "Invoke-Expression $f.Extent.Text",
            "function Write-JUnit {}",
            "function Invoke-CrashTrim {}",
            "function Stop-StartedProcesses { return $true }",
            "$cases = @(" + statuses + ") | ForEach-Object { [pscustomobject]@{ Status = $_ } }",
            "Exit-Render " + asked);
        var (code, output) = ChildProcess.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", run], TimeSpan.FromSeconds(90));
        _out.WriteLine(output);
        Assert.Equal(expected, code);
    }
}
