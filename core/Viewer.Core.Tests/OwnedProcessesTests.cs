// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NvTools;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The test scripts move, hide and restyle only windows of processes their own launch started (tools\OwnedProcesses.cs). A process
/// counts as started by the launch only when the launch recorded its process id and creation time, and a live process has that id
/// and that creation time now. A process's parent id is never used: Windows keeps a parent's id in a child's record after the parent
/// has ended, so a new process given that id would appear to be the parent of programs a person started long before.
/// </summary>
public class OwnedProcessesTests
{
    private const long Earlier = 133_000_000_000_000_000, Later = 134_000_000_000_000_000;

    [Fact]
    public void A_recorded_process_alive_with_the_same_creation_time_is_owned()
    {
        var owned = OwnedProcesses.Select(new[] { new LaunchRecord(8828, Later) }, id => id == 8828 ? Later : 0);
        Assert.Equal(new[] { 8828 }, owned);
    }

    [Fact]
    public void A_reused_process_id_with_another_creation_time_is_not_owned()
    {
        // the id of a run's process that has ended, given by Windows to an unrelated program started later
        var owned = OwnedProcesses.Select(new[] { new LaunchRecord(23564, Earlier) }, id => Later);
        Assert.Empty(owned);
    }

    [Fact]
    public void A_process_whose_creation_time_cannot_be_read_is_not_owned()
    {
        var owned = OwnedProcesses.Select(new[] { new LaunchRecord(4242, Later) }, id => 0);
        Assert.Empty(owned);
    }

    [Fact]
    public void A_program_whose_stale_parent_id_equals_the_launched_process_is_never_selected()
    {
        // the case seen in a measuring run: a browser started hours earlier by a launcher that has since ended still names that
        // launcher's process id as its parent; the run's own process was given the same id. Only the run's records count.
        var records = new[] { new LaunchRecord(8828, Later) };
        var created = new Dictionary<int, long> { [8828] = Later, [11436] = Earlier };
        var owned = OwnedProcesses.Select(records, id => created.TryGetValue(id, out var t) ? t : 0);
        Assert.DoesNotContain(11436, owned);
        var windows = new[] { new WindowEntry((IntPtr)0x104D6, 11436) };
        Assert.Empty(OwnedProcesses.SelectWindows(windows, owned));
    }

    [Fact]
    public void Only_windows_of_owned_processes_are_selected()
    {
        var windows = new[]
        {
            new WindowEntry((IntPtr)0x10, 100), new WindowEntry((IntPtr)0x20, 200), new WindowEntry((IntPtr)0x30, 100), new WindowEntry((IntPtr)0x40, 300),
        };
        Assert.Equal(new[] { (IntPtr)0x10, (IntPtr)0x30 }, OwnedProcesses.SelectWindows(windows, new[] { 100 }));
        Assert.Empty(OwnedProcesses.SelectWindows(windows, new int[0]));
    }

    [Fact]
    public void Record_lines_round_trip_and_damaged_lines_are_skipped()
    {
        var lines = new[]
        {
            OwnedProcesses.FormatLine(8828, Later, "godot.ps1"),
            "not a record",
            "12\tnot-a-time",
            "-5\t" + Later,
            "",
            OwnedProcesses.FormatLine(16892, Earlier, "crash-watch"),
        };
        var records = OwnedProcesses.ParseLines(lines);
        Assert.Equal(new[] { (8828, Later), (16892, Earlier) }, records.Select(r => (r.Pid, r.CreationFileTimeUtc)).ToArray());
    }

    [Fact]
    public void An_empty_record_selects_nothing()
    {
        Assert.Empty(OwnedProcesses.ParseLines(new string[0]));
        Assert.Empty(OwnedProcesses.Select(new LaunchRecord[0], id => Later));
    }

    [Fact]
    public void The_creation_time_read_for_this_process_is_its_start_time()
    {
        using var self = Process.GetCurrentProcess();
        Assert.Equal(self.StartTime.ToUniversalTime().ToFileTimeUtc(), OwnedProcesses.CreationOf(self.Id));
        Assert.Equal(0, OwnedProcesses.CreationOf(-1));
    }

