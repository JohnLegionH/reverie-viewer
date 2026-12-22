// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Viewer.Core.Media.Helper;
using Viewer.MediaHelper;

// The helper takes commands on its input and ends when that input does, which is also what happens when the viewer dies.
// --ignore-input-end is for the test of the Windows job: it stays on after its input ends, as a hung helper would.
#if DEBUG
const bool testBuild = true;
#else
const bool testBuild = false;
#endif
// A release build takes no arguments at all (the viewer starts it with none), so it refuses every test switch before it does anything else.
if (HelperOptions.Refusal(args, testBuild: testBuild) is { } refusal)
{
    Console.Error.WriteLine(refusal);
    return 2;
}
if (OperatingSystem.IsLinux()) Linux.EndWithParent();
#if DEBUG
// A Debug build only (a build for tests and development; a Release build has no such way): one more root, from the PEM file that --test-trust-root or
// NV_MEDIA_TEST_TRUST_ROOT names, is trusted by the gate of this process alone, so a test can serve an https site with a certificate of its own.
// Nothing is installed; a build without it has no such way.
int rootArgument = Array.IndexOf(args, "--test-trust-root");
string? rootFile = rootArgument >= 0 && rootArgument + 1 < args.Length ? args[rootArgument + 1] : Environment.GetEnvironmentVariable("NV_MEDIA_TEST_TRUST_ROOT");
if (!string.IsNullOrEmpty(rootFile) && System.IO.File.Exists(rootFile))
    VlcEngine.TestRoots = [System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(System.IO.File.ReadAllText(rootFile))];
#endif

var surfaces = new Dictionary<int, Surface>();
VlcEngine? engine = null;   // loaded from the video pack when the viewer names one
var gate = new object();
using var done = new ManualResetEventSlim();
var drawing = new Thread(() =>
{
    for (long frame = 1; !done.Wait(33); frame++)
    {
        lock (gate)
            foreach (var surface in surfaces.Values)
            {
                if (surface.Playing is not null) continue;   // a playing surface is drawn by the engine
                TestPattern.Fill(surface.Pixels, surface.Frame.Width, surface.Frame.Height, frame);
                surface.Frame.Write(surface.Pixels, frame);
            }
    }
}) { IsBackground = true };
drawing.Start();
Console.WriteLine($"ready {HelperWire.Version}");

bool quit = false;
while (!quit && Console.ReadLine() is { } line)
{
#if DEBUG
    // a Debug build only, for the tests of what the helper's rights allow: reads a file, or connects to a port of this machine
    if (line.StartsWith("probe-read ", StringComparison.Ordinal))
    {
        try
        {
            using var read = new System.IO.FileStream(line[11..], System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
            Console.WriteLine($"probed {(read.ReadByte() < 0 ? "empty" : "read")} {line[11..]}");
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"probed refused {line[11..]}");
        }
        continue;
    }
    if (line.StartsWith("probe-connect ", StringComparison.Ordinal) && int.TryParse(line[14..], out int port))
    {
        try
        {
            using var connection = new System.Net.Sockets.TcpClient();
            connection.Connect(System.Net.IPAddress.Loopback, port);
            Console.WriteLine($"probed connected {port}");
        }
        catch (System.Net.Sockets.SocketException)
        {
            Console.WriteLine($"probed refused {port}");
        }
        continue;
    }
    // makes a new file that is gone again when closed
    if (line.StartsWith("probe ", StringComparison.Ordinal))
    {
        try
        {
            using var probe = new System.IO.FileStream(line[6..], System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None, 16, System.IO.FileOptions.DeleteOnClose);
            probe.WriteByte(1);
            Console.WriteLine($"probed wrote {line[6..]}");
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"probed refused {line[6..]}");
        }
        continue;
    }
