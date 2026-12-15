// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Every shipping export a release is packed from, Windows and Linux alike, is free of the developer tools: no automation type,
/// enable string, automation script, circuit-closing call or development-only switch (the same scan as <see cref="ExportScanTests"/>,
/// whose negative control proves the scan can see them). The release packaging script (tools\package.ps1) exports each platform
/// into its own folder under one root, points NV_SHIP_EXPORTS at that root and runs this class before it packs anything; without
/// the variable the class skips with its reason. Each export also carries the media helper program (the packaging script puts its four files into
/// the export's runtime folder) and nothing of the video engine: no engine library, no plugins folder, no pack, no test clip, and a helper built
/// as a release, which knows no test switch.
/// </summary>
public class ShippingExportsScanTests
{
    /// <summary>The platform folders a release is made of, named as the packages name them.</summary>
    public static readonly string[] Platforms = ["windows-x86_64", "linux-x86_64", "linux-arm64"];

    private static string Root => Environment.GetEnvironmentVariable("NV_SHIP_EXPORTS") ?? "";

    /// <summary>The export's managed data folder (data_&lt;assembly&gt;_&lt;platform&gt;_&lt;arch&gt;) and its pack, or nulls when absent.</summary>
    private static (string? DataDir, string? Pck) Locate(string platform)
    {
        var dir = Path.Combine(Root, platform);
        if (!Directory.Exists(dir))
            return (null, null);
        var data = Directory.GetDirectories(dir, "data_Viewer.Godot_*");
        var pck = Path.Combine(dir, "Reverie.pck");
        return (data.Length == 1 ? data[0] : null, File.Exists(pck) ? pck : null);
    }

    [ShippingExportsFact]
    public void Every_release_platform_has_an_export_to_scan()
    {
        var missing = Platforms.Where(p => Locate(p) is not ({ } _, { } _)).ToList();
        Assert.Empty(missing);   // a scan that finds no export proves nothing
    }

    [ShippingExportsTheory]
    [InlineData("windows-x86_64")]
    [InlineData("linux-x86_64")]
    [InlineData("linux-arm64")]
    public void The_shipping_export_contains_no_developer_tools(string platform)
    {
        var (data, pck) = Locate(platform);
        Assert.NotNull(data);
        Assert.NotNull(pck);
        var f = ExportScanTests.Scan(data!, pck!);
        Assert.Empty(f.Types);
        Assert.Empty(f.Strings);
        Assert.Empty(f.Files);
        Assert.Empty(f.Calls);
        Assert.Empty(f.Switches);
    }

    [ShippingExportsTheory]
    [InlineData("windows-x86_64")]
    [InlineData("linux-x86_64")]
    [InlineData("linux-arm64")]
    public void The_shipping_export_carries_the_helper_and_nothing_of_the_engine(string platform)
    {
        var (data, _) = Locate(platform);
        Assert.NotNull(data);
        Assert.Empty(ExportHelperScan.Problems(Path.Combine(Root, platform), data!, platform.StartsWith("windows", StringComparison.Ordinal)));
    }

    [ShippingExportsWindowsFact]
    public void The_exported_helper_runs_on_the_exports_own_runtime_and_refuses_every_test_switch()
    {
        var (data, _) = Locate("windows-x86_64");
        Assert.NotNull(data);
        string program = Path.Combine(data!, "Viewer.MediaHelper.exe");
        // started with no argument, as the viewer does: it says it is ready and ends when told to
        var (ready, code) = Run(program, [], "quit");
        Assert.StartsWith("ready ", ready);
        Assert.Equal(0, code);
        // a release helper takes no argument: each test switch ends it at once with its refusal and no ready line
        foreach (var arguments in new[] { new[] { "--test-trust-root", "x.pem" }, new[] { "--ignore-input-end" }, new[] { "--anything" } })
        {
            var (said, refusedCode) = Run(program, arguments, "quit");
            Assert.Equal("", said);
            Assert.Equal(2, refusedCode);
        }
    }

    private static (string Out, int Code) Run(string program, string[] arguments, string input)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        try
        {
            try
            {
                process.StandardInput.WriteLine(input);
                process.StandardInput.Close();
            }
            catch (IOException) { }   // a helper that refuses its arguments may be gone before its input is written
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(60_000)) Assert.Fail("the helper did not end");
            return (output.Result.Trim(), process.ExitCode);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}

