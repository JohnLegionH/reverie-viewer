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
    public void The_running_helper_is_at_low_integrity_with_no_administrator_group_and_no_privileges()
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

            Assert.True(IsTokenRestricted(token), "the helper's token has no restricting identifiers");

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
        string name = "reverie-helper-probe-" + Guid.NewGuid().ToString("N") + ".tmp";
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal("refused", Probe(Path.Combine(profile, name)));
        // the one place in a profile that any low-integrity program may write to
        Assert.Equal("refused", Probe(Path.Combine(profile, "AppData", "LocalLow", name)));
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

    [Fact]
    public void The_viewer_shows_that_video_cannot_play_when_the_helper_is_refused()
    {
        string Source(string name) => File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", name));
        Assert.Matches(@"media\.Helper\.StartRefused \+= \(\) => _mediaNotes\.Enqueue\(\(""media\.note\.noplayer"", 0\)\);", Source("Main.MediaSurfaces.cs"));
        // and again for a later click, not silence
        Assert.Matches(@"if \(media\.Helper\.CannotStart\)\s*\{\s*_mediaNotes\.Enqueue\(\(""media\.note\.noplayer"", 0\)\);", Source("Main.MediaClick.cs"));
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
