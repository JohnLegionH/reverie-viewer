// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

// Which processes, and so which windows, a test script may act on. The same file is compiled by tools\godot.ps1,
// tools\live-driver.ps1 and tools\owned-windows.ps1 (Windows PowerShell 5.1 builds it with Add-Type, so it sticks to C# 5)
// and linked into the unit tests (core\Viewer.Core.Tests\OwnedProcessesTests.cs).
//
// The rule: a script moves, hides, restyles or stops only a process its own launch started, and it knows which those are only
// from a launch record written when each was started: the process id and the process's creation time. A record counts while a
// live process has that id and that creation time; otherwise (the process has ended and its id may belong to another program
// now, or its creation time cannot be read) it selects nothing.
//
// The parent process id is never used to decide. Windows keeps a parent's id in each child's process record after the parent has
// ended and later gives that id to new processes, so a walk down "processes whose parent id is X" from a test run's process can
// reach programs a person started hours earlier (a browser, a desktop shell and every program it started). Names, titles and
// window classes are not used either: another copy of the same program, started by a person, has the same ones.
//
// The record is a text file named by the environment variable NV_LAUNCH_RECORD, which every process of a launch inherits. One
// line per process: id, a tab, the creation time as a Windows file time (UTC, 100 ns units), a tab, who recorded it. Writers:
// tools\godot.ps1 for the process it starts, tools\crash-watch.ps1 for every process the debugging API reports created under it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace NvTools
{
    /// <summary>One process a launch started: its id and its creation time (Windows file time, UTC).</summary>
    public struct LaunchRecord
    {
        public int Pid;
        public long CreationFileTimeUtc;
        public LaunchRecord(int pid, long creationFileTimeUtc) { Pid = pid; CreationFileTimeUtc = creationFileTimeUtc; }
    }

    /// <summary>A top-level window and the id of the process that owns it.</summary>
    public struct WindowEntry
    {
        public IntPtr Handle;
        public int Pid;
        public WindowEntry(IntPtr handle, int pid) { Handle = handle; Pid = pid; }
    }

    public static class OwnedProcesses
    {
        /// <summary>The environment variable that names a launch's record file.</summary>
        public const string RecordVariable = "NV_LAUNCH_RECORD";

        public static string FormatLine(int pid, long creationFileTimeUtc, string note)
        {
            return pid.ToString(CultureInfo.InvariantCulture) + "\t" + creationFileTimeUtc.ToString(CultureInfo.InvariantCulture) + "\t" + (note ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        /// <summary>The records in <paramref name="lines"/>; a line that is not a whole record (a positive id and a positive creation time) is skipped.</summary>
        public static List<LaunchRecord> ParseLines(IEnumerable<string> lines)
        {
            var records = new List<LaunchRecord>();
            foreach (string line in lines)
            {
                if (string.IsNullOrEmpty(line)) continue;
                string[] f = line.Split('\t');
                if (f.Length < 2) continue;
                int pid; long created;
                if (!int.TryParse(f[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out pid) || pid <= 0) continue;
                if (!long.TryParse(f[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out created) || created <= 0) continue;
                records.Add(new LaunchRecord(pid, created));
            }
            return records;
        }

        /// <summary>The ids of the recorded processes that are alive now with the recorded creation time; <paramref name="creationOf"/>
        /// gives a live process's creation time, 0 when there is no such process or it cannot be read (then the record selects nothing).</summary>
        public static int[] Select(IEnumerable<LaunchRecord> records, Func<int, long> creationOf)
        {
            var ids = new List<int>();
            foreach (LaunchRecord r in records)
            {
                if (ids.Contains(r.Pid)) continue;
                long now;
                try { now = creationOf(r.Pid); } catch { now = 0; }
                if (now != 0 && now == r.CreationFileTimeUtc) ids.Add(r.Pid);
            }
            return ids.ToArray();
        }

        /// <summary>The windows in <paramref name="windows"/> owned by one of the <paramref name="owned"/> processes, in the order given.</summary>
        public static IntPtr[] SelectWindows(IEnumerable<WindowEntry> windows, int[] owned)
        {
            var set = new HashSet<int>(owned ?? new int[0]);
            var found = new List<IntPtr>();
            foreach (WindowEntry w in windows) if (set.Contains(w.Pid)) found.Add(w.Handle);
            return found.ToArray();
        }

        [StructLayout(LayoutKind.Sequential)] private struct FileTime { public uint Low, High; }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(IntPtr h, out FileTime created, out FileTime exited, out FileTime kernel, out FileTime user);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        private const uint ProcessQueryLimitedInformation = 0x1000, StillActive = 259;

        /// <summary>The creation time (Windows file time, UTC) of the live process <paramref name="pid"/>; 0 when there is none or it cannot be read.</summary>
        public static long CreationOf(int pid)
        {
            if (pid <= 0) return 0;
            IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (h == IntPtr.Zero) return 0;
            try
            {
                uint code;
                if (!GetExitCodeProcess(h, out code) || code != StillActive) return 0;
                FileTime c, e, k, u;
                if (!GetProcessTimes(h, out c, out e, out k, out u)) return 0;
                return ((long)c.High << 32) | c.Low;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>The creation time of a process through a handle the caller already holds (the debugging API gives one); 0 when it cannot be read.</summary>
        public static long CreationOfHandle(IntPtr process)
        {
            FileTime c, e, k, u;
            if (process == IntPtr.Zero || !GetProcessTimes(process, out c, out e, out k, out u)) return 0;
            return ((long)c.High << 32) | c.Low;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr h, uint code);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint milliseconds);
        private const uint ProcessTerminate = 0x0001, Synchronize = 0x00100000;
        private const int ErrorInvalidParameter = 87;   // OpenProcess: no process has that id

        /// <summary>True only when it is certain that no process is running under <paramref name="pid"/>.</summary>
        private static bool Ended(int pid)
        {
            IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (h == IntPtr.Zero) return Marshal.GetLastWin32Error() == ErrorInvalidParameter;
            try { uint code; return GetExitCodeProcess(h, out code) && code != StillActive; }
            finally { CloseHandle(h); }
        }

        /// <summary>The records of the processes that stopping the launch rooted at <paramref name="rootPid"/> may end, newest first:
        /// those alive now with their recorded creation time and created no earlier than the root (a record can also hold processes
        /// an earlier launch of the same script left running), never <paramref name="exceptPid"/> (the caller). Nothing when the
        /// record does not name the root, or the process now under the root's id is not, or cannot be shown to be, the recorded one.</summary>
        public static List<LaunchRecord> StopTargets(string file, int rootPid, int exceptPid)
        {
            var targets = new List<LaunchRecord>();
            List<LaunchRecord> records = Read(file);
            long rootCreated = 0;
            foreach (LaunchRecord r in records)
                if (r.Pid == rootPid && (rootCreated == 0 || r.CreationFileTimeUtc < rootCreated)) rootCreated = r.CreationFileTimeUtc;
            if (rootCreated == 0) return targets;
            long now = CreationOf(rootPid);
            if (now != 0 ? now != rootCreated : !Ended(rootPid)) return targets;
            var seen = new HashSet<int>();
            foreach (LaunchRecord r in records)
                if (r.Pid != exceptPid && r.CreationFileTimeUtc >= rootCreated && CreationOf(r.Pid) == r.CreationFileTimeUtc && seen.Add(r.Pid)) targets.Add(r);
            targets.Sort(delegate (LaunchRecord a, LaunchRecord b) { return b.CreationFileTimeUtc.CompareTo(a.CreationFileTimeUtc); });
            return targets;
        }

        /// <summary>Ends the one process <paramref name="record"/> describes: its creation time is read and it is ended through the same
        /// open handle, so the id cannot pass to another process in between. False (nothing ended) when that cannot be done.</summary>
        private static bool Stop(LaunchRecord record)
        {
            IntPtr h = OpenProcess(ProcessTerminate | ProcessQueryLimitedInformation | Synchronize, false, record.Pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                uint code;
                if (!GetExitCodeProcess(h, out code) || code != StillActive) return false;
                if (CreationOfHandle(h) != record.CreationFileTimeUtc) return false;
                if (!TerminateProcess(h, 1)) return false;
                WaitForSingleObject(h, 5000);
                return true;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>Ends the processes <see cref="StopTargets"/> selects and returns their ids.</summary>
        public static int[] StopLaunch(string file, int rootPid, int exceptPid)
        {
            var stopped = new List<int>();
            foreach (LaunchRecord r in StopTargets(file, rootPid, exceptPid)) if (Stop(r)) stopped.Add(r.Pid);
            return stopped.ToArray();
        }

        /// <summary>Adds one record to <paramref name="file"/> (several processes may write at once: retried while the file is busy). False when it could not be written.</summary>
        public static bool Append(string file, int pid, long creationFileTimeUtc, string note)
        {
            if (string.IsNullOrEmpty(file) || pid <= 0 || creationFileTimeUtc <= 0) return false;
            byte[] line = Encoding.UTF8.GetBytes(FormatLine(pid, creationFileTimeUtc, note) + "\r\n");
            for (int attempt = 0; attempt < 50; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read)) fs.Write(line, 0, line.Length);
                    return true;
                }
                catch (IOException) { Thread.Sleep(20); }
                catch (Exception) { return false; }   // a path that cannot be a file, no access: nothing recorded
            }
            return false;
        }

        /// <summary>Records a process the debugging API reported created under tools\crash-watch.ps1 (its id and the process handle the
        /// event carries) in the launch record named by NV_LAUNCH_RECORD; nothing when that is not set.</summary>
        public static void RecordCreated(int pid, IntPtr process)
        {
            string file = Environment.GetEnvironmentVariable(RecordVariable);
            if (!string.IsNullOrEmpty(file)) Append(file, pid, CreationOfHandle(process), "crash-watch");
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
        private static readonly HashSet<string> s_written = new HashSet<string>();

        /// <summary>Records each of <paramref name="ids"/> that the kernel confirms is a member of <paramref name="job"/> (the job a script's
        /// own process joined, tools\job-guard.ps1, which every process it starts afterwards belongs to): the check and the creation time are
        /// read through one open handle, so the id cannot pass to another process in between. A process not in the job, or one that cannot
        /// be opened, is not recorded. Returns how many new records were written.</summary>
        public static int RecordJobMembers(string file, IntPtr job, int[] ids, string note)
        {
            if (string.IsNullOrEmpty(file) || job == IntPtr.Zero || ids == null) return 0;
            int written = 0;
            foreach (int id in ids)
            {
                if (id <= 0) continue;
                IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, id);
                if (h == IntPtr.Zero) continue;
                try
                {
                    bool member;
                    if (!IsProcessInJob(h, job, out member) || !member) continue;
                    long created = CreationOfHandle(h);
                    if (created <= 0) continue;
                    string key = file + "|" + id + "|" + created;
                    lock (s_written) { if (s_written.Contains(key)) continue; }
                    if (Append(file, id, created, note)) { lock (s_written) s_written.Add(key); written++; }
                }
                finally { CloseHandle(h); }
            }
            return written;
        }

        /// <summary>The records in <paramref name="file"/>; none when the file is missing or cannot be read.</summary>
        public static List<LaunchRecord> Read(string file)
        {
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) return new List<LaunchRecord>();
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(fs, Encoding.UTF8))
                    return ParseLines(reader.ReadToEnd().Split('\n'));
            }
            catch (Exception) { return new List<LaunchRecord>(); }   // unreadable: nothing is selected
        }

        /// <summary>The ids of the processes recorded in <paramref name="file"/> that are alive now with their recorded creation time.</summary>
        public static int[] Owned(string file) { return Select(Read(file), CreationOf); }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        /// <summary>Every top-level window on the desktop with its owning process id (read only).</summary>
        public static List<WindowEntry> AllWindows()
        {
            var all = new List<WindowEntry>();
            EnumWindows(delegate (IntPtr h, IntPtr l) { uint pid; GetWindowThreadProcessId(h, out pid); all.Add(new WindowEntry(h, (int)pid)); return true; }, IntPtr.Zero);
            return all;
        }

        /// <summary>The top-level windows of the <paramref name="owned"/> processes, visible or not.</summary>
        public static IntPtr[] WindowsOf(int[] owned) { return SelectWindows(AllWindows(), owned); }
    }
}
