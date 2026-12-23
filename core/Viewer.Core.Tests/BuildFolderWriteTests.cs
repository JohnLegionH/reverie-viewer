// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;
using Xunit.Abstractions;

namespace Viewer.Core.Tests;

/// <summary>
/// A build's files are hard-linked into launch folders and kept copies, so a script that writes into a build folder must never write into an
/// existing file: it writes a new one and renames it into place. (The engine's own export writes new files itself.) Each test links a file of a made-up build, runs the script, and checks the
/// linked copy. The runs use a copy of the tools folder whose godot.ps1 is a stand-in that writes the export's files; nothing is
/// built or started. Each test has its own temp folder, so they run in parallel.
/// </summary>
public sealed class BuildFolderWriteTests
{
    private readonly ITestOutputHelper _out;
    public BuildFolderWriteTests(ITestOutputHelper output) { _out = output; }

    private const string Data = "data_Viewer.Godot_windows_x86_64";

    private sealed class Rig
    {
        public readonly string Root = TestTemp.NewFolder("build-write");
        public string Tools => Path.Combine(Root, "tools");
        public string Build => Path.Combine(Root, "host", "Viewer.Godot", "build");
        public string Kept => Path.Combine(Root, "kept");
        public string Characters => Path.Combine(Root, "characters");

        public Rig(bool realHelperStep = false)
        {
            Directory.CreateDirectory(Tools);
            foreach (var f in Directory.GetFiles(Path.Combine(TestPaths.RepoRoot, "tools"), "*.ps1"))
                File.Copy(f, Path.Combine(Tools, Path.GetFileName(f)));
            string q(string s) => "'" + s.Replace("'", "''") + "'";
            File.WriteAllText(Path.Combine(Tools, "godot.ps1"), string.Join("\r\n",
                "param([Parameter(ValueFromRemainingArguments)]$rest)",
                "if (($rest -join ' ') -notmatch '--export-release') { exit 0 }",
                "$b = " + q(Build),
                "New-Item -ItemType Directory -Force -Path (Join-Path $b '" + Data + "') | Out-Null",
                "foreach ($n in 'Reverie.exe','Reverie.console.exe','Reverie.pck','" + Data + "\\Viewer.Godot.dll') { [IO.File]::WriteAllText((Join-Path $b $n), 'new') }",
                "[IO.File]::WriteAllText((Join-Path $b '" + Data + "\\Viewer.Godot.runtimeconfig.json'), '{\"runtimeOptions\":{}}')",
                "exit 0") + "\r\n");
            // the helper step builds a real project: the stand-in puts the four helper files where the real one does (the script itself runs in the real S-1 and package runs)
            if (!realHelperStep) File.WriteAllText(Path.Combine(Tools, "add-media-helper.ps1"), string.Join("\r\n",
                "param([string]$Repo, [string]$DataFolder, [string]$Rid, [string]$Os, [string]$WorkFolder, [switch]$Test)",
                "foreach ($n in 'Viewer.MediaHelper.exe','Viewer.MediaHelper.dll','Viewer.MediaHelper.deps.json','Viewer.MediaHelper.runtimeconfig.json') { [IO.File]::WriteAllText((Join-Path $DataFolder $n), 'new') }",
                "Write-Output 'stand-in helper step'",
                "exit 0") + "\r\n");
            foreach (var guard in new[] { "assert-joltc.ps1", "assert-no-linden.ps1", "assert-locale-addin.ps1" })
                File.WriteAllText(Path.Combine(Tools, guard), "Write-Output 'stand-in guard'\r\nexit 0\r\n");
            foreach (var read in new[] { "core/Viewer.Core/Identity/ViewerIdentity.cs", "core/Viewer.Core/Viewer.Core.csproj" })   // package.ps1 reads these
                Write(Path.Combine(Root, read), File.ReadAllText(Path.Combine(TestPaths.RepoRoot, read)));
            Write(Path.Combine(Root, "ThirdPartyLicenses", "character-NOTICE.txt"), "new notice");
            Write(Path.Combine(Characters, "a.xml"), "new");
            Write(Path.Combine(Root, "godot-stand-in.exe"), "");
            foreach (var git in new[] { new[] { "init", "-q" }, new[] { "-c", "user.name=Test User", "-c", "user.email=test@example.org", "commit", "-q", "--allow-empty", "-m", "x" } })
            {
                var run = ChildProcess.Run("git", new[] { "-C", Root }.Concat(git).ToArray(), TimeSpan.FromMinutes(1), new Dictionary<string, string?>());
                Assert.True(run.ExitCode == 0, run.Output);
            }
        }

