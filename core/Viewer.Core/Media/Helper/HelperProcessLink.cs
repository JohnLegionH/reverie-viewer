// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Viewer.Core.Media.Helper;

/// <summary>
/// The helper as a real process. It ends when the viewer does: its input closes with the viewer's end of the pipe, and on Windows it
/// is also in a job that the system ends, with everything the helper started, when the viewer's handle to it goes. (On Linux the
/// helper asks the system for a signal on its parent's death.)
/// </summary>
public sealed class HelperProcessLink : IHelperLink
{
    private readonly Process _process;
    private readonly ConcurrentQueue<string> _lines = new();
    private IntPtr _job;

    private HelperProcessLink(Process process, IntPtr job) => (_process, _job) = (process, job);

    public static HelperProcessLink Start(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        var process = Process.Start(info) ?? throw new InvalidOperationException("the media helper did not start");
        var link = new HelperProcessLink(process, OperatingSystem.IsWindows() ? KillOnCloseJob(process) : IntPtr.Zero);
        // a viewer that stops reading loses the helper's newest lines; the sound goes first, so that an answer still gets through
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is { } arrived) link.LineArrived?.Invoke(arrived);
            if (e.Data is { } line && (link._lines.Count < (line.StartsWith("sound ", StringComparison.Ordinal) ? 128 : 1024) || IsControl(line))) link._lines.Enqueue(line);
        };
        process.BeginOutputReadLine();
        return link;
    }

    // the lines that say what happened to a surface are never dropped for a full queue: a lost "needsite" or "ended" leaves a surface stopped for good
    private static bool IsControl(string line) =>
        line.StartsWith("needsite ", StringComparison.Ordinal) || line.StartsWith("refused ", StringComparison.Ordinal) || line.StartsWith("ended ", StringComparison.Ordinal) || line.StartsWith("error ", StringComparison.Ordinal);

    /// <summary>Raised on the reading thread the moment a line arrives, before anything polls for it: a test that times lines must not time its own polling.</summary>
    internal event Action<string>? LineArrived;

    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;

    public void Send(string line)
    {
        try
        {
            _process.StandardInput.WriteLine(line);
            _process.StandardInput.Flush();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { }   // gone: HasExited says so
    }

    public bool TryReceive(out string line) => _lines.TryDequeue(out line!);

    internal void CloseJobForTest()
    {
        if (OperatingSystem.IsWindows() && _job != IntPtr.Zero) CloseHandle(_job);
        _job = IntPtr.Zero;
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                // Ends it and goes on: the caller is the window's thread (quit, or Remove in Preferences). The files of the engine's library are
                // free a moment later, which the removal of the video pack waits for in the frame loop (VideoPackRemover), not here.
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        CloseJobForTest();
        _process.Dispose();
    }

    private static IntPtr KillOnCloseJob(Process process)
    {
        IntPtr job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
        if (job == IntPtr.Zero) return job;
        var limits = new ExtendedLimits { Basic = { LimitFlags = 0x2000 } };   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>()) && AssignProcessToJobObject(job, process.Handle))
            return job;
        CloseHandle(job);
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadTransfer, WriteTransfer, OtherTransfer;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateJobObjectW(IntPtr attributes, IntPtr name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
}
