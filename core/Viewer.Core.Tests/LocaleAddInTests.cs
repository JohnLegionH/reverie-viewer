// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The Windows locale add-in (native/reverie-locale): a small engine extension that sets the msvcrt.dll locale to "C" when
/// the engine loads it, before shaders are compiled. The built file is committed, so these tests hold it to its recorded
/// SHA-256, and hold the exports to carrying it on Windows and not on Linux (tools/assert-locale-addin.ps1).
/// </summary>
public class LocaleAddInTests : IDisposable
{
    private const string Dll = "host/Viewer.Godot/native_locale/reverie_locale.dll";
    private const string Extension = "host/Viewer.Godot/native_locale/reverie_locale.gdextension";
    private const string HashFile = "native/reverie-locale/reverie_locale.dll.sha256";

    private readonly string _dir = TestTemp.NewFolder("locale-addin");

    public void Dispose() => TestTemp.Delete(_dir);

    private static string Repo(string relative) => Path.Combine(TestPaths.RepoRoot, relative.Replace('/', Path.DirectorySeparatorChar));

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [Fact]
    public void TheCommittedAddInMatchesItsRecordedHash()
    {
        Assert.True(File.Exists(Repo(Dll)), "the built add-in is missing: " + Dll);
        Assert.True(File.Exists(Repo(HashFile)), "the recorded hash is missing: " + HashFile);
        var recorded = File.ReadAllText(Repo(HashFile)).Split(' ', '\r', '\n')[0];
        Assert.Equal(recorded, Sha256(Repo(Dll)));
    }

    [Fact]
    public void TheExtensionNamesAWindowsX64LibraryOnly()
    {
        Assert.True(File.Exists(Repo(Extension)), "missing: " + Extension);
        var lines = File.ReadAllLines(Repo(Extension)).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith(';')).ToArray();
        var libraries = lines.SkipWhile(l => l != "[libraries]").Skip(1).TakeWhile(l => !l.StartsWith('[')).ToArray();
        Assert.Equal(["windows.x86_64 = \"res://native_locale/reverie_locale.dll\""], libraries);
        Assert.Contains("entry_symbol = \"reverie_locale_init\"", lines);
    }

    [Theory]
    [InlineData("windows-desktop", false)]
    [InlineData("windows-dev", false)]
    [InlineData("linux-x86_64", true)]
    [InlineData("linux-arm64", true)]
    public void OnlyTheLinuxPresetsLeaveTheAddInOut(string preset, bool leftOut)
    {
        var lines = File.ReadAllLines(Repo("host/Viewer.Godot/export_presets.cfg"));
        var block = lines.SkipWhile(l => l != $"name=\"{preset}\"").TakeWhile(l => !l.StartsWith("[preset.")).ToArray();
        var exclude = Assert.Single(block, l => l.StartsWith("exclude_filter="));
        Assert.Equal(leftOut, exclude.Contains("native_locale/*"));
    }

    /// <summary>
    /// A made-up export folder: the add-in beside the program, and a pack that holds the extension file's path as a line of the
    /// engine's extension list ("listed"), only as the file's own entry, which loads nothing ("entry"), or not at all ("none").
    /// </summary>
    private string MadeUpExport(bool dll, string pack, bool spoiled = false)
    {
        const string path = "res://native_locale/reverie_locale.gdextension";
        var dir = Path.Combine(_dir, $"export-{dll}-{pack}-{spoiled}");
        Directory.CreateDirectory(dir);
        var holds = pack switch { "listed" => $"x {path}\ny", "entry" => $"x {path}\0y", _ => "x y" };
        File.WriteAllBytes(Path.Combine(dir, "Reverie.pck"), Encoding.ASCII.GetBytes(holds));
        if (dll)
        {
            Assert.True(File.Exists(Repo(Dll)), "the built add-in is missing: " + Dll);
            var target = Path.Combine(dir, "reverie_locale.dll");
            File.Copy(Repo(Dll), target);
            if (spoiled) File.AppendAllText(target, "x");
        }
        return dir;
    }

    private static (int Exit, string Output) RunCheck(string export, string os)
    {
        var script = Repo("tools/assert-locale-addin.ps1");
        Assert.True(File.Exists(script), "missing: tools/assert-locale-addin.ps1");
        var start = new ProcessStartInfo("powershell") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Path", export, "-Os", os }) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd() + error.Result;
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    [Theory]
    [InlineData("windows", true, "listed", false, 0)]
    [InlineData("windows", false, "listed", false, 1)]  // the library is missing
    [InlineData("windows", true, "entry", false, 1)]    // the path is in the pack but not in the extension list: not loaded
    [InlineData("windows", true, "listed", true, 1)]    // not the committed build
    [InlineData("linux", false, "none", false, 0)]
    [InlineData("linux", true, "none", false, 1)]
    [InlineData("linux", false, "listed", false, 1)]
    [InlineData("linux", false, "entry", false, 1)]
    public void TheExportCheck(string os, bool dll, string pack, bool spoiled, int exit)
    {
        if (!OperatingSystem.IsWindows()) return;
        var run = RunCheck(MadeUpExport(dll, pack, spoiled), os);
        Assert.True(run.Exit == exit, $"exit {run.Exit}, expected {exit}: {run.Output}");
    }
}
