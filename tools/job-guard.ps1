# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# job-guard.ps1 - dot-sourced by the entry scripts (test.ps1, s1.ps1, render.ps1, godot.ps1, close-cycles.ps1), by
# claim-guard.ps1 (so by every script that starts a viewer, the live checks among them) and by live-driver.ps1.
#
# Puts the calling script's own process into a Windows job object that ends every process in it when the job's last handle
# closes, and the handle closes when the script's process ends however it ends: a normal exit, a stop of that one process
# (taskkill without /T, Stop-Process, a terminal that closed), a crash. Every process the script starts afterwards (the
# viewer, the editor, dotnet and what it starts, a nested script and its children) belongs to the same job, so stopping a run
# stops its whole process tree, not only the process that was named. Without it, stopping only the top script leaves the
# viewer and its helpers running, still holding the machine's cores, the window and the run's files.
#
# Nothing is installed and no system setting changes: a job object is a per-process kernel object. Jobs nest (Windows 8 and
# later), so a script started inside another job (a nested script, a terminal's own job) still joins its own. A process that
# cannot join (an older Windows, a job that forbids it) logs one line and carries on. The run scripts that end by confirming
# that what they started has ended (Stop-StartedProcesses) cannot confirm it then, or with the join skipped, and on purpose
# do not pass: they say STOP NOT CONFIRMED.
# No script under tools\ takes a claim of its own (StoppedRunTests scans for it): a claim belongs to whoever starts the whole run.
# NV_NO_JOB_GUARD=1 skips the join (the tests use it as the negative control).
# A stop that is not confirmed keeps the run's claim: a claim is released when the script that runs under it ends, so while a
# process the run started is still running the script does not end. It waits for it, saying so, for at most
# NV_STOP_HOLD_SECONDS (default 3600), and then fails.
# =====================================================================================
$script:jobGuardFolder = $PSScriptRoot
if (-not ([System.Management.Automation.PSTypeName]'NvJobGuard').Type) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class NvJobGuard
{
    [StructLayout(LayoutKind.Sequential)] struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] struct IoCounters { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    const uint KILL_ON_JOB_CLOSE = 0x2000;
    const int JobObjectExtendedLimitInformation = 9;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, int size, IntPtr returned);

    /// <summary>The processes in this process's job other than itself; null when it has not joined one or the list cannot be read.</summary>
    public static int[] Others()
    {
        if (s_job == IntPtr.Zero) return null;
        const int JobObjectBasicProcessIdList = 3, Room = 4096;
        int size = 8 + Room * IntPtr.Size;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(s_job, JobObjectBasicProcessIdList, buffer, size, IntPtr.Zero)) return null;
            int count = Marshal.ReadInt32(buffer, 4), self = System.Diagnostics.Process.GetCurrentProcess().Id;
            var ids = new System.Collections.Generic.List<int>();
            for (int i = 0; i < count; i++) { int id = (int)Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size).ToInt64(); if (id != self) ids.Add(id); }
            return ids.ToArray();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    static IntPtr s_job;   // held for the life of the process: the handle closing is what ends the job

    /// <summary>The job's name, by which the stop keeper (stop-keeper.ps1) opens it; null before a join.</summary>
    public static string Name { get; private set; }

    /// <summary>Joins this process to a new kill-on-close job. Returns null when it did, else why not.</summary>
    public static string Join()
    {
        if (s_job != IntPtr.Zero) return null;
        string name = "Local\\nv-run-job-" + System.Guid.NewGuid().ToString("N");
        IntPtr job = CreateJobObjectW(IntPtr.Zero, name);
        if (job == IntPtr.Zero) return "CreateJobObject failed (error " + Marshal.GetLastWin32Error() + ")";
        var limits = new ExtendedLimits();
        limits.Basic.LimitFlags = KILL_ON_JOB_CLOSE;
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf(typeof(ExtendedLimits))))
            return "SetInformationJobObject failed (error " + Marshal.GetLastWin32Error() + ")";
        if (!AssignProcessToJobObject(job, GetCurrentProcess()))
            return "AssignProcessToJobObject failed (error " + Marshal.GetLastWin32Error() + ")";
        s_job = job;
        Name = name;
        return null;
    }
}
"@
}
if ($env:NV_NO_JOB_GUARD -ne "1") {
    $jobGuardProblem = [NvJobGuard]::Join()
    # to the console, not the pipeline: this file is also loaded inside a function, whose result the line would join
    if ($jobGuardProblem) { [Console]::Out.WriteLine("job-guard: this script's process tree is not tied to it ($jobGuardProblem)") }
}

