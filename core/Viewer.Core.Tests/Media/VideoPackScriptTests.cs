// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// tools\build-video-pack.ps1 makes the optional video pack from an extracted VLC folder: only the plugins that tools\media-pack\video-plugins.tsv
/// lists as "include", each one checked from its own bytes to state the LGPL (VLC's plugins carry their licence as a sentence). Anything unlisted,
/// listed as excluded, stating the GPL or stating nothing stops the build before a file is written. These tests run the script on small stand-in
/// folders whose plugin files hold only that sentence, and read the checked-in list.
/// The viewer itself has no part in this: with the pack absent nothing in the viewer refers to the engine (see the last tests).
/// </summary>
public sealed class VideoPackScriptTests
{
    private const string Lgpl = "Licensed under the terms of the GNU Lesser General Public License, version 2.1 or later.";
    private const string Gpl = "Licensed under the terms of the GNU General Public License, version 2 or later.";
    private static string Script => Path.Combine(TestPaths.RepoRoot, "tools", "build-video-pack.ps1");
    private static string ListFile => Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "video-plugins.tsv");

    private sealed class Rig
    {
        public string Root = TestTemp.NewFolder("video-pack");
        public string Vlc => Path.Combine(Root, "vlc");
        public string Source => Path.Combine(Root, "source");
        public string Out => Path.Combine(Root, "pack");
        public string List => Path.Combine(Root, "list.tsv");
        public string Libraries => Path.Combine(Root, "libraries.tsv");
        public string Notices => Path.Combine(Root, "notices");
        public List<string> Rows = [];
        public List<string> LibraryRows = [];

        public Rig()
        {
            Directory.CreateDirectory(Path.Combine(Vlc, "plugins"));
            Directory.CreateDirectory(Source);
            File.WriteAllText(Path.Combine(Vlc, "libvlc.dll"), "MZ libvlc");
            File.WriteAllText(Path.Combine(Vlc, "libvlccore.dll"), "MZ libvlccore " + Lgpl);
            File.WriteAllText(Path.Combine(Source, "COPYING.LIB"), "GNU LESSER GENERAL PUBLIC LICENSE stand-in");
        }

        /// <summary>A plugin file in the VLC folder whose bytes hold <paramref name="text"/>.</summary>
        public string Plugin(string path, string text = Lgpl, string root = "")
        {
            string full = Path.Combine(root.Length > 0 ? root : Vlc, "plugins", path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, [.. "MZ\0\0"u8.ToArray(), .. Encoding.ASCII.GetBytes(text), 0, 1, 2]);
            return full;
        }

        public void Row(string path, string status = "include", string licence = "LGPL-2.1+", string note = "stand-in") => Rows.Add($"{path}\t{status}\t{licence}\t{note}");

        /// <summary>A library row (name, version, licence, notice file, plugins, source, hash) and, unless <paramref name="notice"/> is null, its notice text.</summary>
        public void Library(string name, string noticeFile, string plugins, string? notice = "Copyright (c) Example Library Authors. Stand-in notice text.\n", string licence = "BSD-3-Clause")
        {
            LibraryRows.Add($"{name}\t1.0\t{licence}\t{noticeFile}\t{plugins}\thttps://example.org/{name.Replace(' ', '-')}.tar.xz\t{new string('c', 128)}");
            if (notice is not null)
            {
                Directory.CreateDirectory(Notices);
                File.WriteAllBytes(Path.Combine(Notices, noticeFile), Encoding.UTF8.GetBytes(notice));
            }
        }

        public void WriteLibraries(params string[] extraLines)
        {
            Directory.CreateDirectory(Notices);
            File.WriteAllText(Libraries, string.Join('\n', [.. LibraryRows, .. extraLines]) + "\n");
        }

        public string WriteList(params string[] extraLines)
        {
            WriteLibraries();
            var lines = new List<string> { "@version\t3.0.24", "@source\thttps://example.org/vlc.tar.xz", "@source-sha256\t" + new string('a', 64), "@archive\thttps://example.org/vlc.zip", "@archive-sha256\t" + new string('b', 64) };
            lines.AddRange(Rows);
            lines.AddRange(extraLines);
            File.WriteAllText(List, string.Join('\n', lines) + "\n");
            return List;
        }

        public (int ExitCode, string Output) Build(string? zip = null, bool writeList = true, string? output = null)
        {
            if (writeList) WriteList();
            var args = Base();
            args.AddRange(["-VlcFolder", Vlc, "-SourceFolder", Source, "-Output", output ?? Out, "-List", List, "-Libraries", Libraries, "-Notices", Notices]);
            if (zip is not null) { args.Add("-Zip"); args.Add(zip); }
            return ChildProcess.Run("powershell.exe", args, TimeSpan.FromMinutes(2));
        }

        public (int ExitCode, string Output) Verify(string pack, bool writeList = true)
        {
            if (writeList) WriteList();
            var args = Base();
            args.AddRange(["-Verify", pack, "-List", List, "-Libraries", Libraries, "-Notices", Notices]);
            return ChildProcess.Run("powershell.exe", args, TimeSpan.FromMinutes(2));
        }

        private static List<string> Base() => ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Script];

        public string[] Files(string folder) => Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToArray()
            : [];
    }

    private static Rig GoodRig()
    {
        var r = new Rig();
        r.Plugin("demux/libmp4_plugin.dll");
        r.Plugin("codec/libavcodec_plugin.dll");
        r.Plugin("demux/libunlisted_plugin.dll");          // fine by its own text, but nobody listed it
        r.Plugin("codec/libx264_plugin.dll", Gpl);         // GPL and listed as excluded
        r.Row("demux/libmp4_plugin.dll");
        r.Row("codec/libavcodec_plugin.dll");
        r.Row("codec/libx264_plugin.dll", "exclude", "-", "GPL plugin");
        return r;
    }

    [Fact]
    public void The_pack_holds_the_two_libraries_the_listed_plugins_and_the_notices_and_nothing_else()
    {
        var r = GoodRig();
        var run = r.Build();
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            new[] { "LICENSES/COPYING.LIB", "NOTICE.txt", "SOURCE.txt", "libvlc.dll", "libvlccore.dll", "plugin-licences.tsv", "plugins/codec/libavcodec_plugin.dll", "plugins/demux/libmp4_plugin.dll" },
            r.Files(r.Out));
    }

    [Fact]
    public void The_notices_name_the_version_the_source_and_each_plugin_with_its_licence()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        string source = File.ReadAllText(Path.Combine(r.Out, "SOURCE.txt"));
        Assert.Contains("3.0.24", source);
        Assert.Contains("https://example.org/vlc.tar.xz", source);
        Assert.Contains(new string('a', 64), source);
        string notice = File.ReadAllText(Path.Combine(r.Out, "NOTICE.txt"));
        Assert.Contains("GNU Lesser General Public License", notice);
        Assert.Contains("SOURCE.txt", notice);
        string licences = File.ReadAllText(Path.Combine(r.Out, "plugin-licences.tsv"));
        Assert.Contains("plugins/demux/libmp4_plugin.dll\tLGPL-2.1+", licences);
        Assert.Contains("plugins/codec/libavcodec_plugin.dll\tLGPL-2.1+", licences);
        Assert.DoesNotContain("x264", licences);
        Assert.Equal("GNU LESSER GENERAL PUBLIC LICENSE stand-in", File.ReadAllText(Path.Combine(r.Out, "LICENSES", "COPYING.LIB")));
    }

    [Fact]
    public void A_listed_plugin_that_states_the_gpl_stops_the_build_before_any_file_is_written()
    {
        var r = GoodRig();
        r.Plugin("demux/libmp4_plugin.dll", Gpl);
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("demux/libmp4_plugin.dll", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_listed_plugin_that_states_no_licence_stops_the_build()
    {
        var r = GoodRig();
        r.Plugin("demux/libmp4_plugin.dll", "nothing about a licence here");
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("demux/libmp4_plugin.dll", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_plugin_that_states_both_licences_stops_the_build()
    {
        var r = GoodRig();
        r.Plugin("demux/libmp4_plugin.dll", Lgpl + " " + Gpl);
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Empty(r.Files(r.Out));
    }

    [Theory]
    [InlineData("DEMUX/libmp4_plugin.dll")]
    [InlineData("demux\\libmp4_plugin.dll")]
    [InlineData("demux/libmp4_plugin.dll.")]
    [InlineData("demux/libMP4_plugin.dll")]
    public void A_row_in_another_spelling_stops_the_build(string path)
    {
        var r = GoodRig();
        r.Rows.Clear();
        r.Row(path);
        Assert.Equal(2, r.Build().ExitCode);
        Assert.Empty(r.Files(r.Out));
    }

    [Theory]
    [InlineData("libvlc.dll")]
    [InlineData("libvlccore.dll")]
    public void A_vlc_folder_without_one_of_the_two_libraries_stops_the_build(string name)
    {
        var r = GoodRig();
        File.Move(Path.Combine(r.Vlc, name), Path.Combine(r.Root, "moved-" + name));
        Assert.Equal(3, r.Build().ExitCode);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_zip_that_already_exists_is_left_alone_and_nothing_is_built()
    {
        var r = GoodRig();
        string zip = Path.Combine(r.Root, "mine.zip");
        File.WriteAllText(zip, "keep");
        var run = r.Build(zip);
        Assert.Equal(64, run.ExitCode);
        Assert.Equal("keep", File.ReadAllText(zip));
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_zip_whose_folder_is_missing_stops_the_build_before_any_file_is_written()
    {
        var r = GoodRig();
        var run = r.Build(Path.Combine(r.Root, "no-such-folder", "p.zip"));
        Assert.Equal(64, run.ExitCode);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_relative_path_means_the_same_to_every_step()
    {
        var r = GoodRig();
        r.WriteList();
        var args = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
            $"Set-Location -LiteralPath '{r.Root}'; & '{Script}' -VlcFolder .\\vlc -SourceFolder .\\source -Output .\\relative-pack -List .\\list.tsv -Libraries .\\libraries.tsv -Notices .\\notices -Zip .\\relative.zip; exit $LASTEXITCODE" };
        var run = ChildProcess.Run("powershell.exe", args, TimeSpan.FromMinutes(2));
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("plugins/demux/libmp4_plugin.dll", r.Files(Path.Combine(r.Root, "relative-pack")));
        Assert.Contains("NOTICE.txt", r.Files(Path.Combine(r.Root, "relative-pack")));
        Assert.True(File.Exists(Path.Combine(r.Root, "relative.zip")), run.Output);
    }

    [Fact]
    public void A_vlc_folder_of_another_version_stops_the_build()
    {
        var r = GoodRig();
        string folder = Path.Combine(r.Root, "other");
        Directory.CreateDirectory(folder);
        string dll = Path.Combine(Environment.SystemDirectory, "version.dll");   // a real library whose file version is not 3.0.24
        File.Copy(dll, Path.Combine(r.Vlc, "libvlc.dll"), overwrite: true);
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("3.0.24", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_libvlccore_that_does_not_state_the_lgpl_stops_the_build_before_any_file_is_written()
    {
        var r = GoodRig();
        File.WriteAllText(Path.Combine(r.Vlc, "libvlccore.dll"), "MZ " + Gpl);
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("libvlccore.dll", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_listed_plugin_missing_from_the_vlc_folder_stops_the_build()
    {
        var r = GoodRig();
        r.Row("demux/libmkv_plugin.dll");
        var run = r.Build();
        Assert.Equal(3, run.ExitCode);
        Assert.Contains("demux/libmkv_plugin.dll", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_file_listed_both_to_include_and_to_exclude_stops_the_build()
    {
        var r = GoodRig();
        r.Row("codec/libavcodec_plugin.dll", "exclude", "-", "second thoughts");
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("codec/libavcodec_plugin.dll", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void An_include_row_that_does_not_say_lgpl_stops_the_build()
    {
        var r = GoodRig();
        r.Rows.Clear();
        r.Row("demux/libmp4_plugin.dll", "include", "GPL-2.0+");
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Empty(r.Files(r.Out));
    }

    [Theory]
    [InlineData("../outside.dll")]
    [InlineData("demux/../../outside.dll")]
    [InlineData("/outside.dll")]
    [InlineData("demux/libmp4_plugin.exe")]
    [InlineData("libmp4_plugin.dll")]
    public void A_row_whose_path_could_leave_the_plugins_folder_or_is_not_a_plugin_stops_the_build(string path)
    {
        var r = GoodRig();
        r.Row(path);
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Empty(r.Files(r.Out));
        Assert.False(File.Exists(Path.Combine(r.Root, "outside.dll")));
    }

    [Fact]
    public void A_row_with_a_drive_letter_path_stops_the_build()
    {
        var r = GoodRig();
        r.Row("C" + ":/outside.dll");
        Assert.Equal(2, r.Build().ExitCode);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_list_without_its_pinned_version_stops_the_build()
    {
        var r = GoodRig();
        File.WriteAllText(r.List, string.Join('\n', r.Rows) + "\n");
        var run = r.Build(writeList: false);
        Assert.Equal(2, run.ExitCode);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void An_output_folder_that_already_holds_files_is_left_alone()
    {
        var r = GoodRig();
        Directory.CreateDirectory(r.Out);
        string mine = Path.Combine(r.Out, "mine.txt");
        File.WriteAllText(mine, "keep");
        var run = r.Build();
        Assert.Equal(64, run.ExitCode);
        Assert.Equal(new[] { "mine.txt" }, r.Files(r.Out));
        Assert.Equal("keep", File.ReadAllText(mine));
    }

    [Fact]
    public void Without_the_source_licence_text_the_build_stops()
    {
        var r = GoodRig();
        File.Move(Path.Combine(r.Source, "COPYING.LIB"), Path.Combine(r.Root, "elsewhere.txt"));
        var run = r.Build();
        Assert.Equal(3, run.ExitCode);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void The_zip_has_forward_slash_entries_no_way_out_and_a_printed_size_and_hash_that_match_the_file()
    {
        var r = GoodRig();
        string zip = Path.Combine(r.Root, "video-pack.zip");
        var run = r.Build(zip);
        Assert.Equal(0, run.ExitCode);
        using (var archive = ZipFile.OpenRead(zip))
        {
            var names = archive.Entries.Select(e => e.FullName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(r.Files(r.Out), names);
            Assert.All(names, n => { Assert.DoesNotContain('\\', n); Assert.DoesNotContain("..", n); Assert.False(n.StartsWith('/')); });
        }
        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))).ToLowerInvariant();
        Assert.Contains($"bytes={new FileInfo(zip).Length}", run.Output);
        Assert.Contains($"sha256={sha}", run.Output);
    }

    [Fact]
    public void Two_builds_in_different_folders_and_with_different_file_times_give_the_same_zip_byte_for_byte()
    {
        // The pack manifest pins the SHA-256 of the zip, so a rebuild from the same inputs has to give the same bytes.
        // The second rig gets other file times on every input, a different folder, and is built later than the first.
        var first = GoodRig();
        first.Library("Example Library", "example.txt", "demux/libmp4_plugin.dll");
        var second = GoodRig();
        second.Library("Example Library", "example.txt", "demux/libmp4_plugin.dll");
        var other = new DateTime(2015, 3, 4, 5, 6, 8, DateTimeKind.Utc);
        foreach (string file in Directory.GetFiles(second.Vlc, "*", SearchOption.AllDirectories).Concat(Directory.GetFiles(second.Source)).Concat(Directory.GetFiles(second.Notices)))
            File.SetLastWriteTimeUtc(file, other);

        string zipA = Path.Combine(first.Root, "video-pack.zip");
        var runA = first.Build(zipA);
        string zipB = Path.Combine(second.Root, "video-pack.zip");
        var runB = second.Build(zipB);

        Assert.Equal(0, runA.ExitCode);
        Assert.Equal(0, runB.ExitCode);
        Assert.NotEqual(first.Root, second.Root);
        Assert.Equal(File.ReadAllBytes(zipA), File.ReadAllBytes(zipB));
        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zipA))).ToLowerInvariant();
        Assert.Contains($"sha256={sha}", runA.Output);
        Assert.Contains($"sha256={sha}", runB.Output);
        using var archive = ZipFile.OpenRead(zipA);
        Assert.All(archive.Entries, e => Assert.Equal(new DateTime(2000, 1, 1, 0, 0, 0), e.LastWriteTime.DateTime));
    }

    [Fact]
    public void The_zip_lists_its_entries_in_ordinal_order_whatever_the_culture_of_the_machine()
    {
        var r = GoodRig();
        // The pack holds names in upper case (LICENSES/, NOTICE.txt, SOURCE.txt) and in lower case; a culture-aware sort puts them in another order.
        string zip = Path.Combine(r.Root, "video-pack.zip");
        var run = r.Build(zip);
        Assert.True(run.ExitCode == 0, run.Output);
        using var archive = ZipFile.OpenRead(zip);
        string[] names = archive.Entries.Select(e => e.FullName).ToArray();
        Assert.Equal(names.OrderBy(x => x, StringComparer.Ordinal).ToArray(), names);
    }

    [Fact]
    public void A_pack_made_by_the_script_passes_the_check()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        var run = r.Verify(r.Out);
        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public void The_check_fails_on_a_plugin_nobody_listed()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        r.Plugin("demux/libunlisted_plugin.dll", Lgpl, r.Out);
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("demux/libunlisted_plugin.dll", run.Output);
    }

    [Fact]
    public void The_check_fails_on_a_listed_plugin_that_was_swapped_for_a_gpl_one()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        r.Plugin("demux/libmp4_plugin.dll", Gpl, r.Out);
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("demux/libmp4_plugin.dll", run.Output);
    }

    [Fact]
    public void The_check_fails_on_a_plugin_that_the_list_excludes()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        r.Plugin("codec/libx264_plugin.dll", Lgpl, r.Out);
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("codec/libx264_plugin.dll", run.Output);
    }

    [Fact]
    public void The_check_fails_on_anything_in_the_plugins_folder_that_is_not_a_plugin_file()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.WriteAllText(Path.Combine(r.Out, "plugins", "demux", "run.exe"), "MZ");
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("demux/run.exe", run.Output);
    }

    [Fact]
    public void The_check_fails_on_a_file_beside_the_libraries_that_the_pack_does_not_define()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.WriteAllText(Path.Combine(r.Out, "vlc.exe"), "MZ");
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("vlc.exe", run.Output);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("both")]
    public void The_check_fails_on_a_listed_plugin_that_states_nothing_or_both(string kind)
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        r.Plugin("demux/libmp4_plugin.dll", kind == "none" ? "no sentence" : Lgpl + Gpl, r.Out);
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("demux/libmp4_plugin.dll", run.Output);
    }

    [Theory]
    [InlineData("libvlc.dll")]
    [InlineData("libvlccore.dll")]
    public void The_check_fails_on_a_pack_without_one_of_the_two_libraries(string name)
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.Move(Path.Combine(r.Out, name), Path.Combine(r.Root, "moved-" + name));
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains(name, run.Output);
    }

    [Fact]
    public void The_check_fails_on_a_libvlccore_that_states_the_gpl()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.WriteAllText(Path.Combine(r.Out, "libvlccore.dll"), "MZ " + Gpl);
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("libvlccore.dll", run.Output);
    }

    [Fact]
    public void The_check_fails_when_the_licence_list_in_the_pack_is_not_the_one_the_list_gives()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.WriteAllText(Path.Combine(r.Out, "plugin-licences.tsv"), "plugins/demux/libmp4_plugin.dll\tLGPL-2.1+\tmade up\n");
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("plugin-licences.tsv", run.Output);
    }

    [Fact]
    public void The_check_fails_on_a_folder_that_is_a_link_to_somewhere_else()
    {
        var r = GoodRig();
        Assert.Equal(0, r.Build().ExitCode);
        string elsewhere = Path.Combine(r.Root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        string link = Path.Combine(r.Out, "plugins", "linked");
        var made = ChildProcess.Run("cmd.exe", ["/c", "mklink", "/J", link, elsewhere], TimeSpan.FromMinutes(1));
        Assert.Equal(0, made.ExitCode);
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("a link, not a file: linked", run.Output);
    }

    [Fact]
    public void The_check_fails_on_a_folder_that_is_not_there()
    {
        var r = GoodRig();
        var run = r.Verify(Path.Combine(r.Root, "no-such-pack"));
        Assert.Equal(3, run.ExitCode);
    }

    // The list that ships.

    private static List<string[]> Rows() => File.ReadAllLines(ListFile)
        .Where(l => l.Length > 0 && l[0] != '#' && l[0] != '@')
        .Select(l => l.Split('\t'))
        .ToList();

    private static Rig LibraryRig(string notice = "Copyright (c) Example Library Authors. Stand-in notice text.\n")
    {
        var r = GoodRig();
        r.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds Example Library";
        r.Library("Example Library", "example.txt", "codec/libavcodec_plugin.dll", notice);
        return r;
    }

    [Fact]
    public void The_notice_text_of_a_library_inside_an_included_plugin_is_shipped_byte_for_byte_and_named_in_the_pack()
    {
        var r = LibraryRig("Copyright (c) Example Library Authors\r\nTwo lines, CRLF kept.\r\n");
        var run = r.Build();
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("LICENSES/third-party/example.txt", r.Files(r.Out));
        Assert.Equal(File.ReadAllBytes(Path.Combine(r.Notices, "example.txt")), File.ReadAllBytes(Path.Combine(r.Out, "LICENSES", "third-party", "example.txt")));
        Assert.Contains("library-licences.tsv", r.Files(r.Out));
        string libs = File.ReadAllText(Path.Combine(r.Out, "library-licences.tsv"));
        Assert.Contains("Example Library\t1.0\tBSD-3-Clause\tLICENSES/third-party/example.txt", libs);
        Assert.Equal(0, r.Verify(r.Out).ExitCode);
    }

    [Fact]
    public void A_library_without_its_notice_text_stops_the_build_before_any_file_is_written()
    {
        var r = GoodRig();
        r.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds Example Library";
        r.Library("Example Library", "example.txt", "codec/libavcodec_plugin.dll", null);
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("example.txt", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_notice_text_that_is_empty_or_only_blank_stops_the_build()
    {
        var r = LibraryRig("  \r\n\n");
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("example.txt", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void An_included_plugin_that_says_it_embeds_a_library_no_row_names_stops_the_build()
    {
        var r = GoodRig();
        r.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds Unlisted Library";
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("codec/libavcodec_plugin.dll", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Theory]
    [InlineData("../example.txt")]
    [InlineData("sub/example.txt")]
    [InlineData("C:example.txt")]
    [InlineData("example.TXT.")]
    [InlineData(".hidden")]
    public void A_notice_file_name_that_is_not_a_plain_file_name_stops_the_build(string name)
    {
        var r = GoodRig();
        r.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds Example Library";
        r.LibraryRows.Add($"Example Library\t1.0\tBSD-3-Clause\t{name}\tcodec/libavcodec_plugin.dll\thttps://example.org/x.tar.xz\t{new string('c', 128)}");
        r.WriteList();
        Directory.CreateDirectory(r.Notices);
        // a notice file exists under that name wherever the name could point, so only the name rule can stop the build
        foreach (string target in new[] { Path.Combine(r.Notices, "example.txt"), Path.Combine(r.Notices, "sub", "example.txt") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, "text");
        }
        File.WriteAllText(Path.Combine(r.Notices, name.Replace('/', '_').Replace(':', '_')), "text");
        var run = r.Build(writeList: false);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("not a plain notice file name", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_library_listed_twice_or_a_notice_file_shared_by_two_names_stops_the_build()
    {
        var r = LibraryRig();
        r.Library("Example Library", "other.txt", "codec/libavcodec_plugin.dll");
        Assert.Equal(2, r.Build().ExitCode);
        var q = LibraryRig();
        q.Library("Second", "example.txt", "codec/libavcodec_plugin.dll");
        Assert.Equal(2, q.Build().ExitCode);
    }

    [Fact]
    public void A_library_row_that_is_not_seven_fields_or_names_a_plugin_the_list_has_no_include_row_for_stops_the_build()
    {
        var r = LibraryRig();
        r.LibraryRows.Add("Short Row\t1.0\tMIT\tshort.txt");
        Assert.Equal(2, r.Build().ExitCode);
        var q = LibraryRig();
        q.Library("Ghost", "ghost.txt", "codec/libnot_listed_plugin.dll");
        var run = q.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("codec/libnot_listed_plugin.dll", run.Output);
    }

    [Fact]
    public void A_source_hash_that_is_not_128_hex_digits_stops_the_build()
    {
        var r = GoodRig();
        r.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds Example Library";
        r.LibraryRows.Add($"Example Library\t1.0\tMIT\texample.txt\tcodec/libavcodec_plugin.dll\thttps://example.org/x.tar.xz\t{new string('z', 128)}");
        r.WriteList();
        File.WriteAllText(Path.Combine(r.Notices, "example.txt"), "text");
        var run = r.Build(writeList: false);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("source hash", run.Output);
    }

    [Fact]
    public void A_source_address_that_is_not_http_or_https_stops_the_build()
    {
        var r = GoodRig();
        r.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds Example Library";
        r.LibraryRows.Add($"Example Library\t1.0\tMIT\texample.txt\tcodec/libavcodec_plugin.dll\tftp://example.org/x.tar.xz\t{new string('c', 128)}");
        r.WriteList();
        File.WriteAllText(Path.Combine(r.Notices, "example.txt"), "text");
        var run = r.Build(writeList: false);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("source address", run.Output);
    }

    [Fact]
    public void An_upper_case_notice_file_name_stops_the_build()
    {
        var r = GoodRig();
        r.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds Example Library";
        r.Library("Example Library", "Example.txt", "codec/libavcodec_plugin.dll");
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("not a plain notice file name", run.Output);
    }

    [Fact]
    public void The_check_fails_on_an_empty_notice_text_in_the_pack_and_on_a_pack_without_its_library_list()
    {
        var r = LibraryRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.WriteAllText(Path.Combine(r.Out, "LICENSES", "third-party", "example.txt"), "");
        File.WriteAllText(Path.Combine(r.Notices, "example.txt"), "");
        var empty = r.Verify(r.Out);
        Assert.Equal(2, empty.ExitCode);
        Assert.Contains("is empty", empty.Output);

        var q = LibraryRig();
        Assert.Equal(0, q.Build().ExitCode);
        File.Move(Path.Combine(q.Out, "library-licences.tsv"), Path.Combine(q.Root, "gone.tsv"));
        var missing = q.Verify(q.Out);
        Assert.Equal(2, missing.ExitCode);
        Assert.Contains("library-licences.tsv", missing.Output);
    }

    [Fact]
    public void The_check_fails_when_the_repositorys_notice_text_is_gone()
    {
        var r = LibraryRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.Move(Path.Combine(r.Notices, "example.txt"), Path.Combine(r.Root, "moved.txt"));
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("to compare with", run.Output);
    }

    [Fact]
    public void The_zip_holds_the_notice_texts()
    {
        var r = LibraryRig();
        string zip = Path.Combine(r.Root, "with-notices.zip");
        Assert.Equal(0, r.Build(zip).ExitCode);
        using var archive = ZipFile.OpenRead(zip);
        Assert.Contains(archive.Entries, e => e.FullName == "LICENSES/third-party/example.txt");
        Assert.Contains(archive.Entries, e => e.FullName == "library-licences.tsv");
    }

    [Fact]
    public void The_checked_in_list_carries_no_local_file_access_plugin()
    {
        // every file the viewer plays is fetched over http; a local-file access plugin would only let a playlist or a reference inside a
        // media file name a file on the person's disk
        var rows = File.ReadAllLines(ListFile).Where(l => l.Length > 0 && l[0] != '#' && l[0] != '@').Select(l => l.Split('\t')).ToList();
        Assert.DoesNotContain(rows, f => f[1] == "include" && f[0].StartsWith("access/", StringComparison.Ordinal) && f[0] != "access/libhttp_plugin.dll");
        Assert.Contains(rows, f => f[0] == "access/libfilesystem_plugin.dll" && f[1] == "exclude");
    }

    [Fact]
    public void A_list_check_with_a_bad_library_list_fails()
    {
        var r = GoodRig();
        r.WriteList();
        File.WriteAllText(r.Libraries, "Short\trow\n");
        var run = ChildProcess.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Script, "-CheckList", "-List", r.List, "-Libraries", r.Libraries], TimeSpan.FromMinutes(2));
        Assert.Equal(2, run.ExitCode);
    }

    [Fact]
    public void The_checked_in_library_rows_name_the_address_and_version_VLCs_recipes_give()
    {
        // a recipe in VLC's source says <name>_VERSION and, through a macro, where the file is; the list's address must end in the recipe's file name for that version
        string[] rows = File.ReadAllLines(Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "video-libraries.tsv")).Where(l => l.Length > 0 && l[0] != '#').ToArray();
        foreach (string row in rows)
        {
            string[] f = row.Split('\t');
            string file = f[5][(f[5].LastIndexOf('/') + 1)..];
            Assert.Contains(f[1], file);
            Assert.Matches("^[0-9a-f]{128}$", f[6]);
        }
        Assert.Equal("https://downloads.sourceforge.net/project/lame/lame-3.100.tar.gz", rows.Single(r => r.StartsWith("LAME\t")).Split('\t')[5]);
    }

    [Fact]
    public void The_check_fails_on_a_pack_that_lost_a_notice_text()
    {
        var r = LibraryRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.Move(Path.Combine(r.Out, "LICENSES", "third-party", "example.txt"), Path.Combine(r.Root, "gone.txt"));
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("example.txt", run.Output);
    }

    [Fact]
    public void The_check_fails_on_a_notice_text_that_was_changed_or_one_nobody_listed()
    {
        var r = LibraryRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.AppendAllText(Path.Combine(r.Out, "LICENSES", "third-party", "example.txt"), "added line\n");
        var changed = r.Verify(r.Out);
        Assert.Equal(2, changed.ExitCode);
        Assert.Contains("example.txt", changed.Output);

        var q = LibraryRig();
        Assert.Equal(0, q.Build().ExitCode);
        File.WriteAllText(Path.Combine(q.Out, "LICENSES", "third-party", "unlisted.txt"), "text");
        var extra = q.Verify(q.Out);
        Assert.Equal(2, extra.ExitCode);
        Assert.Contains("unlisted.txt", extra.Output);
    }

    [Fact]
    public void The_check_fails_when_the_library_list_in_the_pack_is_not_the_one_the_list_gives()
    {
        var r = LibraryRig();
        Assert.Equal(0, r.Build().ExitCode);
        File.AppendAllText(Path.Combine(r.Out, "library-licences.tsv"), "Forged\t1\tMIT\tLICENSES/third-party/x.txt\n");
        var run = r.Verify(r.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("library-licences.tsv is not the list the pack was made from", run.Output);
    }

    [Fact]
    public void The_checked_in_library_list_is_well_formed_and_covers_every_embedded_library_the_plugin_list_names()
    {
        var run = ChildProcess.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Script, "-CheckList"], TimeSpan.FromMinutes(2));
        Assert.Equal(0, run.ExitCode);
        string[] rows = File.ReadAllLines(Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "video-libraries.tsv")).Where(l => l.Length > 0 && l[0] != '#').ToArray();
        Assert.NotEmpty(rows);
        Assert.All(rows, l => Assert.Equal(7, l.Split('\t').Length));
    }

    [Fact]
    public void The_checked_in_list_pins_the_version_and_the_hashes_of_what_it_was_read_against()
    {
        var pins = File.ReadAllLines(ListFile).Where(l => l.StartsWith('@')).Select(l => l.Split('\t')).ToDictionary(p => p[0], p => p[1]);
        Assert.Matches(@"^3\.0\.\d+$", pins["@version"]);
        Assert.StartsWith("https://", pins["@source"]);
        Assert.StartsWith("https://", pins["@archive"]);
        Assert.Matches("^[0-9a-f]{64}$", pins["@source-sha256"]);
        Assert.Matches("^[0-9a-f]{64}$", pins["@archive-sha256"]);
    }

    [Theory]
    [InlineData("demux/libadaptive_plugin.dll")]
    [InlineData("misc/libxml_plugin.dll")]
    [InlineData("misc/libgnutls_plugin.dll")]
    public void Plugins_whose_libraries_have_not_been_read_for_their_licences_are_excluded(string path)
    {
        var row = Assert.Single(Rows(), r => r[0] == path);
        Assert.Equal("exclude", row[1]);
    }

    [Fact]
    public void Every_row_of_the_checked_in_list_is_well_formed_and_no_file_is_in_it_twice()
    {
        var rows = Rows();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal(4, r.Length));
        Assert.All(rows, r => Assert.Matches(@"^[a-z_0-9]+/lib[a-z_0-9]+_plugin\.dll$", r[0]));
        Assert.Equal(rows.Count, rows.Select(r => r[0]).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(rows, r => Assert.True(r[1] is "include" or "exclude", r[0]));
        Assert.All(rows.Where(r => r[1] == "include"), r => Assert.Equal("LGPL-2.1+", r[2]));
        Assert.All(rows.Where(r => r[1] == "exclude"), r => Assert.False(string.IsNullOrWhiteSpace(r[3]), r[0] + " has no reason"));
    }

    [Theory]
    [InlineData("libx264_plugin")]
    [InlineData("libx26410b_plugin")]
    [InlineData("libx265_plugin")]
    [InlineData("liba52_plugin")]
    [InlineData("libdvdread_plugin")]
    [InlineData("libdvdnav_plugin")]
    [InlineData("libfaad_plugin")]
    [InlineData("libmad_plugin")]
    [InlineData("libpostproc_plugin")]
    [InlineData("libzvbi_plugin")]
    [InlineData("libsid_plugin")]
    public void A_plugin_that_carries_a_gpl_library_is_never_an_include_row(string name)
    {
        Assert.DoesNotContain(Rows().Where(r => r[1] == "include"), r => r[0].EndsWith("/" + name + ".dll", StringComparison.Ordinal));
    }

    // Several notice files for one library, and the notices the repository carries.

    private static Rig TwoNoticeRig(string second = "example-more.txt", bool writeSecond = true)
    {
        var r = GoodRig();
        r.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds Example Library";
        r.Library("Example Library", "example.txt;" + second, "codec/libavcodec_plugin.dll", null);
        Directory.CreateDirectory(r.Notices);
        File.WriteAllBytes(Path.Combine(r.Notices, "example.txt"), Encoding.UTF8.GetBytes("First text\r\nkept as it is.\r\n"));
        if (writeSecond) File.WriteAllBytes(Path.Combine(r.Notices, second), Encoding.UTF8.GetBytes("Second text, another file of the same library.\n"));
        return r;
    }

    [Fact]
    public void A_library_can_ship_several_notice_files_each_byte_for_byte_and_all_are_checked_again_on_the_pack()
    {
        var r = TwoNoticeRig();
        var run = r.Build();
        Assert.Equal(0, run.ExitCode);
        foreach (string name in new[] { "example.txt", "example-more.txt" })
        {
            Assert.Contains("LICENSES/third-party/" + name, r.Files(r.Out));
            Assert.Equal(File.ReadAllBytes(Path.Combine(r.Notices, name)), File.ReadAllBytes(Path.Combine(r.Out, "LICENSES", "third-party", name)));
        }
        Assert.Contains("\tLICENSES/third-party/example.txt;LICENSES/third-party/example-more.txt\t", File.ReadAllText(Path.Combine(r.Out, "library-licences.tsv")));
        Assert.Equal(0, r.Verify(r.Out).ExitCode);
        // a copy of the pack that lacks one of the two texts
        string lacking = Path.Combine(r.Root, "pack-lacking");
        foreach (string file in Directory.GetFiles(r.Out, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith("example-more.txt", StringComparison.Ordinal)) continue;
            string target = Path.Combine(lacking, Path.GetRelativePath(r.Out, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var check = r.Verify(lacking);
        Assert.Equal(2, check.ExitCode);
        Assert.Contains("example-more.txt", check.Output);
    }

    [Fact]
    public void A_library_whose_second_notice_file_is_missing_stops_the_build_before_any_file_is_written()
    {
        var r = TwoNoticeRig(writeSecond: false);
        var run = r.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("example-more.txt", run.Output);
        Assert.Empty(r.Files(r.Out));
    }

    [Fact]
    public void A_notice_file_named_twice_in_one_row_or_by_two_libraries_stops_the_build()
    {
        var twice = TwoNoticeRig("example.txt", writeSecond: false);
        var run = twice.Build();
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("listed twice", run.Output);
        var shared = TwoNoticeRig();
        shared.Rows.Add("demux/libother_plugin.dll\tinclude\tLGPL-2.1+\tembeds Other Library");
        shared.Plugin("demux/libother_plugin.dll");
        shared.Library("Other Library", "example-more.txt", "demux/libother_plugin.dll", null);
        var run2 = shared.Build();
        Assert.Equal(2, run2.ExitCode);
        Assert.Contains("used by two libraries", run2.Output);
        Assert.Empty(shared.Files(shared.Out));
    }

    [Fact]
    public void The_pack_credits_the_jpeg_group_when_it_ships_ffmpeg_and_not_otherwise()
    {
        var r = LibraryRig();
        Assert.Equal(0, r.Build().ExitCode);
        Assert.DoesNotContain("Independent JPEG Group", File.ReadAllText(Path.Combine(r.Out, "NOTICE.txt")));
        var f = GoodRig();
        f.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds FFmpeg";
        f.Library("FFmpeg", "ffmpeg.txt;ffmpeg-license.md.txt", "codec/libavcodec_plugin.dll", null);
        Directory.CreateDirectory(f.Notices);
        File.WriteAllText(Path.Combine(f.Notices, "ffmpeg.txt"), "stand-in LGPL text");
        File.WriteAllText(Path.Combine(f.Notices, "ffmpeg-license.md.txt"), "stand-in licence note");
        Assert.Equal(0, f.Build().ExitCode);
        string notice = File.ReadAllText(Path.Combine(f.Out, "NOTICE.txt"));
        Assert.Contains("based in part on the work of the Independent JPEG Group", notice);
    }

    [Fact]
    public void The_pack_acknowledges_lame_with_its_link_when_it_ships_lame_and_the_check_refuses_a_notice_without_it()
    {
        // LAME's own licence file asks to be acknowledged, with a link to its web site
        var r = LibraryRig();
        Assert.Equal(0, r.Build().ExitCode);
        Assert.DoesNotContain("LAME", File.ReadAllText(Path.Combine(r.Out, "NOTICE.txt")));
        var f = GoodRig();
        f.Rows[1] = "codec/libavcodec_plugin.dll\tinclude\tLGPL-2.1+\tembeds LAME";
        f.Library("LAME", "lame.txt;lame-license.txt", "codec/libavcodec_plugin.dll", null);
        Directory.CreateDirectory(f.Notices);
        File.WriteAllText(Path.Combine(f.Notices, "lame.txt"), "stand-in LGPL text");
        File.WriteAllText(Path.Combine(f.Notices, "lame-license.txt"), "stand-in licence note");
        Assert.Equal(0, f.Build().ExitCode);
        string noticeFile = Path.Combine(f.Out, "NOTICE.txt");
        string notice = File.ReadAllText(noticeFile);
        Assert.Contains("This software uses LAME 1.0", notice);
        Assert.Contains("http://www.mp3dev.org", notice);
        Assert.Equal(0, f.Verify(f.Out).ExitCode);
        // the same pack with the sentence cut out of its notice does not pass the check
        File.WriteAllText(noticeFile, string.Join('\n', notice.Split('\n').Where(l => !l.Contains("LAME"))));
        var run = f.Verify(f.Out);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("acknowledgement", run.Output);
        Assert.Contains("LAME", run.Output);
    }

    private static string[][] RealLibraryRows() => File.ReadAllLines(Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "video-libraries.tsv"))
        .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')).ToArray();

    private static string NoticesFolder => Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "notices");

    [Fact]
    public void Every_notice_text_the_library_list_names_is_in_the_repository_with_the_hash_of_the_file_it_was_copied_from_and_nothing_else_is_there()
    {
        // video-library-notices.tsv: notice file, library, the file's name in the library's source archive, SHA-256 of that file
        var table = File.ReadAllLines(Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "video-library-notices.tsv"))
            .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')).ToList();
        var named = RealLibraryRows().SelectMany(f => f[3].Split(';').Select(n => (Notice: n, Library: f[0]))).ToList();
        Assert.Equal(17, RealLibraryRows().Length);
        Assert.Equal(named.Select(n => n.Notice).OrderBy(n => n, StringComparer.Ordinal), table.Select(t => t[0]).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(named.Select(n => n.Notice).OrderBy(n => n, StringComparer.Ordinal), Directory.GetFiles(NoticesFolder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)!);
        foreach (var row in table)
        {
            Assert.Equal(4, row.Length);
            Assert.Equal(named.Single(n => n.Notice == row[0]).Library, row[1]);
            byte[] bytes = File.ReadAllBytes(Path.Combine(NoticesFolder, row[0]));
            Assert.True(Encoding.UTF8.GetString(bytes).Trim().Length > 100, row[0] + " is a real text, not a stand-in");
            Assert.Equal(row[3], Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }
    }

    [Fact]
    public void The_licence_column_is_pinned_the_four_that_are_not_lgpl_21_or_later_or_bsd_are_named_and_each_text_is_of_the_kind_the_column_says()
    {
        var rows = RealLibraryRows();
        var licences = rows.ToDictionary(f => f[0], f => f[2]);
        string[] accepted = ["LGPL-2.1+", "BSD-2-Clause", "BSD-3-Clause"];
        Assert.Equal(["LAME", "libgsm", "mpg123", "zlib"], licences.Where(l => !accepted.Contains(l.Value)).Select(l => l.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal(("LGPL-2.0+", "LGPL-2.1-only", "TU-Berlin-permissive", "Zlib"), (licences["LAME"], licences["mpg123"], licences["libgsm"], licences["zlib"]));
        // each text says what the list says: the LGPL texts are the LGPL, the BSD texts have the BSD conditions
        foreach (var f in rows)
        {
            string text = string.Concat(f[3].Split(';').Select(n => File.ReadAllText(Path.Combine(NoticesFolder, n))));
            if (f[2].StartsWith("LGPL", StringComparison.Ordinal)) Assert.Contains("General Public License", text);
            if (f[2].StartsWith("BSD", StringComparison.Ordinal)) Assert.Contains("Redistribution and use in source and binary forms", text);
        }
    }

    // The viewer is not touched.

    internal static IEnumerable<string> FilesMentioning(string folder, params string[] words)
    {
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            string rel = file.Replace('\\', '/');
            if (rel.Contains("/bin/") || rel.Contains("/obj/") || rel.Contains("/build/") || rel.Contains("/.godot/") || rel.Contains("/.git/")) continue;
            if (!(rel.EndsWith(".cs") || rel.EndsWith(".csproj") || rel.EndsWith(".props") || rel.EndsWith(".gd") || rel.EndsWith(".tscn") || rel.EndsWith(".cfg") || rel.EndsWith(".tres"))) continue;
            string text = File.ReadAllText(file);
            if (words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)))
                yield return file;
        }
    }

    [Fact]
    public void The_scan_for_engine_references_finds_a_file_that_has_one()
    {
        string folder = TestTemp.NewFolder("video-scan");
        File.WriteAllText(Path.Combine(folder, "Clean.cs"), "class Clean { }");
        File.WriteAllText(Path.Combine(folder, "Dirty.cs"), "class Dirty { string x = \"LibVLC\"; }");
        Assert.Equal(["Dirty.cs"], FilesMentioning(folder, "libvlc").Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void With_no_video_pack_the_viewers_sources_hold_no_reference_to_the_video_engine_or_the_pack_tools()
    {
        string[] words = ["libvlc", "video-plugins", "build-video-pack"];
        var hits = new List<string>();
        foreach (string folder in new[] { "core/Viewer.Core", "host" })
            hits.AddRange(FilesMentioning(Path.Combine(TestPaths.RepoRoot, folder), words));
        // the one place the engine is named is the helper program's own engine file: a separate process the viewer starts only for media
        Assert.Equal([EngineFile], hits.Select(h => Path.GetRelativePath(TestPaths.RepoRoot, h).Replace('\\', '/')).ToArray());
    }

    private const string EngineFile = "host/Viewer.MediaHelper/VlcEngine.cs";

    [Fact]
    public void The_engine_file_belongs_to_the_helper_project_alone_and_the_viewer_projects_do_not_compile_it()
    {
        Assert.True(File.Exists(Path.Combine(TestPaths.RepoRoot, EngineFile)));
        foreach (string project in Directory.EnumerateFiles(TestPaths.RepoRoot, "*.csproj", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(TestPaths.RepoRoot, project).Replace('\\', '/');
            if (rel.Contains("/obj/") || rel.Contains("/bin/") || rel.Contains("/build/")) continue;
            Assert.False(File.ReadAllText(project).Contains("VlcEngine", StringComparison.Ordinal), rel + " names the engine file");
        }
        // the helper program is not a reference of the viewer's host or core
        foreach (string project in new[] { "host/Viewer.Godot/Viewer.Godot.csproj", "core/Viewer.Core/Viewer.Core.csproj" })
            Assert.DoesNotContain("Viewer.MediaHelper", File.ReadAllText(Path.Combine(TestPaths.RepoRoot, project)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_pack_tools_are_not_part_of_any_project_the_viewer_ships()
    {
        var projects = Directory.EnumerateFiles(TestPaths.RepoRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Replace('\\', '/').Contains("/obj/") && !p.Replace('\\', '/').Contains("/build/") && !p.Replace('\\', '/').Contains("/bin/"));
        Assert.Empty(projects.Where(p => File.ReadAllText(p).Contains("media-pack", StringComparison.OrdinalIgnoreCase)));
        string exportPresets = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "export_presets.cfg"));
        Assert.DoesNotContain("media-pack", exportPresets, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("video-pack", exportPresets, StringComparison.OrdinalIgnoreCase);
    }
}
