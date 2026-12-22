// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Viewer.Core.Diagnostics;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>What the running helper may do on Windows: read from the real process and tried from inside it.</summary>
public sealed class HelperSandboxTests
{
    private static readonly string Program = Path.Combine(AppContext.BaseDirectory, "Viewer.MediaHelper.exe");
    private static readonly TimeSpan Cap = TimeSpan.FromSeconds(30);

    private static string Scratch()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "helper-sandbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Until(Func<bool> done, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < Cap, "timed out: " + what);
            Thread.Sleep(15);
        }
    }

    // a helper with one surface that has drawn: it runs, it was told its surface over its input, and it writes into the shared picture
    private static MediaHelperClient Running(string folder, List<string> said)
    {
        var sink = new ListSink();
        var client = MediaHelperClient.ForProgram(Program, new CoreLog(sink, "test"));
        Assert.NotNull(client);
        client.Folder = folder;
        client.Said += said.Add;
        var frame = client.Open("a", 16, 16);
        Assert.True(frame is not null, "the helper did not start: " + sink.Text);
        var pixels = new byte[16 * 16 * 4];
        Until(() => { client.Poll(); return frame.TryRead(pixels); }, "a picture from the helper");
        return client;
    }

    [Fact]
    public void The_running_helper_is_at_low_integrity_with_no_administrator_group_and_no_privilege_but_passing_through_folders()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var client = Running(Scratch(), []);
        using var helper = Process.GetProcessById(client.ProcessId);
        Assert.True(OpenProcessToken(helper.SafeHandle, 0x0008 /* TOKEN_QUERY */, out var token), new Win32Exception().Message);
        using (token)
        {
            var label = Information(token, 25);   // TokenIntegrityLevel
            string level = new SecurityIdentifier(Marshal.ReadIntPtr(label.Pointer)).Value;
            label.Dispose();
            Assert.Equal("S-1-16-4096", level);   // low

            // no restricting identifiers: with them, Windows' TLS library gives no credentials and https does not play
            Assert.False(IsTokenRestricted(token), "the helper's token is restricted to identifiers");

            using var groups = Information(token, 2);   // TokenGroups: the count, then pairs of identifier and attributes
            int count = Marshal.ReadInt32(groups.Pointer);
            var allowed = new List<string>();
            for (int i = 0; i < count; i++)
            {
                nint at = groups.Pointer + IntPtr.Size + i * IntPtr.Size * 2;
                uint attributes = (uint)Marshal.ReadInt32(at + IntPtr.Size);
                string sid = new SecurityIdentifier(Marshal.ReadIntPtr(at)).Value;
                if ((attributes & 0x4) != 0 /* enabled */ && (attributes & 0x20) == 0 /* not the integrity label */) allowed.Add(sid);
            }
            // Everyone, Users, Authenticated Users and this logon: no administrator or other group that grants more
            Assert.All(allowed, sid => Assert.True(sid is "S-1-1-0" or "S-1-5-32-545" or "S-1-5-11" || sid.StartsWith("S-1-5-5-", StringComparison.Ordinal), "an enabled group: " + sid));

            using var privileges = Information(token, 3);   // TokenPrivileges: the count, then 12 bytes each
            int held = Marshal.ReadInt32(privileges.Pointer);
            Assert.True(held <= 1, $"{held} privileges");
            if (held == 1) Assert.Equal(23, Marshal.ReadInt32(privileges.Pointer + 4));   // SeChangeNotifyPrivilege: passing through folders
        }
    }

    private static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string ProbeName() => "reverie-helper-probe-" + Guid.NewGuid().ToString("N") + ".tmp";

    // asks the running helper to try something, and gives its one word answer
    private static string Ask(MediaHelperClient client, List<string> said, string verb, string what)
    {
        said.Clear();
        client.SendForTest(verb + " " + what);
        Until(() => { client.Poll(); return said.Any(l => l.StartsWith("probed ", StringComparison.Ordinal)); }, "the answer about " + what);
        return said.First(l => l.StartsWith("probed ", StringComparison.Ordinal)).Split(' ')[1];
    }

    [Fact]
    public void A_write_to_a_folder_that_starts_programs_with_Windows_fails_from_inside_the_helper()
    {
        if (!OperatingSystem.IsWindows()) return;
        var said = new List<string>();
        using var client = Running(Scratch(), said);
        string startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        Assert.True(Directory.Exists(startup), "no Startup folder: " + startup);
        string path = Path.Combine(startup, ProbeName());
        Assert.Equal("refused", Ask(client, said, "probe", path));
        Assert.False(File.Exists(path), "the probe left a file behind");
    }

    [Fact]
    public void It_can_still_write_to_low_integrity_places_read_the_persons_files_and_connect()
    {
        if (!OperatingSystem.IsWindows()) return;
        var said = new List<string>();
        using var client = Running(Scratch(), said);

        // LocalLow is the low-integrity place in every profile
        string low = Path.Combine(Profile, "AppData", "LocalLow", ProbeName());
        Assert.Equal("wrote", Ask(client, said, "probe", low));
        Assert.False(File.Exists(low), "the probe left a file behind");

        string mine = Path.Combine(Profile, ProbeName());
        using (var file = new FileStream(mine, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 16, FileOptions.DeleteOnClose))
        {
            file.WriteByte(1);
            file.Flush();
            Assert.Equal("read", Ask(client, said, "probe-read", mine));
        }
        Assert.False(File.Exists(mine), "the test left a file behind");

        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            Assert.Equal("connected", Ask(client, said, "probe-connect", ((System.Net.IPEndPoint)listener.LocalEndpoint).Port.ToString()));
        }
        finally { listener.Stop(); }
    }

    // a helper that is gone as soon as it is looked at
    private sealed class DeadLink : IHelperLink
    {
        public void Send(string line) { }
        public bool TryReceive(out string line) { line = ""; return false; }
        public bool HasExited => true;
        public void Dispose() { }
    }

    [Fact]
    public void A_helper_that_starts_and_dies_three_times_is_given_up_once()
    {
        int started = 0, told = 0;
        using var client = new MediaHelperClient(() => { started++; return new DeadLink(); }, () => TimeSpan.Zero);
        client.GivenUp += () => told++;
        for (int death = 1; death <= 3; death++)
        {
            Assert.NotNull(client.Open("a", 16, 16));
            client.Poll();
            Assert.Equal(death == 3, client.GaveUp);
            Assert.Equal(death == 3 ? 1 : 0, told);
        }
        Assert.Null(client.Open("a", 16, 16));
        Assert.Equal((3, 1), (started, told));
    }

    [Fact]
    public void A_refused_start_has_its_own_words_with_a_render_case_at_100_150_and_200_percent()
    {
        var strings = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Shell", "Strings", "en.json")))!;
        Assert.Equal("This video can't play: Windows would not start the video player with reduced rights. The log has the reason.",
            strings.GetValueOrDefault("media.note.refused"));
        string runner = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "tools", "render.ps1"));
        string scenes = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "TestRender.Ui.cs"));
        foreach (string size in new[] { "", "-150", "-200" })
        {
            Assert.Contains("\"media-note-refused" + size + "\"", runner);
            Assert.Contains("\"media-note-refused" + size + "\"", scenes);
        }
        Assert.Contains("case \"media-note-refused\":", scenes);
    }

    [Fact]
    public void A_write_to_the_users_profile_fails_from_inside_the_helper_and_one_in_its_own_folder_succeeds()
    {
        if (!OperatingSystem.IsWindows()) return;
        string folder = Scratch();
        var said = new List<string>();
        using var client = Running(folder, said);
        string Probe(string path)
        {
            said.Clear();
            client.SendForTest("probe " + path);
            Until(() => { client.Poll(); return said.Any(l => l.StartsWith("probed ", StringComparison.Ordinal)); }, "the answer about " + path);
            string answer = said.First(l => l.StartsWith("probed ", StringComparison.Ordinal)).Split(' ')[1];
            Assert.False(File.Exists(path), "the probe left a file behind");
            return answer;
        }
        string name = ProbeName();
        Assert.Equal("refused", Probe(Path.Combine(Profile, name)));
        Assert.Equal("refused", Probe(Path.Combine(Scratch(), name)));
        Assert.Equal("wrote", Probe(Path.Combine(folder, name)));
        // a path outside ASCII (a person's name in a profile folder) reaches it, and comes back, unchanged
        string accented = Path.Combine(folder, "é漢-" + name);
        Assert.Equal("wrote", Probe(accented));
        Assert.Contains("probed wrote " + accented, said);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void When_the_system_will_not_start_the_helper_that_way_none_is_started_and_the_log_says_why(bool notAProgram)
    {
        if (!OperatingSystem.IsWindows()) return;
        string scratch = Scratch(), folder = Path.Combine(scratch, "own"), program = Program;
        if (notAProgram)
        {
            program = Path.Combine(scratch, "not-a-program.exe");
            File.WriteAllText(program, "not a program");
        }
        else File.WriteAllText(folder, "a file where the helper's folder is to be");
        var sink = new ListSink();
        using var client = MediaHelperClient.ForProgram(program, new CoreLog(sink, "test"));
        Assert.NotNull(client);
        client.Folder = folder;
        int told = 0;
        client.StartRefused += () => told++;
        Assert.Null(client.Open("a", 16, 16));
        Assert.False(client.Running);
        Assert.Equal(0, client.ProcessId);
        Assert.True(client.CannotStart);
        Assert.Null(client.Open("b", 16, 16));
        Assert.Equal(1, told);
        var line = Assert.Single(sink.Entries, e => e.Event == "media.helper.start-refused");
        Assert.Contains(line.Fields, f => f.Key == "reason" && f.Value.Length > 10);
    }

    // Windows refuses the process itself, and would accept a start with normal rights: no file has the name asked for, only that name with
    // ".exe" after it. The reduced start runs exactly the name given; a plain start of a name with no extension adds ".exe".
    [Fact]
    public void A_start_refused_at_process_creation_is_not_tried_again_with_normal_rights()
    {
        if (!OperatingSystem.IsWindows()) return;
        string scratch = Scratch(), program = Path.Combine(scratch, "helper");
        // a console program that ends by itself, so that a start that should not happen opens no window and leaves nothing running
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), program + ".exe");
        using (var plain = Process.Start(new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            plain.StandardOutput.ReadToEnd();
            Assert.True(plain.WaitForExit(Cap), "the plain start did not end");
        }

        HelperProcessLink? link = null;
        var refused = Record.Exception(() => link = HelperProcessLink.StartIn(Path.Combine(scratch, "own"), program));
        link?.Dispose();
        Assert.IsType<HelperRefusedException>(refused);
        Assert.StartsWith("Windows did not start it with reduced rights", refused.Message);
    }

    [Fact]
    public void The_viewer_shows_that_video_cannot_play_when_the_helper_is_refused()
    {
        string Source(string name) => File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", name));
        Assert.Matches(@"media\.Helper\.StartRefused \+= \(\) => _mediaNotes\.Enqueue\(\(""media\.note\.refused"", 0\)\);", Source("Main.MediaSurfaces.cs"));
        Assert.Matches(@"media\.Helper\.GivenUp \+= \(\) => _mediaNotes\.Enqueue\(\(""media\.note\.noplayer"", 0\)\);", Source("Main.MediaSurfaces.cs"));
        // and again for a later click, not silence
        Assert.Matches(@"if \(media\.Helper\.CannotStart\)\s*\{\s*_mediaNotes\.Enqueue\(\(""media\.note\.refused"", 0\)\);", Source("Main.MediaClick.cs"));
        Assert.Matches(@"if \(media\.Helper\.GaveUp\)\s*\{\s*_mediaNotes\.Enqueue\(\(""media\.note\.noplayer"", 0\)\);", Source("Main.MediaClick.cs"));
    }

    private sealed class Buffer(nint pointer) : IDisposable
    {
        public nint Pointer { get; } = pointer;
        public void Dispose() => Marshal.FreeHGlobal(Pointer);
    }

    private static Buffer Information(SafeAccessTokenHandle token, int what)
    {
        GetTokenInformation(token, what, 0, 0, out int size);
        var buffer = new Buffer(Marshal.AllocHGlobal(size));
        Assert.True(GetTokenInformation(token, what, buffer.Pointer, size, out _), new Win32Exception().Message);
        return buffer;
    }

    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int what, nint into, int size, out int needed);
    [DllImport("advapi32.dll")] private static extern bool IsTokenRestricted(SafeAccessTokenHandle token);
}