# After a stop that was not confirmed: waits while any of $Survivors (script block: the processes still running) is left, so the
# script, and with it the claim it runs under, does not end under them. Bounded by NV_STOP_HOLD_SECONDS (default 3600).
function Wait-StopSurvivors([scriptblock]$Survivors) {
    $limit = 3600
    if ($env:NV_STOP_HOLD_SECONDS -match '^\d+$') { $limit = [int]$env:NV_STOP_HOLD_SECONDS }
    $until = (Get-Date).AddSeconds($limit); $said = (Get-Date)
    [Console]::Out.WriteLine("job-guard: keeping the claim: this run does not end while they are running (at most $limit s); end them by hand")
    while ((Get-Date) -lt $until) {
        $left = @(& $Survivors)
        if ($left.Count -eq 0) { [Console]::Out.WriteLine("job-guard: they have ended now; the run ends, still failed"); return }
        if (((Get-Date) - $said).TotalSeconds -ge 60) { $said = (Get-Date); [Console]::Out.WriteLine("job-guard: still keeping the claim: " + (($left | ForEach-Object { "$($_.ProcessName)($($_.Id))" }) -join ", ")) }
        Start-Sleep -Milliseconds 500
    }
    [Console]::Out.WriteLine("job-guard: the $limit s are over and they are still running; the run ends, failed")
}

# Waits until every process object in $Processes has ended, ending any that has not; $true when all are gone within $Seconds.
# The objects are taken while the processes run, so a process id used again later is never touched.
function Confirm-ProcessesEnded([object[]]$Processes, [int]$Seconds = 30) {
    $until = (Get-Date).AddSeconds($Seconds)
    do {
        $left = @($Processes | Where-Object { $_ -and -not $_.HasExited })
        if ($left.Count -eq 0) { return $true }
        foreach ($p in $left) { try { $p.Kill() } catch { } }   # it may have ended between the look and the stop
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $until)
    [Console]::Out.WriteLine("job-guard: STOP NOT CONFIRMED: still running: " + (($left | ForEach-Object { "$($_.ProcessName)($($_.Id))" }) -join ", "))
    Wait-StopSurvivors { $left | Where-Object { -not $_.HasExited } }
    return $false
}

# The stop path of a run script: ends every process this script started that still runs (the job's own list, so one whose
# parent has already ended is found too). $true only when none is left, which is before the script ends and so before
# whoever started it can release a claim. Console hosts are left out: each ends with its console's last program.
function Stop-StartedProcesses([int]$Seconds = 30) {
    $until = (Get-Date).AddSeconds($Seconds)
    $stopped = @{}
    do {
        $ids = [NvJobGuard]::Others()
        if ($null -eq $ids) { [Console]::Out.WriteLine("job-guard: STOP NOT CONFIRMED: this script's processes are not tied to it"); return $false }
        $left = @(foreach ($id in $ids) { $p = Get-Process -Id $id -ErrorAction SilentlyContinue; if ($p -and $p.ProcessName -ne "conhost" -and -not $p.HasExited) { $p } })
        if ($left.Count -eq 0) {
            [Console]::Out.WriteLine("job-guard: stop confirmed, nothing this script started is running" + $(if ($stopped.Count) { " (stopped: " + (($stopped.Values | Sort-Object) -join ", ") + ")" } else { "" }))
            return $true
        }
        foreach ($p in $left) { $stopped[$p.Id] = "$($p.ProcessName)($($p.Id))"; try { $p.Kill() } catch { } }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $until)
    [Console]::Out.WriteLine("job-guard: STOP NOT CONFIRMED: still running: " + (($left | ForEach-Object { "$($_.ProcessName)($($_.Id))" }) -join ", "))
    Wait-StopSurvivors { $left | Where-Object { -not $_.HasExited } }
    return $false
}

# The stop keeper (stop-keeper.ps1): a run script that logs accounts in hands them to it, so a run that is stopped part way,
# or ends by an error, still has them logged out (and a server it started shut down cleanly). In order: Wait-StopKeeper before
# anything touches the accounts, Start-StopKeeper before the first login, Add-StopKeeperViewer for each viewer as it is
# started, Set-StopKeeperServer for a server the run starts (called with no argument once the run has stopped it), and
# Complete-StopKeeper once the run has logged everything out itself.
# set once only: a script may load this file again (the live driver does, inside a function) and must not forget its keepers
if (-not (Get-Variable -Name stopKeepers -Scope Script -ErrorAction SilentlyContinue)) {
    $script:stopKeeper = $null     # the keeper the calls below write to
    $script:stopKeepers = @()      # every keeper this script started: each holds its accounts until the script ends
}