#endif
    if (HelperWire.Parse(line) is not { } command) continue;
    lock (gate)
    {
        switch (command.Verb)
        {
            case "quit":
                quit = true;
                break;
            case "close":
                if (surfaces.Remove(command.Id, out var gone))
                {
                    gone.Playing?.Dispose();
                    gone.Frame.Dispose();
                }
                break;
            case "pack":
                try
                {
                    var loaded = VlcEngine.Load(command.Map);
                    // what plays belongs to the engine being replaced
                    foreach (var playing in surfaces.Values)
                    {
                        playing.Playing?.Dispose();
                        playing.Playing = null;
                    }
                    engine?.Dispose();
                    engine = loaded;
                    Console.WriteLine("pack loaded");
                }
                catch (InvalidOperationException e)
                {
                    Console.WriteLine($"error pack {e.Message}");
                }
                break;
            case "playurl":
                if (!surfaces.TryGetValue(command.Id, out var shown)) Console.WriteLine($"error {command.Id} no such surface");
                else if (engine is null) Console.WriteLine($"error {command.Id} no video pack is loaded");
                else
                {
                    shown.Playing?.Dispose();
                    shown.Playing = null;
                    int id = command.Id;
                    try
                    {
                        shown.Playing = engine.PlayUrl(shown.Frame, command.Map, command.Loop,
                            block => Console.WriteLine($"sound {id} {Convert.ToBase64String(block)}"),
                            (frames, samples, rms) => Console.WriteLine($"ended {id} frames={frames} samples={samples} rms={rms}"),
                            reason => Console.WriteLine($"error {id} {reason}"),
                            site => { lock (shown.Allowed) return shown.Allowed.Contains(site); },
                            address => Console.WriteLine($"needsite {id} {address}"),
                            (address, why) => Console.WriteLine($"refused {id} {why switch { GateRefusal.Certificate => "certificate", GateRefusal.NotVideo => "notvideo", GateRefusal.ErrorAnswer => "erroranswer", GateRefusal.LocalAddress => "localaddress", GateRefusal.LocalStopped => "localstopped", _ => "downgrade" }} {address.AbsoluteUri}"),
                            command.Judge,
                            () => Console.WriteLine($"left {id}"));
                        Console.WriteLine($"playing {id}");
                    }
                    catch (InvalidOperationException e)
                    {
                        Console.WriteLine($"error {id} {e.Message}");
                    }
                }
                break;
            case "local":
                // the person's switch for addresses on their own network; every gate reads it for each request, and switching it off stops a video that plays from such an address
                LocalNetworkSwitch.Told(command);
                break;
            case "token":
                // the token the viewer made for this session: every gate made from now on refuses a request that does not carry it
                LocalNetworkSwitch.Told(command);
                break;
            case "allow":
                if (surfaces.TryGetValue(command.Id, out var granted))
                    lock (granted.Allowed) granted.Allowed.Add(command.Map.ToLowerInvariant());
                break;
            case "open":
                try
                {
                    var frame = SharedFrame.Open(command.Map);
                    surfaces[command.Id] = new Surface(frame, new byte[frame.Width * frame.Height * 4]);
                    Console.WriteLine($"opened {command.Id}");
                }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException)
                {
                    Console.WriteLine($"error {command.Id} {e.GetType().Name}");
                }
                break;
        }
    }
}
#if DEBUG
if (!quit && args.Contains("--ignore-input-end")) Thread.Sleep(TimeSpan.FromMinutes(2));
#endif
done.Set();
drawing.Join();
foreach (var surface in surfaces.Values)
{
    surface.Playing?.Dispose();
    surface.Frame.Dispose();
}
engine?.Dispose();
return 0;

/// <summary>One surface: its shared picture, the test pattern's buffer, and the file playing on it, if any.</summary>
internal sealed class Surface(SharedFrame frame, byte[] pixels)
{
    public SharedFrame Frame { get; } = frame;
    public byte[] Pixels { get; } = pixels;
    public VlcEngine.Session? Playing { get; set; }
    /// <summary>The further sites this surface may fetch from (the person allowed them); the video's own site is always allowed. Locked on itself: the gate asks from its own threads.</summary>
    public HashSet<string> Allowed { get; } = new(StringComparer.Ordinal);
}

internal static class Linux
{
    [DllImport("libc", EntryPoint = "prctl")]
    private static extern int Prctl(int option, ulong arg2, ulong arg3, ulong arg4, ulong arg5);

    public static void EndWithParent() => Prctl(1 /* PR_SET_PDEATHSIG */, 9 /* SIGKILL */, 0, 0, 0);
}