        public static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        /// <summary>Puts a file in the build and a hard link to it among the kept copies; returns both paths.</summary>
        public (string InBuild, string Link) Plant(string rel, string text, string? build = null)
        {
            string file = Path.Combine(build ?? Build, rel);
            Write(file, text);
            string link = Path.Combine(Kept, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            var run = ChildProcess.Run("cmd.exe", new[] { "/c", "mklink", "/H", link, file }, TimeSpan.FromMinutes(1), new Dictionary<string, string?>());
            Assert.True(run.ExitCode == 0, run.Output);
            return (file, link);
        }

        public (int ExitCode, string Output) Run(string script, params string[] args)
        {
            var all = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Tools, script) };
            all.AddRange(args);
            var env = new Dictionary<string, string?> { ["CLAIM_TOKEN"] = null, ["NV_CLAIM_CHECK_SCRIPT"] = null, ["NV_CHARACTER_DIR"] = Characters, ["NV_EXPORT_BUILD"] = null };
            return ChildProcess.Run("powershell.exe", all, TimeSpan.FromMinutes(2), env);
        }
    }

    private (int ExitCode, string Output) Export(Rig r)
    {
        var run = r.Run("s1.ps1", "-ExportOnly", "-GodotExe", Path.Combine(r.Root, "godot-stand-in.exe"));
        _out.WriteLine($"exit {run.ExitCode}\n{run.Output}");
        return run;
    }

    [Fact]
    public void The_build_stamp_is_written_as_a_new_file()
    {
        var r = new Rig();
        var stamp = r.Plant("build-stamp.txt", "commit=old\n");
        var run = Export(r);
        Assert.Equal(0, run.ExitCode);
        Assert.Matches("^commit=[0-9a-f]{40}\n$", File.ReadAllText(stamp.InBuild));
        Assert.Equal("commit=old\n", File.ReadAllText(stamp.Link));
    }

    [Fact]
    public void The_avatar_data_folder_is_copied_as_new_files()
    {
        var r = new Rig();
        var data = r.Plant("character\\a.xml", "old");
        var notice = r.Plant("character\\NOTICE.txt", "old notice");
        var run = Export(r);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal("new", File.ReadAllText(data.InBuild));
        Assert.Equal("new notice", File.ReadAllText(notice.InBuild));
        Assert.Equal("old", File.ReadAllText(data.Link));
        Assert.Equal("old notice", File.ReadAllText(notice.Link));
    }

    [Fact]
    public void A_read_only_avatar_data_source_is_still_copied()
    {
        var r = new Rig();
        var data = r.Plant("character\\a.xml", "old");
        string source = Path.Combine(r.Characters, "a.xml");
        File.SetAttributes(source, FileAttributes.ReadOnly);
        try
        {
            var run = Export(r);
            Assert.Equal(0, run.ExitCode);
            Assert.Equal("new", File.ReadAllText(data.InBuild));
            Assert.Equal("old", File.ReadAllText(data.Link));
            Assert.False(File.Exists(data.InBuild + ".write-new"));
            Assert.False(File.GetAttributes(data.InBuild).HasFlag(FileAttributes.ReadOnly));
            Assert.True(File.GetAttributes(source).HasFlag(FileAttributes.ReadOnly));
        }
        finally { File.SetAttributes(source, FileAttributes.Normal); }
    }

    [Fact]
    public void Packaging_an_export_made_before_copies_the_avatar_data_as_new_files()
    {
        var r = new Rig();
        string exports = Path.Combine(r.Root, "exports");
        string export = Path.Combine(exports, "windows-x86_64");
        Rig.Write(Path.Combine(export, "Reverie.exe"), "not a real program");
        var data = r.Plant("character\\a.xml", "old", export);
        var notice = r.Plant("character\\NOTICE.txt", "old notice", export);
        var run = r.Run("package.ps1", "-Exports", exports, "-OutDir", TestTemp.NewFolderPath("build-write-out"), "-Platforms", "windows-x86_64", "-NoExport");
        _out.WriteLine($"exit {run.ExitCode}\n{run.Output}");
        Assert.Contains("avatar  windows-x86_64", run.Output);   // the copy happened; a later step stops on the stand-in export
        Assert.Equal("new", File.ReadAllText(data.InBuild));
        Assert.Equal("new notice", File.ReadAllText(notice.InBuild));
        Assert.Equal("old", File.ReadAllText(data.Link));
        Assert.Equal("old notice", File.ReadAllText(notice.Link));
    }

    // ---- an export made before is checked by the real helper step (the rig's stand-in step is blind to the helper's files)

    private static readonly string[] HelperFiles = ["Viewer.MediaHelper.exe", "Viewer.MediaHelper.dll", "Viewer.MediaHelper.deps.json", "Viewer.MediaHelper.runtimeconfig.json"];

    private (int ExitCode, string Output) CheckExistingExport(Rig r, string? without)
    {
        string dataFolder = Path.Combine(r.Build, Data);
        Directory.CreateDirectory(dataFolder);
        foreach (var n in new[] { "Reverie.exe", "Reverie.console.exe", "Reverie.pck" }) Rig.Write(Path.Combine(r.Build, n), "new");
        Rig.Write(Path.Combine(dataFolder, "Viewer.Godot.dll"), "new");
        Rig.Write(Path.Combine(dataFolder, "Viewer.Godot.runtimeconfig.json"), "{\"runtimeOptions\":{}}");
        foreach (var n in HelperFiles.Where(f => f != without)) Rig.Write(Path.Combine(dataFolder, n), "helper");
        var run = r.Run("s1.ps1", "-ExportOnly", "-BuildFolder", r.Build, "-GodotExe", Path.Combine(r.Root, "godot-stand-in.exe"));
        _out.WriteLine($"exit {run.ExitCode}\n{run.Output}");
        return run;
    }

    [Fact]
    public void An_export_that_holds_the_four_helper_files_passes_the_helper_case()
    {
        var run = CheckExistingExport(new Rig(realHelperStep: true), without: null);
        Assert.Matches(@"PASS\s+S1\.helper_files\s+helper\s+.*4 files", run.Output);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void An_export_that_lacks_a_helper_file_fails_the_stage_and_the_case_names_the_file(int which)
    {
        var run = CheckExistingExport(new Rig(realHelperStep: true), without: HelperFiles[which]);
        Assert.Equal(1, run.ExitCode);
        Assert.Matches(@"FAIL\s+S1\.helper_files", run.Output);
        Assert.Contains(HelperFiles[which], run.Output);
    }
}