# Waits until no earlier run's clean-up is still going for any of the accounts. An account this run's own keeper covers is skipped.
function Wait-StopKeeper([string[]]$Accounts, [int]$Seconds = 300) {
    foreach ($a in @($Accounts | Where-Object { $_ })) {
        if (@($script:stopKeepers | Where-Object { $_.Accounts -contains $a }).Count -gt 0) { continue }
        $m = $null
        if (-not [System.Threading.Mutex]::TryOpenExisting("Local\nv-stop-keeper-$a", [ref]$m)) { continue }
        [Console]::Out.WriteLine("stop-keeper: waiting for the clean-up of an earlier run that used $a")
        try {
            try { if (-not $m.WaitOne($Seconds * 1000)) { throw "stop-keeper: the clean-up of an earlier run that used $a is still going after $Seconds s" } }
            catch [System.Threading.AbandonedMutexException] { }
            $m.ReleaseMutex()
        } finally { $m.Dispose() }
    }
}

function Save-StopKeeperState {
    $path = $script:stopKeeper.Path
    [IO.File]::WriteAllText("$path.new", ($script:stopKeeper.State | ConvertTo-Json -Depth 5))
    Move-Item -LiteralPath "$path.new" -Destination $path -Force
}

# Starts the keeper and returns once it holds this script's job and the accounts. Throws when it does not: no login without it.
function Start-StopKeeper([string]$Folder, [string[]]$Accounts) {
    if (-not [NvJobGuard]::Name) { throw "stop-keeper: this script's processes are not tied to it (job-guard.ps1), so a stop could not log anything out" }
    # a second login of accounts a keeper of this script already holds goes back to that keeper
    $held = @($script:stopKeepers | Where-Object { $k = $_; @($Accounts | Where-Object { $k.Accounts -notcontains $_ }).Count -eq 0 }) | Select-Object -First 1
    if ($held) { $script:stopKeeper = $held; $held.State.done = $false; Save-StopKeeperState; return }
    New-Item -ItemType Directory -Force -Path $Folder | Out-Null
    $path = Join-Path ([IO.Path]::GetFullPath($Folder)) ("stop-keeper-" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".json")
    $script:stopKeeper = @{ Path = $path; Accounts = @($Accounts); State = [ordered]@{ done = $false; viewers = @(); server = $null } }
    Save-StopKeeperState
    $keeper = Join-Path $script:jobGuardFolder "stop-keeper.ps1"
    $line = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$keeper`" -ScriptProcessId $PID -State `"$path`" -JobName `"$([NvJobGuard]::Name)`" -Accounts `"$($Accounts -join '|')`""
    # created through the system's process service, so it is not in this script's job and outlives it; it gets this script's
    # environment and no window
    $environment = [string[]]@(Get-ChildItem Env: | ForEach-Object { "$($_.Name)=$($_.Value)" })
    $startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0; EnvironmentVariables = $environment }
    $made = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $line; ProcessStartupInformation = $startup }
    if ($made.ReturnValue -ne 0) { throw "stop-keeper: not started (Win32_Process.Create answered $($made.ReturnValue))" }
    # whoever runs this script and asks to be told (CLAIM_HOLD_FILES, ';' between files) gets the keeper's process id, so it can
    # hold on to what it holds for this run until the keeper has ended
    foreach ($hold in @("$env:CLAIM_HOLD_FILES".Split(';') | Where-Object { $_ })) {
        for ($try = 1; ; $try++) {   # another program may have the file open for a moment
            try { [IO.File]::AppendAllText($hold, "$($made.ProcessId)`r`n"); break }
            catch { if ($try -ge 50) { throw }; Start-Sleep -Milliseconds 100 }
        }
    }
    $until = (Get-Date).AddSeconds(270)
    while (-not (Test-Path -LiteralPath "$path.ready")) {
        if ((Get-Date) -ge $until -or -not (Get-Process -Id $made.ProcessId -ErrorAction SilentlyContinue)) {
            if (Test-Path -LiteralPath "$path.ready") { break }
            throw "stop-keeper: not ready (see stop-keeper.log in $Folder)"
        }
        Start-Sleep -Milliseconds 100
    }
    $script:stopKeepers += $script:stopKeeper
    [Console]::Out.WriteLine("stop-keeper: running (pid $($made.ProcessId)); a stop of this run logs out what it started")
}

function Add-StopKeeperViewer([string]$LocalAppData) {
    if (-not $script:stopKeeper) { return }
    $full = [IO.Path]::GetFullPath($LocalAppData)
    $script:stopKeeper.State.viewers = @(@($script:stopKeeper.State.viewers | Where-Object { $_ -ne $full }) + @($full))
    Save-StopKeeperState
}

function Set-StopKeeperServer([string]$Script, [string]$Control, [string]$Lane, [int]$StartProcessId = 0, [string]$StartOutput = "") {
    if (-not $script:stopKeeper) { return }
    $script:stopKeeper.State.server = if ($Script) { [ordered]@{ script = $Script; control = $Control; lane = $Lane; startPid = $StartProcessId; startOutput = $StartOutput } } else { $null }
    Save-StopKeeperState
}

function Complete-StopKeeper {
    if (-not $script:stopKeeper) { return }
    $script:stopKeeper.State.done = $true
    Save-StopKeeperState
}