    [Fact]
    public void A_record_file_written_for_this_process_selects_it_and_nothing_else()
    {
        string file = TestTemp.NewFilePath("launch-record", ".tsv");
        try
        {
            using var self = Process.GetCurrentProcess();
            Assert.True(OwnedProcesses.Append(file, self.Id, OwnedProcesses.CreationOfHandle(self.Handle), "test"));
            Assert.True(OwnedProcesses.Append(file, self.Id + 4, 1, "a record whose creation time no live process has"));
            Assert.Equal(new[] { self.Id }, OwnedProcesses.Owned(file));
            Assert.Empty(OwnedProcesses.Owned(file + ".missing"));
        }
        finally { TestTemp.Delete(file); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateJobObjectW(IntPtr attributes, IntPtr name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JobLimits info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] private struct JobLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6; public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [Fact]
    public void Only_members_of_the_scripts_job_are_recorded_from_it()
    {
        // a job like the one tools\job-guard.ps1 joins, holding one process this test started; the test's own process is not in it
        IntPtr job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, job);
        var limits = new JobLimits { LimitFlags = 0x2000 };   // KILL_ON_JOB_CLOSE: the member ends with the job
        Assert.True(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<JobLimits>()));
        string file = TestTemp.NewFilePath("launch-record", ".tsv");
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "PING.EXE"), "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var member = Process.Start(psi)!;
        try
        {
            Assert.True(AssignProcessToJobObject(job, member.Handle));
            using var self = Process.GetCurrentProcess();
            Assert.Equal(1, OwnedProcesses.RecordJobMembers(file, job, new[] { self.Id, member.Id }, "test"));
            Assert.Equal(new[] { member.Id }, OwnedProcesses.Owned(file));
            Assert.Equal(0, OwnedProcesses.RecordJobMembers(file, job, new[] { member.Id }, "test"));   // recorded once
            Assert.Equal(0, OwnedProcesses.RecordJobMembers(file, IntPtr.Zero, new[] { self.Id }, "test"));   // no job: nothing
        }
        finally
        {
            try { member.Kill(); } catch (InvalidOperationException) { }
            CloseHandle(job);
            TestTemp.Delete(file);
        }
    }

    private static string Tools =>Path.Combine(RepoRoot(), "tools");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Viewer.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public void The_test_window_code_selects_no_window_through_the_parent_chain()
    {
        var godot = File.ReadAllText(Path.Combine(Tools, "godot.ps1"));
        Assert.DoesNotContain("[NvZOrder]::Tree(", godot);
        Assert.DoesNotContain("public static int[] Tree(", godot);
        Assert.Contains("[NvTools.OwnedProcesses]::", godot);
        var driver = File.ReadAllText(Path.Combine(Tools, "live-driver.ps1"));
        Assert.DoesNotContain("ParentProcessId", driver);
        // the live checks that move, resize, restore or bring forward the viewer's window take it from the launch record, not by name
        Assert.DoesNotContain("Get-Process -Name \"Reverie", File.ReadAllText(Path.Combine(Tools, "ui-size-live.ps1")));
        var look = File.ReadAllText(Path.Combine(Tools, "build-look-live.ps1"));
        Assert.DoesNotContain("$_.Name -eq \"Reverie.exe\" -and $_.CommandLine -match \"--automation\" })\nif ($vp", look.Replace("\r\n", "\n"));
        Assert.Contains("[NvTools.OwnedProcesses]::Owned($script:launchRecord)", look);
    }

    [Fact]
    public void Crash_watch_records_every_process_the_debugger_reports_started()
    {
        var watch = File.ReadAllText(Path.Combine(Tools, "crash-watch.ps1"));
        Assert.Contains("NV_LAUNCH_RECORD", watch);
        Assert.Contains("[NvTools.OwnedProcesses].GetMethod(\"RecordCreated\")", watch);
        Assert.Contains("if (created != null) created(pid, hProcess);", watch);
    }
}
