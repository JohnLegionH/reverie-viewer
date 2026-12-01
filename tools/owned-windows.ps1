# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# owned-windows.ps1 - lists, and only lists, the windows a test script would act on for one launch.
#
# A script moves, hides, restyles or stops only processes its own launch recorded as it started them (tools\OwnedProcesses.cs:
# process id and creation time in the launch record named by NV_LAUNCH_RECORD). This prints which processes of -LaunchRecord are
# alive now with their recorded creation time, and the top-level windows each owns, and how many other windows are on the desktop
# that the selection leaves alone. Nothing is moved, shown, hidden or changed; no window title of another program is printed.
#
# -OldRuleRoot <id>: also prints, for comparison, which processes the earlier rule (every process whose recorded parent id leads
# back to <id>) would have taken for a run whose process had that id. Read only.
#
# Usage: powershell -NoProfile -File owned-windows.ps1 -LaunchRecord <file> [-OldRuleRoot <id>]
# =====================================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$LaunchRecord,
    [int]$OldRuleRoot = 0
)
$ErrorActionPreference = "Stop"
if (-not ("NvTools.OwnedProcesses" -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot "OwnedProcesses.cs") }
Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class NvListWin
{
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder t, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder t, int n);
}
"@

$records = [NvTools.OwnedProcesses]::Read($LaunchRecord)
"launch record: $LaunchRecord ($($records.Count) records)"
foreach ($r in $records) {
    $now = [NvTools.OwnedProcesses]::CreationOf($r.Pid)
    $state = if ($now -eq 0) { "not running" } elseif ($now -eq $r.CreationFileTimeUtc) { "running, same creation time" } else { "id now belongs to another process" }
    "  record pid=$($r.Pid) created=$([DateTime]::FromFileTimeUtc($r.CreationFileTimeUtc).ToLocalTime().ToString('HH:mm:ss.fff')): $state"
}
$owned = [int[]]@([NvTools.OwnedProcesses]::Owned($LaunchRecord))
$all = [NvTools.OwnedProcesses]::AllWindows()
$selected = [NvTools.OwnedProcesses]::SelectWindows($all, $owned)
"selected processes: $(if ($owned.Count) { ($owned | ForEach-Object { $p = Get-Process -Id $_ -ErrorAction SilentlyContinue; "$_ ($(if ($p) { $p.ProcessName } else { '?' }))" }) -join ', ' } else { 'none' })"
"selected windows: $($selected.Count)"
foreach ($h in $selected) {
    $pid0 = ($all | Where-Object { $_.Handle -eq $h } | Select-Object -First 1).Pid
    $t = New-Object System.Text.StringBuilder 256; [void][NvListWin]::GetWindowText($h, $t, 256)
    $c = New-Object System.Text.StringBuilder 256; [void][NvListWin]::GetClassName($h, $c, 256)
    "  window=0x{0:X} pid={1} visible={2} class={3} title={4}" -f [int64]$h, $pid0, [NvListWin]::IsWindowVisible($h), $c, $t
}
$others = @($all | Where-Object { $owned -notcontains $_.Pid })
$otherVisible = @($others | Where-Object { [NvListWin]::IsWindowVisible($_.Handle) })
$otherPids = @($otherVisible | ForEach-Object { $_.Pid } | Sort-Object -Unique)
"windows on the desktop not selected: $($others.Count) ($($otherVisible.Count) visible, owned by $($otherPids.Count) other processes)"
"visible windows not selected, by program: " + ((@($otherPids | ForEach-Object { $p = Get-Process -Id $_ -ErrorAction SilentlyContinue; if ($p) { $p.ProcessName } else { "?" } }) | Group-Object | Sort-Object Name | ForEach-Object { "$($_.Name) x$($_.Count)" }) -join ", ")

if ($OldRuleRoot -gt 0) {
    $procs = @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name, CreationDate)
    $ids = New-Object System.Collections.Generic.List[int]; $ids.Add($OldRuleRoot)
    for ($i = 0; $i -lt $ids.Count; $i++) { foreach ($c in $procs) { if ([int]$c.ParentProcessId -eq $ids[$i] -and [int]$c.ProcessId -ne $ids[$i] -and -not $ids.Contains([int]$c.ProcessId)) { $ids.Add([int]$c.ProcessId) } } }
    $oldWindows = @($all | Where-Object { $ids.Contains($_.Pid) -and [NvListWin]::IsWindowVisible($_.Handle) })
    "earlier rule (parent ids) for a run process with id ${OldRuleRoot}: $($ids.Count - 1) processes besides it, $($oldWindows.Count) visible windows, by program: " + ((@($procs | Where-Object { $ids.Contains([int]$_.ProcessId) -and [int]$_.ProcessId -ne $OldRuleRoot } | ForEach-Object { $_.Name }) | Group-Object | Sort-Object Name | ForEach-Object { "$($_.Name) x$($_.Count)" }) -join ", ")
}
