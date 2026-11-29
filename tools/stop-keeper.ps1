# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# stop-keeper.ps1 - what finishes a run script's logins when the script ends without finishing them itself: stopped part way
# (its one process ended: Stop-Process, taskkill without /T, a closed terminal), crashed, or ended by an error. A stopped
# process runs no code of its own, so this small process does it for it. Without it the viewers are ended while logged in, a
# server goes on counting their accounts as online and refuses their next login, and a stock server the run started is ended
# without a shutdown, still holding whatever its control script holds for it.
#
# Started by Start-StopKeeper (job-guard.ps1), never by hand. It is not part of the script's job (it must outlive the script),
# and it holds a handle of that job, so what the script started goes on running while this logs the viewers out. When the script
# has ended it reads the script's state file. A run that finished its own logouts ("done") needs nothing. Otherwise: each viewer
# whose automation token file is under a listed folder is told to log out and quit, then a server the run started is stopped
# through its own stop script (a clean shutdown). It then ends, which closes the job and ends anything still left.
# While it lives it owns one named mutex per account, so the next run for an account waits for this clean-up before it logs in.
# It logs to stop-keeper.log beside the state file; tokens are never written.
# =====================================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ScriptProcessId,
    [Parameter(Mandatory)][string]$State,
    [Parameter(Mandatory)][string]$JobName,
    [Parameter(Mandatory)][string]$Accounts   # separated by |
)
$ErrorActionPreference = "Stop"
$log = Join-Path (Split-Path -Parent $State) "stop-keeper.log"
function Say([string]$line) { Add-Content -LiteralPath $log -Value ("{0} {1}" -f (Get-Date).ToUniversalTime().ToString("HH:mm:ss.fff"), $line) -Encoding utf8 }

try {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class NvStopKeeperNative
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr OpenJobObjectW(uint access, bool inherit, string name);
}
"@
    $script:job = [NvStopKeeperNative]::OpenJobObjectW(0x0004, $false, $JobName)   # JOB_OBJECT_QUERY: holding any handle keeps the job open
    if ($script:job -eq [IntPtr]::Zero) { throw "the script's job cannot be opened" }
    $run = [System.Diagnostics.Process]::GetProcessById($ScriptProcessId)
    $null = $run.Handle
    $owned = @(foreach ($a in $Accounts.Split('|')) {
        $m = New-Object System.Threading.Mutex($false, "Local\nv-stop-keeper-$a")
        try { if (-not $m.WaitOne(240000)) { throw "the account $a is held by another run's clean-up" } } catch [System.Threading.AbandonedMutexException] { }
        $m
    })
    Set-Content -LiteralPath "$State.ready" -Value "$PID" -Encoding ascii
} catch {
    Say "not started: $($_.Exception.Message)"
    exit 1
}

function Send-Viewer([int]$port, [string]$token, [string]$command, [string]$body) {
    $tcp = New-Object System.Net.Sockets.TcpClient
    try {
        $tcp.ReceiveTimeout = 30000; $tcp.SendTimeout = 10000
        $tcp.Connect([System.Net.IPAddress]::Loopback, $port)
        $s = $tcp.GetStream()
        $b = [System.Text.Encoding]::UTF8.GetBytes($body)
        $h = "POST /v1/$command HTTP/1.1`r`nHost: 127.0.0.1:$port`r`nAuthorization: Bearer $token`r`nContent-Type: application/json`r`nContent-Length: $($b.Length)`r`n`r`n"
        $hb = [System.Text.Encoding]::ASCII.GetBytes($h)
        $s.Write($hb, 0, $hb.Length); $s.Write($b, 0, $b.Length)
        $all = (New-Object System.IO.StreamReader($s)).ReadToEnd()
        return [int]($all.Split(' ')[1])
    } finally { $tcp.Close() }
}
function Test-Port([int]$port) {
    $tcp = New-Object System.Net.Sockets.TcpClient
    try { $tcp.Connect([System.Net.IPAddress]::Loopback, $port); return $true } catch { return $false } finally { $tcp.Close() }
}

try {
    $run.WaitForExit()
    $s = Get-Content -Raw -LiteralPath $State | ConvertFrom-Json
    if ($s.done) { exit 0 }
    Say "the run script ended without finishing: logging out what it started"
    $ports = @()
    foreach ($folder in @($s.viewers)) {
        if (-not $folder) { continue }
        foreach ($f in @(Get-ChildItem -LiteralPath (Join-Path $folder "ReverieViewer\Automation") -Filter "automation-*.json" -ErrorAction SilentlyContinue)) {
            try {
                $j = Get-Content -Raw -LiteralPath $f.FullName | ConvertFrom-Json
                $port = [int]$j.port
                Say "viewer on port ${port}: logout answered $(Send-Viewer $port ([string]$j.token) 'session' '{"action":"logout"}')"
                try { Say "viewer on port ${port}: quit answered $(Send-Viewer $port ([string]$j.token) 'quit' '{}')" } catch { Say "viewer on port ${port}: quit: no answer" }
                $ports += $port
            } catch { Say "a viewer under $folder did not answer (it may have ended already)" }
        }
    }
    # a viewer that was asked to quit is given its time to close, which is when its automation port stops answering
    $until = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $until -and @($ports | Where-Object { Test-Port $_ }).Count -gt 0) { Start-Sleep -Milliseconds 250 }
    $stopServer = [bool]$s.server
    if ($stopServer -and $s.server.startPid) {
        # the run ended while the server's start was still going: it is waited for, and a start that was refused (exit 1) means the
        # server is someone else's and is left alone
        $start = Get-Process -Id ([int]$s.server.startPid) -ErrorAction SilentlyContinue
        if ($start) {
            $null = $start.Handle
            if (-not $start.WaitForExit(400000)) { Say "the server's start is still going after 400 s" }
            elseif ($start.ExitCode -eq 1) { Say "the server's start was refused: the server is not this run's, left alone"; $stopServer = $false }
            else { Say "the server's start ended with exit $($start.ExitCode)" }
        }
    }
    if ($stopServer) {
        $out = & powershell -NoProfile -ExecutionPolicy Bypass -File $s.server.script -Action stop -Control $s.server.control -Lane $s.server.lane -LogFolder (Split-Path -Parent $State) 2>&1
        $code = $LASTEXITCODE
        foreach ($line in @($out)) { Say "server stop: $line" }
        Say "server stop exit $code"
    }
    Say "clean-up finished"
} catch {
    Say "clean-up failed: $($_.Exception.Message)"
    exit 1
} finally {
    foreach ($m in $owned) { try { $m.ReleaseMutex() } catch { } }
}
