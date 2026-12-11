// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Viewer.Core.Media.Helper;

// The helper takes commands on its input and ends when that input does, which is also what happens when the viewer dies.
// --ignore-input-end is for the test of the Windows job: it stays on after its input ends, as a hung helper would.
if (OperatingSystem.IsLinux()) Linux.EndWithParent();

var surfaces = new Dictionary<int, (SharedFrame Frame, byte[] Pixels)>();
var gate = new object();
using var done = new ManualResetEventSlim();
var drawing = new Thread(() =>
{
    for (long frame = 1; !done.Wait(33); frame++)
    {
        lock (gate)
            foreach (var surface in surfaces.Values)
            {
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
    if (HelperWire.Parse(line) is not { } command) continue;
    lock (gate)
    {
        switch (command.Verb)
        {
            case "quit":
                quit = true;
                break;
            case "close":
                if (surfaces.Remove(command.Id, out var gone)) gone.Frame.Dispose();
                break;
            case "open":
                try
                {
                    var frame = SharedFrame.Open(command.Map);
                    surfaces[command.Id] = (frame, new byte[frame.Width * frame.Height * 4]);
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
if (!quit && args.Contains("--ignore-input-end")) Thread.Sleep(TimeSpan.FromMinutes(2));
done.Set();
drawing.Join();
foreach (var surface in surfaces.Values) surface.Frame.Dispose();

internal static class Linux
{
    [DllImport("libc", EntryPoint = "prctl")]
    private static extern int Prctl(int option, ulong arg2, ulong arg3, ulong arg4, ulong arg5);

    public static void EndWithParent() => Prctl(1 /* PR_SET_PDEATHSIG */, 9 /* SIGKILL */, 0, 0, 0);
}