/// <summary>
/// What a shipping export may hold of the media helper: its four files in the runtime folder, built as a release, every runtime file it names
/// present in that folder, and nothing of the video engine. A list of what is wrong, empty when the export is right.
/// </summary>
internal static class ExportHelperScan
{
    private static readonly string[] TestOnlyStrings = ["test-trust-root", "ignore-input-end", "NV_MEDIA_TEST_TRUST_ROOT"];
    private static readonly string[] ClipExtensions = [".mp4", ".m4v", ".webm", ".ogv", ".mkv", ".avi", ".mov"];

    public static List<string> Problems(string exportDir, string dataDir, bool windows)
    {
        var problems = new List<string>();
        foreach (var file in ShippedMediaHelper.Files(windows))
            if (!File.Exists(Path.Combine(dataDir, file)))
                problems.Add("helper file missing: " + file);
        if (problems.Count == 0)
        {
            string dll = Path.Combine(dataDir, ShippedMediaHelper.Name + ".dll");
            var bytes = File.ReadAllBytes(dll);
            foreach (var text in TestOnlyStrings)
                if (Contains(bytes, Encoding.UTF8.GetBytes(text)) || Contains(bytes, Encoding.Unicode.GetBytes(text)))
                    problems.Add("helper knows a test-only name (not a release build): " + text);
            using (var asm = AssemblyDefinition.ReadAssembly(dll))
                foreach (var attribute in asm.CustomAttributes.Where(a => a.AttributeType.Name == "DebuggableAttribute"))
                    if (attribute.ConstructorArguments.Count == 1 && attribute.ConstructorArguments[0].Value is int modes && (modes & 0x100) != 0)   // DisableOptimizations
                        problems.Add("helper is a debug build (optimisations are off)");
            // the runtime files the helper's own list names must be in the folder it runs from: it uses the export's runtime and brings none
            using var deps = JsonDocument.Parse(File.ReadAllText(Path.Combine(dataDir, ShippedMediaHelper.Name + ".deps.json")));
            foreach (var target in deps.RootElement.GetProperty("targets").EnumerateObject())
                foreach (var library in target.Value.EnumerateObject())
                    foreach (var kind in new[] { "runtime", "native" })
                        if (library.Value.TryGetProperty(kind, out var assets))
                            foreach (var asset in assets.EnumerateObject())
                            {
                                string name = Path.GetFileName(asset.Name);
                                if (!File.Exists(Path.Combine(dataDir, name)))
                                    problems.Add("helper names a runtime file the export does not hold: " + name);
                            }
        }
        foreach (var path in Directory.EnumerateFileSystemEntries(exportDir, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(path);
            string relative = Path.GetRelativePath(exportDir, path);
            if (relative.StartsWith("appdata", StringComparison.OrdinalIgnoreCase)) continue;   // a run's own state is not part of the export
            if (name.StartsWith("libvlc", StringComparison.OrdinalIgnoreCase) || name.StartsWith("video-pack", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || ClipExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
                || (Directory.Exists(path) && name.Equals("plugins", StringComparison.OrdinalIgnoreCase)))
                problems.Add("the export holds the engine, a pack or a clip: " + relative);
        }
        return problems;
    }

    private static bool Contains(byte[] hay, byte[] needle) => hay.AsSpan().IndexOf(needle) >= 0;
}

public sealed class ShippingExportsWindowsFactAttribute : FactAttribute
{
    public ShippingExportsWindowsFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NV_SHIP_EXPORTS")))
            Skip = "the release exports are scanned by tools\\package.ps1 (NV_SHIP_EXPORTS names their folder), never a stale set";
        else if (!OperatingSystem.IsWindows())
            Skip = "the Windows export's helper can only be run on Windows";
    }
}

public sealed class ShippingExportsFactAttribute : FactAttribute
{
    public ShippingExportsFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NV_SHIP_EXPORTS")))
            Skip = "the release exports are scanned by tools\\package.ps1 (NV_SHIP_EXPORTS names their folder), never a stale set";
    }
}

public sealed class ShippingExportsTheoryAttribute : TheoryAttribute
{
    public ShippingExportsTheoryAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NV_SHIP_EXPORTS")))
            Skip = "the release exports are scanned by tools\\package.ps1 (NV_SHIP_EXPORTS names their folder), never a stale set";
    }
}
