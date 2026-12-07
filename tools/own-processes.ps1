# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# own-processes.ps1 - the one place the scripts in this folder force-stop what they launched (dot-sourced).
#
# Several people use one machine, so a script stops only processes named in the launch record of something it started
# (tools\OwnedProcesses.cs): a process id with its creation time, written from the launcher's own handle and then by
# the launcher and crash-watch.ps1 for what the launch starts. Never by parent id (Windows reuses ids, so a walk down parent
# ids can reach programs a person started), never by image name. A process that cannot be verified is not stopped.
# Every id asked to stop is appended to the file named by NV_STOPPED_PIDS_FILE (when set), one line: time, id, what happened.
# =====================================================================================

if (-not ("NvTools.OwnedProcesses" -as [type])) {
    try { Add-Type -Path (Join-Path $PSScriptRoot "OwnedProcesses.cs") -ErrorAction Stop }
    catch { [Console]::Out.WriteLine("own-processes: launch record not available ($($_.Exception.Message)); nothing will be force-stopped") }
}
# root process id -> its launch record
if (-not (Test-Path -LiteralPath variable:global:NvLaunchRecords)) { $global:NvLaunchRecords = @{} }

# Records a process this script has just started (a Process object, so the id and creation time come from its own handle) in $Record.
function Add-OwnedProcess($Process, [string]$Record) {
    try {
        if (-not [NvTools.OwnedProcesses]::Append($Record, $Process.Id, [NvTools.OwnedProcesses]::CreationOfHandle($Process.Handle), "launcher")) { return $false }
    } catch { return $false }
    $global:NvLaunchRecords[[int]$Process.Id] = $Record
    return $true
}

# Runs $NvStart (which starts one process and returns it) with a launch record of its own in $NvRecordDir: what it starts
# inherits the record's name. The variables have a prefix because $NvStart reads the caller's.
function Start-OwnedProcess([string]$NvRecordDir, [scriptblock]$NvStart) {
    New-Item -ItemType Directory -Force -Path $NvRecordDir | Out-Null
    # a full file-system path: .NET and the processes of the launch do not share PowerShell's location or drives
    $nvRecord = Join-Path (Resolve-Path -LiteralPath $NvRecordDir).ProviderPath ("launch-record-{0}.tsv" -f [guid]::NewGuid().ToString("N").Substring(0, 12))
    $nvOld = $env:NV_LAUNCH_RECORD; $env:NV_LAUNCH_RECORD = $nvRecord
    try { $nvProc = & $NvStart } finally { $env:NV_LAUNCH_RECORD = $nvOld }
    if ($nvProc -and -not (Add-OwnedProcess $nvProc $nvRecord)) { [Console]::Out.WriteLine("own-processes: pid $($nvProc.Id) could not be recorded; it will not be force-stopped") }
    return $nvProc
}

# Ends the recorded processes of the launch rooted at $id and returns their ids; nothing when the root cannot be verified.
function Stop-OwnedLaunch([int]$id, [string]$Record) {
    if ($id -le 0) { return }
    if (-not $Record) { $Record = $global:NvLaunchRecords[$id] }
    $stopped = @()
    if ($Record -and ("NvTools.OwnedProcesses" -as [type])) {
        try { $stopped = @([NvTools.OwnedProcesses]::StopLaunch($Record, $id, $PID)) } catch { $stopped = @() }
    }
    if ($stopped.Count -eq 0 -and (Get-Process -Id $id -ErrorAction SilentlyContinue)) {
        [Console]::Out.WriteLine("own-processes: nothing stopped for pid ${id}: no launch record verifies it")
    }
    return $stopped
}

# As Stop-OwnedLaunch; $true when the root itself was stopped.
function Stop-OwnedTree([int]$id, [string]$Record) {
    if ($id -le 0) { return $false }
    $running = $null -ne (Get-Process -Id $id -ErrorAction SilentlyContinue)
    $stopped = @(Stop-OwnedLaunch $id $Record)
    $rootStopped = $stopped -contains $id
    if ($env:NV_STOPPED_PIDS_FILE) {
        $what = if ($rootStopped) { "stopped" } elseif ($running) { "not verified, not stopped" } else { "already ended" }
        Add-Content -LiteralPath $env:NV_STOPPED_PIDS_FILE -Value ("{0:o} {1} {2}" -f (Get-Date).ToUniversalTime(), $id, $what) -ErrorAction SilentlyContinue
    }
    return $rootStopped
}
