// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;

namespace Viewer.Core.Media.Helper;

/// <summary>
/// The helper as a real process. It ends when the viewer does: its input closes with the viewer's end of the pipe, and on Windows it
/// is also in a job that the system ends, with everything the helper started, when the viewer's handle to it goes. (On Linux the
/// helper asks the system for a signal on its parent's death.) On Windows it runs with reduced rights (<see cref="HelperSandbox"/>),
/// or not at all.
/// </summary>
public sealed class HelperProcessLink : IHelperLink
{
    private readonly Func<bool> _exited;
    private readonly Action _end, _close;
    private readonly TextWriter _input;
    private readonly ConcurrentQueue<string> _lines = new();
    private IntPtr _job;

    private HelperProcessLink(int id, Func<bool> exited, Action end, Action close, TextWriter input, IntPtr job) =>
        (ProcessId, _exited, _end, _close, _input, _job) = (id, exited, end, close, input, job);

    public static HelperProcessLink Start(string program, params string[] arguments) => StartIn(null, program, arguments);

    /// <summary>
    /// Starts the program. On Windows <paramref name="folder"/> (made if need be; by default one in the folder for temporary files) is the one
    /// place it can write, and <see cref="HelperRefusedException"/> says why it was not started.
    /// </summary>
    public static HelperProcessLink StartIn(string? folder, string program, params string[] arguments)
    {
        if (OperatingSystem.IsWindows()) return StartReduced(folder, program, arguments);
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        var plain = Process.Start(info) ?? throw new InvalidOperationException("the media helper did not start");
        var other = new HelperProcessLink(plain.Id, () => plain.HasExited, () => plain.Kill(entireProcessTree: true), plain.Dispose, plain.StandardInput, IntPtr.Zero);
        plain.OutputDataReceived += (_, e) => { if (e.Data is { } line) other.Arrived(line); };
        plain.BeginOutputReadLine();
        return other;
    }

    [SupportedOSPlatform("windows")]
    private static HelperProcessLink StartReduced(string? folder, string program, string[] arguments)
    {
        folder = Path.GetFullPath(folder ?? Path.Combine(Path.GetTempPath(), "reverie-media-helper"));
        var made = HelperSandbox.Start(program, arguments, folder);
        // the job first, then it runs: nothing it does happens outside the job
        var process = made.Process;
        var link = new HelperProcessLink(made.ProcessId,
            () => WaitForSingleObject(process, 0) == 0,
            () => TerminateProcess(process, 1),
            () =>
            {
                try { made.Input.Dispose(); }
                catch (IOException) { }   // the other end is gone
                process.Dispose();
            },
            new StreamWriter(made.Input, new UTF8Encoding(false)) { AutoFlush = true },
            KillOnCloseJob(process.DangerousGetHandle()));
        var reader = new Thread(() =>
        {
            using var output = new StreamReader(made.Output, new UTF8Encoding(false));
            try
            {
                while (output.ReadLine() is { } line) link.Arrived(line);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }) { IsBackground = true, Name = "media helper output" };
        reader.Start();
        made.Resume();
        return link;
    }

    // a viewer that stops reading loses the helper's newest lines; the sound goes first, so that an answer still gets through
    private void Arrived(string line)
    {
        LineArrived?.Invoke(line);
        if (_lines.Count < (line.StartsWith("sound ", StringComparison.Ordinal) ? 128 : 1024) || IsControl(line)) _lines.Enqueue(line);
    }

    // the lines that say what happened to a surface are never dropped for a full queue: a lost "needsite" or "ended" leaves a surface stopped for good
    private static bool IsControl(string line) =>
        line.StartsWith("needsite ", StringComparison.Ordinal) || line.StartsWith("refused ", StringComparison.Ordinal) || line.StartsWith("ended ", StringComparison.Ordinal) || line.StartsWith("error ", StringComparison.Ordinal);

    /// <summary>Raised on the reading thread the moment a line arrives, before anything polls for it: a test that times lines must not time its own polling.</summary>
    internal event Action<string>? LineArrived;

    public int ProcessId { get; }
    public bool HasExited => _exited();

    public void Send(string line)
    {
        try
        {
            _input.WriteLine(line);
            _input.Flush();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { }   // gone: HasExited says so
    }

    public bool TryReceive(out string line) => _lines.TryDequeue(out line!);

    internal void CloseJobForTest()
    {
        if (OperatingSystem.IsWindows() && _job != IntPtr.Zero) CloseHandle(_job);
        _job = IntPtr.Zero;
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!_exited())
            {
                // Ends it and goes on: the caller is the window's thread (quit, or Remove in Preferences). The files of the engine's library are
                // free a moment later, which the removal of the video pack waits for in the frame loop (VideoPackRemover), not here.
                _end();
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        CloseJobForTest();
        _close();
    }

    private static IntPtr KillOnCloseJob(IntPtr process)
    {
        IntPtr job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
        if (job == IntPtr.Zero) return job;
        var limits = new ExtendedLimits { Basic = { LimitFlags = 0x2000 } };   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>()) && AssignProcessToJobObject(job, process))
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
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(Microsoft.Win32.SafeHandles.SafeProcessHandle process, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle process, uint code);
}
