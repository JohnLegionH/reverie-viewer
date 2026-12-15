// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// The two scripts that make the source files of a video pack release: tools\media-pack\make-source-offer.ps1 writes the offer text from the two
/// pack lists, and tools\media-pack\make-source-bundle.ps1 packs the libraries' source archives, unmodified, into one zip with a list of each
/// file's name and SHA-512. The offer must say that every source archive is in the same release and name the files; the bundle must be the
/// same bytes every time. Stand-in lists and files only (example.org addresses); the last test reads the checked-in lists.
/// </summary>
public sealed class SourceOfferScriptTests
{
    private static string Offer => Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "make-source-offer.ps1");
    private static string Bundle => Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "make-source-bundle.ps1");
    private static string RealPlugins => Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "video-plugins.tsv");
    private static string RealLibraries => Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "video-libraries.tsv");

    private static (int ExitCode, string Output) Ps(string script, params string[] args) =>
        ChildProcess.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, .. args], TimeSpan.FromMinutes(2));

    private static string Sha512(byte[] bytes) => Convert.ToHexString(SHA512.HashData(bytes)).ToLowerInvariant();

    private sealed class Rig
    {
        public string Root = TestTemp.NewFolder("source-offer");
        public string Plugins => Path.Combine(Root, "plugins.tsv");
        public string Libraries => Path.Combine(Root, "libraries.tsv");
        public string Sources => Path.Combine(Root, "sources");
        public Dictionary<string, byte[]> Kept = [];
        public (string Name, string Version, string File, string Hash)[] Rows = [];   // File: the original file name, the name in the bundle
        public static string Disk((string Name, string Version, string File, string Hash) row) => $"{row.Name}-{row.Version}.archive";   // the name the kept copy has

        public Rig(int count = 3)
        {
            Directory.CreateDirectory(Sources);
            var rows = new List<(string, string, string, string)>();
            var lines = new List<string> { "# stand-in library list" };
            for (int i = 1; i <= count; i++)
            {
                string name = "Lib" + i, version = $"{i}.0.{i}", disk = $"{name}-{version}.archive", file = $"{name.ToLowerInvariant()}-{version}.tar.xz";
                var bytes = Encoding.ASCII.GetBytes($"stand-in source archive {i}\n" + new string((char)('a' + i), 1000 * i));
                Kept[file] = bytes;
                File.WriteAllBytes(Path.Combine(Sources, disk), bytes);
                string hash = Sha512(bytes);
                rows.Add((name, version, file, hash));
                lines.Add($"{name}\t{version}\tBSD-3-Clause\t{name}.txt\tcodec/lib{i}_plugin.dll\thttps://example.org/{name.ToLowerInvariant()}-{version}.tar.xz\t{hash}");
            }
            Rows = [.. rows];
            File.WriteAllText(Libraries, string.Join('\n', lines) + "\n");
            File.WriteAllText(Plugins, string.Join('\n', [
                "@version\t3.0.24", "@source\thttps://example.org/pub/vlc-3.0.24.tar.xz", "@source-sha256\t" + new string('a', 64),
                "@archive\thttps://example.org/pub/vlc-3.0.24-win64.zip", "@archive-sha256\t" + new string('b', 64)]) + "\n");
        }

        public (int ExitCode, string Output) MakeOffer(string outName, params string[] more) =>
            Ps(Offer, ["-PackVersion", "3.0.24-4", "-Out", Path.Combine(Root, outName), "-List", Plugins, "-Libraries", Libraries, .. more]);

        public (int ExitCode, string Output) MakeBundle(string outName, string? folder = null) =>
            Ps(Bundle, "-PackVersion", "3.0.24-4", "-SourceFolder", folder ?? Sources, "-Out", Path.Combine(Root, outName), "-Libraries", Libraries);
    }

    [Fact]
    public void The_offer_says_every_source_archive_is_in_the_same_release_and_names_each_file()
    {
        var r = new Rig();
        Assert.Equal(0, r.MakeOffer("offer.txt").ExitCode);
        string text = File.ReadAllText(Path.Combine(r.Root, "offer.txt"));
        Assert.Contains("every source archive named here is in the same release as the pack", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("vlc-3.0.24.tar.xz", text);
        Assert.Contains("video-pack-library-sources-3.0.24-4.zip", text);
        foreach (var row in r.Rows)
        {
            Assert.Contains(row.File, text);
            Assert.Contains(row.Hash, text);
        }
    }

    [Fact]
    public void The_offer_keeps_the_original_addresses_as_information()
    {
        var r = new Rig();
        Assert.Equal(0, r.MakeOffer("offer.txt").ExitCode);
        string text = File.ReadAllText(Path.Combine(r.Root, "offer.txt"));
        Assert.Contains("https://example.org/lib1-1.0.1.tar.xz", text);
        Assert.Contains("https://example.org/pub/vlc-3.0.24.tar.xz", text);
        Assert.Equal(r.Rows.Length + 1, text.Split("(for information)").Length - 1);   // every library address and the VLC source address
    }

    [Fact]
    public void The_bundle_name_in_the_offer_can_be_given()
    {
        var r = new Rig();
        Assert.Equal(0, r.MakeOffer("offer.txt", "-BundleName", "sources-example.zip").ExitCode);
        string text = File.ReadAllText(Path.Combine(r.Root, "offer.txt"));
        Assert.Contains("sources-example.zip", text);
        Assert.DoesNotContain("video-pack-library-sources-3.0.24-4.zip", text);
    }

    [Fact]
    public void The_offer_promises_nothing_about_keeping_or_sending_copies()
    {
        var r = new Rig();
        Assert.Equal(0, r.MakeOffer("offer.txt").ExitCode);
        string text = File.ReadAllText(Path.Combine(r.Root, "offer.txt"));
        foreach (var word in new[] { "we will send", "on request", "we will keep", "we keep", "promise" })
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_same_lists_give_the_same_offer_bytes_without_a_byte_order_mark_and_with_LF_ends()
    {
        var r = new Rig();
        Assert.Equal(0, r.MakeOffer("a.txt").ExitCode);
        Assert.Equal(0, r.MakeOffer("b.txt").ExitCode);
        var a = File.ReadAllBytes(Path.Combine(r.Root, "a.txt"));
        Assert.Equal(a, File.ReadAllBytes(Path.Combine(r.Root, "b.txt")));
        Assert.False(a.Length >= 3 && a[0] == 0xEF && a[1] == 0xBB && a[2] == 0xBF);
        Assert.DoesNotContain((byte)'\r', a);
    }

    [Fact]
    public void The_offer_refuses_an_existing_file_and_a_missing_parameter()
    {
        var r = new Rig();
        File.WriteAllText(Path.Combine(r.Root, "there.txt"), "keep me");
        Assert.Equal(64, r.MakeOffer("there.txt").ExitCode);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(r.Root, "there.txt")));
        Assert.Equal(64, Ps(Offer, "-Out", Path.Combine(r.Root, "x.txt")).ExitCode);
        Assert.Equal(64, Ps(Offer, "-PackVersion", "3.0.24", "-Out", Path.Combine(r.Root, "x.txt")).ExitCode);
    }

    [Fact]
    public void The_offer_refuses_a_list_with_a_bad_hash_or_a_missing_pin()
    {
        var r = new Rig();
        File.WriteAllText(r.Libraries, "Lib1\t1.0\tMIT\tn.txt\tp.dll\thttps://example.org/a.tar.xz\tnothex\n");
        Assert.Equal(2, r.MakeOffer("bad.txt").ExitCode);
        Assert.False(File.Exists(Path.Combine(r.Root, "bad.txt")));
        var r2 = new Rig();
        File.WriteAllText(r2.Plugins, "@version\t3.0.24\n");
        Assert.Equal(2, r2.MakeOffer("bad.txt").ExitCode);
        Assert.Equal(3, Ps(Offer, "-PackVersion", "3.0.24-4", "-Out", Path.Combine(r2.Root, "n.txt"), "-List", Path.Combine(r2.Root, "none.tsv"), "-Libraries", r2.Libraries).ExitCode);
    }

    [Fact]
    public void The_bundle_holds_each_archive_byte_for_byte_and_a_list_of_names_and_sha512()
    {
        var r = new Rig();
        var run = r.MakeBundle("bundle.zip");
        Assert.True(run.ExitCode == 0, run.Output);
        using var zip = ZipFile.OpenRead(Path.Combine(r.Root, "bundle.zip"));
        Assert.Equal(["SOURCES.txt", .. r.Rows.Select(x => x.File).Order(StringComparer.Ordinal)], zip.Entries.Select(e => e.FullName).ToArray());
        foreach (var (file, bytes) in r.Kept)
        {
            using var s = zip.GetEntry(file)!.Open();
            using var m = new MemoryStream();
            s.CopyTo(m);
            Assert.Equal(bytes, m.ToArray());
        }
        string list;
        using (var s = new StreamReader(zip.GetEntry("SOURCES.txt")!.Open(), new UTF8Encoding(false)))
            list = s.ReadToEnd();
        foreach (var row in r.Rows)
        {
            Assert.Contains($"{row.Hash}  {row.File}\n", list);
            Assert.Contains($"# {row.Name} {row.Version}: https://example.org/{row.Name.ToLowerInvariant()}-{row.Version}.tar.xz", list);
        }
        Assert.DoesNotContain('\r', list);
    }

    [Fact]
    public void Two_builds_of_the_bundle_give_the_same_bytes()
    {
        var r = new Rig();
        Assert.Equal(0, r.MakeBundle("one.zip").ExitCode);
        Assert.Equal(0, r.MakeBundle("two.zip").ExitCode);
        Assert.Equal(File.ReadAllBytes(Path.Combine(r.Root, "one.zip")), File.ReadAllBytes(Path.Combine(r.Root, "two.zip")));
        using var zip = ZipFile.OpenRead(Path.Combine(r.Root, "one.zip"));
        Assert.All(zip.Entries, e => Assert.Equal(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero).DateTime, e.LastWriteTime.DateTime));
    }

    [Fact]
    public void An_archive_that_does_not_match_its_listed_sha512_stops_the_bundle_and_leaves_no_file()
    {
        var r = new Rig();
        File.WriteAllText(Path.Combine(r.Sources, Rig.Disk(r.Rows[1])), "changed");
        var run = r.MakeBundle("bundle.zip");
        Assert.Equal(4, run.ExitCode);
        Assert.Contains(r.Rows[1].File, run.Output);
        Assert.False(File.Exists(Path.Combine(r.Root, "bundle.zip")));
    }

    [Fact]
    public void A_missing_archive_or_folder_stops_the_bundle_and_leaves_no_file()
    {
        var r = new Rig();
        File.Move(Path.Combine(r.Sources, Rig.Disk(r.Rows[0])), Path.Combine(r.Root, "moved.archive"));
        Assert.Equal(3, r.MakeBundle("bundle.zip").ExitCode);
        Assert.Equal(3, r.MakeBundle("bundle2.zip", Path.Combine(r.Root, "no-such-folder")).ExitCode);
        Assert.False(File.Exists(Path.Combine(r.Root, "bundle.zip")));
        Assert.False(File.Exists(Path.Combine(r.Root, "bundle2.zip")));
    }

    [Fact]
    public void The_bundle_refuses_an_existing_file_and_a_missing_parameter()
    {
        var r = new Rig();
        File.WriteAllText(Path.Combine(r.Root, "there.zip"), "keep me");
        Assert.Equal(64, r.MakeBundle("there.zip").ExitCode);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(r.Root, "there.zip")));
        Assert.Equal(64, Ps(Bundle, "-SourceFolder", r.Sources).ExitCode);
    }

    [Fact]
    public void The_bundle_keeps_the_original_file_names_and_no_kept_name_appears_in_it_or_in_the_offer()
    {
        var r = new Rig();
        Assert.Equal(0, r.MakeBundle("bundle.zip").ExitCode);
        Assert.Equal(0, r.MakeOffer("offer.txt").ExitCode);
        using var zip = ZipFile.OpenRead(Path.Combine(r.Root, "bundle.zip"));
        string list = new StreamReader(zip.GetEntry("SOURCES.txt")!.Open(), new UTF8Encoding(false)).ReadToEnd();
        string offer = File.ReadAllText(Path.Combine(r.Root, "offer.txt"));
        foreach (var row in r.Rows)
        {
            Assert.NotNull(zip.GetEntry(row.File));
            Assert.Null(zip.GetEntry(Rig.Disk(row)));
            Assert.DoesNotContain(Rig.Disk(row), list);
            Assert.DoesNotContain(Rig.Disk(row), offer);
        }
    }

    [Fact]
    public void Two_libraries_with_the_same_original_file_name_stop_the_bundle_and_the_offer()
    {
        var r = new Rig();
        string[] lines = File.ReadAllLines(r.Libraries);
        lines[2] = lines[2].Replace("lib2-2.0.2.tar.xz", "lib1-1.0.1.tar.xz");
        File.WriteAllLines(r.Libraries, lines);
        Assert.Equal(2, r.MakeBundle("bundle.zip").ExitCode);
        Assert.False(File.Exists(Path.Combine(r.Root, "bundle.zip")));
        Assert.Equal(2, r.MakeOffer("offer.txt").ExitCode);
        Assert.False(File.Exists(Path.Combine(r.Root, "offer.txt")));
    }

    [Fact]
    public void An_address_with_no_file_name_stops_the_bundle_and_the_offer()
    {
        var r = new Rig();
        string[] lines = File.ReadAllLines(r.Libraries);
        lines[1] = lines[1].Replace("https://example.org/lib1-1.0.1.tar.xz", "https://example.org/pub/");
        File.WriteAllLines(r.Libraries, lines);
        Assert.Equal(2, r.MakeBundle("bundle.zip").ExitCode);
        Assert.Equal(2, r.MakeOffer("offer.txt").ExitCode);
    }

    [Fact]
    public void The_checked_in_lists_give_a_bundle_whose_names_are_the_last_part_of_each_address()
    {
        var rows = File.ReadAllLines(RealLibraries).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')).ToArray();
        string[] names = [.. rows.Select(f => f[5][(f[5].LastIndexOf('/') + 1)..])];
        Assert.Equal(17, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("ffmpeg-8.1.2.tar.xz", names);
        Assert.DoesNotContain(names, n => n.EndsWith(".archive", StringComparison.Ordinal));
    }

    [Fact]
    public void The_checked_in_lists_give_an_offer_that_names_all_seventeen_archives_of_the_bundle()
    {
        string root = TestTemp.NewFolder("source-offer-real");
        string outFile = Path.Combine(root, "offer.txt");
        Assert.Equal(0, Ps(Offer, "-PackVersion", "3.0.24-4", "-Out", outFile).ExitCode);
        string text = File.ReadAllText(outFile);
        var rows = File.ReadAllLines(RealLibraries).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')).ToArray();
        Assert.Equal(17, rows.Length);
        foreach (var f in rows)
        {
            string original = f[5][(f[5].LastIndexOf('/') + 1)..];
            Assert.Contains($"  file     {original}   (in video-pack-library-sources-3.0.24-4.zip)", text);
            Assert.DoesNotContain($"{f[0]}-{f[1]}.archive", text);
            Assert.Contains(f[6], text);
        }
        string pin = File.ReadAllLines(RealPlugins).First(l => l.StartsWith("@source-sha256\t", StringComparison.Ordinal)).Split('\t')[1];
        Assert.Contains(pin, text);
    }
}
