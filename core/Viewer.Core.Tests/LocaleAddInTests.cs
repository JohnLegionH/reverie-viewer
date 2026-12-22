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

    /// <summary>A made-up export folder: the add-in beside the program and a pack that names its extension file.</summary>
    private string MadeUpExport(bool dll, bool named, bool spoiled = false)
    {
        var dir = Path.Combine(_dir, $"export-{dll}-{named}-{spoiled}");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "Reverie.pck"), Encoding.ASCII.GetBytes(named ? "x res://native_locale/reverie_locale.gdextension y" : "x y"));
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
    [InlineData("windows", true, true, false, 0)]
    [InlineData("windows", false, true, false, 1)]   // the library is missing
    [InlineData("windows", true, false, false, 1)]   // the pack does not name the extension, so the engine would not load it
    [InlineData("windows", true, true, true, 1)]     // not the committed build
    [InlineData("linux", false, false, false, 0)]
    [InlineData("linux", true, false, false, 1)]
    [InlineData("linux", false, true, false, 1)]
    public void TheExportCheck(string os, bool dll, bool named, bool spoiled, int exit)
    {
        if (!OperatingSystem.IsWindows()) return;
        var run = RunCheck(MadeUpExport(dll, named, spoiled), os);
        Assert.True(run.Exit == exit, $"exit {run.Exit}, expected {exit}: {run.Output}");
    }
}
