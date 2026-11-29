// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Runtime.InteropServices;
using NvTools;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The launcher's restore of a minimised test window (tools\TestWindowPlacement.cs, OffScreenRestore) and the viewer's own
/// (host\Viewer.Godot\TestWindow.cs, RestoreOffScreen), each on a window of this test's own, which records every position it takes while it is not minimised. The window cannot be activated; it is
/// opened minimised and only ever shown without activation. A Windows facility: the tests return at once elsewhere.
/// </summary>
public sealed class OffScreenRestoreTests
{
    private const int Width = 640, Height = 400;
    private const int WsCaption = 0x00C00000, WsExNoActivate = 0x08000000, WsExToolWindow = 0x00000080, WsExLayered = 0x00080000;
    private const int GwlExStyle = -20, SwShowMinNoActivate = 7;
    private const uint WmWindowPosChanged = 0x0047;

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int L, T, R, B; }
    private delegate IntPtr WndProc(IntPtr h, uint message, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClass { public uint Style; public IntPtr Proc; public int ClsExtra, WndExtra; public IntPtr Instance, Icon, Cursor, Background; public string? Menu; public string Name; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref WndClass c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string name, IntPtr instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr h, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect r, uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    private sealed record Outcome(List<string> OnMonitor, Rect Final, Rect ClientBefore, Rect ClientAfter, bool Minimised, int ExStyle, bool TookForeground, int OffX);

    private static string Text(Rect r) => $"{r.L},{r.T},{r.R},{r.B}";

    private static Outcome RestoreAWindowOfOurOwn(Action<IntPtr, int, int> restore)
    {
        var onMonitor = new List<string>();
        bool watching = false;
        WndProc proc = (h, message, w, l) =>
        {
            if (watching && message == WmWindowPosChanged && IsWindowVisible(h) && !IsIconic(h))
            {
                GetWindowRect(h, out var now);
                if (MonitorFromRect(ref now, 0) != IntPtr.Zero) onMonitor.Add(Text(now));
            }
            return DefWindowProcW(h, message, w, l);
        };
        string name = "nv-offscreen-restore-test-" + Guid.NewGuid().ToString("N");
        var cls = new WndClass { Proc = Marshal.GetFunctionPointerForDelegate(proc), Name = name };
        Assert.NotEqual(0, RegisterClassW(ref cls));
        IntPtr window = IntPtr.Zero;
        try
        {
            // an ordinary window whose normal place is on a monitor, as the engine leaves a test window
            window = CreateWindowExW(WsExNoActivate, name, "restore test", WsCaption, 200, 200, Width, Height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, window);
            GetClientRect(window, out var clientBefore);
            ShowWindow(window, SwShowMinNoActivate);
            Assert.True(IsIconic(window));
            // beyond the right edge of all the monitors together
            int offX = GetSystemMetrics(76) + GetSystemMetrics(78) + 256;
            watching = true;
            restore(window, offX, 0);
            watching = false;
            GetWindowRect(window, out var final);
            GetClientRect(window, out var clientAfter);
            return new Outcome(onMonitor, final, clientBefore, clientAfter, IsIconic(window), GetWindowLong(window, GwlExStyle), GetForegroundWindow() == window, offX);
        }
        finally
        {
            if (window != IntPtr.Zero) DestroyWindow(window);
            UnregisterClassW(name, IntPtr.Zero);
            GC.KeepAlive(proc);
        }
    }

    [Fact]
    public void A_minimised_window_is_never_on_a_monitor_while_it_is_brought_back()
    {
        if (!OperatingSystem.IsWindows()) return;
        var o = RestoreAWindowOfOurOwn(OffScreenRestore.Restore);
        Assert.Empty(o.OnMonitor);
    }

    [Fact]
    public void The_window_ends_restored_at_its_place_with_its_size_and_style()
    {
        if (!OperatingSystem.IsWindows()) return;
        var o = RestoreAWindowOfOurOwn(OffScreenRestore.Restore);
        AssertEndsInPlace(o);
    }

    [Fact]
    public void The_viewers_restore_never_has_a_minimised_window_on_a_monitor()
    {
        if (!OperatingSystem.IsWindows()) return;
        var o = RestoreAWindowOfOurOwn(global::Viewer.Godot.TestWindow.RestoreOffScreen);
        Assert.Empty(o.OnMonitor);
    }

    [Fact]
    public void The_viewers_restore_ends_at_its_place_with_the_windows_size_and_style()
    {
        if (!OperatingSystem.IsWindows()) return;
        AssertEndsInPlace(RestoreAWindowOfOurOwn(global::Viewer.Godot.TestWindow.RestoreOffScreen));
    }

    private static void AssertEndsInPlace(Outcome o)
    {
        Assert.False(o.Minimised);
        Assert.Equal(Text(new Rect { L = o.OffX, T = 0, R = o.OffX + Width, B = Height }), Text(o.Final));
        Assert.Equal(Text(o.ClientBefore), Text(o.ClientAfter));
        Assert.Equal(WsExNoActivate, o.ExStyle & (WsExNoActivate | WsExToolWindow | WsExLayered));
        Assert.False(o.TookForeground);
    }
}
