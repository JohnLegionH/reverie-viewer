# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# run-cleanup.ps1 - what a run that logs accounts in does BEFORE it starts: it finishes what a dead earlier run of the same
# kind left. A run that is stopped part way runs no more code, and no helper stays behind to do it for it: no program outlives
# the run it serves. The job guard (job-guard.ps1) ends the run's process tree; what remains is cleaned up here, at the next start.
#
# Each run keeps a record (one JSON file) in NV_RUN_RECORDS (default: nv-run-records in the temp folder; runs that are to clean up
# after each other must see the same folder). It names the run's own process, the claim wrappers around it, the claims it runs
# under, its sandbox and, when it starts a server, how to stop that server. A run that finished cleanly marks its record done.
# For each record of the same kind that is not done and whose run is no longer running:
#   1 processes  whatever the dead run started and is still running is ended: processes under its process id, and processes
#                whose command line names its sandbox folder (a fresh folder per run, so no other run's).
#   2 server     only a server that run started: if it is still up and the run's claim on it is still held, so it is that run's,
#                it is stopped through its own stop script (a clean shutdown, never a kill).
#   3 online     with that server down and its user database named (NV_STOCK_USER_DB: the SQLite file of a stand-alone TEST
#                server), the "online" marks made by logins since the dead run started are cleared; left set, the server refuses
#                the account's next login. Only a SQLite file is ever opened: no database server, so no running grid's database.
#   4 claims     only when every claim wrapper recorded for that run is gone too (a live wrapper releases its own claim): the
#                claims the record names (its avatar claims by account, the claim it is directly under, and the claim on its server,
#                found by the resource name in NV_STOCK_SERVER_CLAIM) are released through the lane lock's own release (lane-lock.sh beside NV_CLAIM_WRAPPER,
#                or NV_LANE_LOCK). The claim this run itself is under is never released.
# A live check or live driver logs in to a region that is already running, whose online marks are in a grid's database: after a
# dead one, the clean-up waits (NV_RUN_SETTLE_SECONDS, default 90) for the region to time the dead viewer out.
# A run whose own claim must be free before it can be claimed again (every process of the earlier run ended at once, as at a
# restart of the computer) is cleaned up before the new claim is asked for:
#   powershell -NoProfile -ExecutionPolicy Bypass -File <repo>\tools\run-cleanup.ps1 -CleanKind live-check|live-driver|stock-smoke
# The stock smoke does this itself, before it runs itself under its claims.
# =====================================================================================
param([string]$CleanKind = "")

if (-not ([System.Management.Automation.PSTypeName]'NvRunSql').Type) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class NvRunSql
{
    [DllImport("winsqlite3.dll")] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_changes(IntPtr db);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);

    /// <summary>Runs the statement on an existing SQLite file; the number of rows it changed.</summary>
    public static int Run(string file, string sql)
    {
        IntPtr db;
        int rc = sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out db, 2 /* read and write, never create */, IntPtr.Zero);
        try
        {
            if (rc != 0) throw new InvalidOperationException("the database cannot be opened (SQLite " + rc + ")");
            sqlite3_busy_timeout(db, 10000);
            rc = sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (rc != 0) throw new InvalidOperationException("the statement failed (SQLite " + rc + ")");
            return sqlite3_changes(db);
        }
        finally { sqlite3_close(db); }
    }
}
"@
}
function Invoke-RunSql([string]$Database, [string]$Sql) { return [NvRunSql]::Run($Database, $Sql) }

function Get-RunRecordFolder { if ($env:NV_RUN_RECORDS) { $env:NV_RUN_RECORDS } else { Join-Path ([IO.Path]::GetTempPath()) "nv-run-records" } }

# a process by id and the time it started, so a later process given the same id is never taken for it
function Get-RunProcessStamp([int]$Id) {
    $start = ""
    try { $start = [string](Get-Process -Id $Id -ErrorAction Stop).StartTime.ToUniversalTime().Ticks } catch { }
    @{ pid = $Id; start = $start }
}
function Test-RunProcess($Stamp) {
    if (-not $Stamp -or -not $Stamp.start) { return $false }
    return (Get-RunProcessStamp ([int]$Stamp.pid)).start -eq [string]$Stamp.start
}

function Get-RunLaneLock {
    if ($env:NV_LANE_LOCK) { return $env:NV_LANE_LOCK }
    # the wrapper may be named the way a Unix shell writes a Windows path, with the drive letter as the first folder
    if ($env:NV_CLAIM_WRAPPER) { return (Join-Path (Split-Path -Parent ($env:NV_CLAIM_WRAPPER -replace '^/([A-Za-z])/', '$1:/')) "lane-lock.sh") }
    return $null
}
function Invoke-RunLaneLock([string[]]$Words) {
    $script = Get-RunLaneLock
    if (-not $script -or -not (Test-Path -LiteralPath $script)) { return $null }
    $bash = @((Get-Command bash.exe -ErrorAction SilentlyContinue | ForEach-Object { $_.Source }),
              (Join-Path $env:ProgramFiles "Git\bin\bash.exe")) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
    if (-not $bash) { return $null }
    $unix = $script -replace '\\', '/'
    if ($script -match '^([A-Za-z]):(.*)$') { $unix = "/" + $Matches[1].ToLower() + ($Matches[2] -replace '\\', '/') }
    $before = $ErrorActionPreference; $ErrorActionPreference = "Continue"   # progress goes to the error output
    try { $out = @(& $bash $unix @Words 2>&1 | ForEach-Object { "$_" }) } finally { $ErrorActionPreference = $before }
    return $out
}

# the claims held now that cover a run: its avatar claims, by account name, and the claim it is directly under
function Get-RunClaims([string[]]$Accounts) {
    $tokens = New-Object System.Collections.Generic.List[string]
    foreach ($line in @(Invoke-RunLaneLock @("status"))) {
        if ($line -notmatch '^ACTIVE\s+avatar\s.*\stoken=(\S+)\s.*\sres=(\S+)') { continue }
        $token = $Matches[1]; $names = @($Matches[2].Split(','))
        if (@($Accounts | Where-Object { $names -contains $_.ToLower() }).Count -gt 0) { $tokens.Add($token) }
    }
    if ($env:CLAIM_TOKEN -and -not $tokens.Contains($env:CLAIM_TOKEN)) { $tokens.Add($env:CLAIM_TOKEN) }
    return $tokens.ToArray()
}
# every claim held now, by token
function Get-RunHeldTokens {
    foreach ($line in @(Invoke-RunLaneLock @("status"))) { if ($line -match '^ACTIVE\s.*\stoken=(\S+)') { $Matches[1] } }
}

# the claim wrappers around this process: the shells above it that run claim.sh (or the wrapper NV_CLAIM_WRAPPER names)
function Get-RunWrappers {
    $leaf = if ($env:NV_CLAIM_WRAPPER) { Split-Path -Leaf $env:NV_CLAIM_WRAPPER } else { "claim.sh" }
    $all = @{}; foreach ($p in @(Get-CimInstance Win32_Process)) { $all[[int]$p.ProcessId] = $p }
    $at = $all[[int]$PID]; $seen = @{}
    while ($at -and -not $seen[[int]$at.ProcessId]) {
        $seen[[int]$at.ProcessId] = $true
        if ($at.Name -match '^(ba)?sh\.exe$' -and $at.CommandLine -match ('(^|[\\/])(ba)?sh(\.exe)?"?\s+"?[^\s"]*' + [regex]::Escape($leaf))) { Get-RunProcessStamp ([int]$at.ProcessId) }
        $at = $all[[int]$at.ParentProcessId]
    }
}

function Save-RunRecord($Record) {
    [IO.File]::WriteAllText("$($Record.Path).new", ($Record.State | ConvertTo-Json -Depth 6))
    Move-Item -LiteralPath "$($Record.Path).new" -Destination $Record.Path -Force
}
function New-RunRecord([string]$Kind, [string[]]$Accounts, [string]$Sandbox) {
    $folder = Get-RunRecordFolder
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $record = @{ Path = (Join-Path $folder ("{0}-{1}.json" -f $Kind, [Guid]::NewGuid().ToString("N").Substring(0, 10)))
        State = [pscustomobject]@{ done = $false; started = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds(); owner = (Get-RunProcessStamp $PID)
            wrappers = @(Get-RunWrappers); claims = @(Get-RunClaims $Accounts); sandbox = [IO.Path]::GetFullPath($Sandbox); server = $null } }
    Save-RunRecord $record
    return $record
}
function Complete-RunRecord($Record) {
    if (-not $Record) { return }
    $Record.State.done = $true
    Save-RunRecord $Record
}

# ends what the dead run left running
function Stop-RunLeftovers($State) {
    $all = @(Get-CimInstance Win32_Process)
    # this process and everything above it is never ended
    $mine = @{}; $at = [int]$PID
    while ($at -and -not $mine[$at]) { $mine[$at] = $true; $p = $all | Where-Object { [int]$_.ProcessId -eq $at } | Select-Object -First 1; $at = if ($p) { [int]$p.ParentProcessId } else { 0 } }
    $ownerStart = if ($State.owner.start) { (New-Object DateTime ([long]$State.owner.start), ([DateTimeKind]::Utc)) } else { $null }
    $found = @{}
    if ($ownerStart) {
        # its children: a child that started after it, then theirs. (A child is not older than its parent.)
        $queue = New-Object System.Collections.Generic.Queue[object]; $queue.Enqueue(@([int]$State.owner.pid, $ownerStart))
        while ($queue.Count -gt 0) {
            $parent = $queue.Dequeue()
            foreach ($c in $all) {
                if ([int]$c.ParentProcessId -eq $parent[0] -and $c.CreationDate -and $c.CreationDate.ToUniversalTime() -ge $parent[1] -and -not $found[[int]$c.ProcessId]) {
                    $found[[int]$c.ProcessId] = $c; $queue.Enqueue(@([int]$c.ProcessId, $c.CreationDate.ToUniversalTime()))
                }
            }
        }
    }
    if ($State.sandbox) {
        $needle = ([string]$State.sandbox).TrimEnd('\')
        $pattern = [regex]::Escape($needle) -replace '\\\\', '[\\/]'
        foreach ($c in $all) { if ($c.CommandLine -and $c.CommandLine -match ($pattern + '(?![A-Za-z0-9_.-])')) { $found[[int]$c.ProcessId] = $c } }
    }
    foreach ($id in @($found.Keys)) {
        if ($mine[$id]) { continue }
        Write-Host "run-cleanup: ending $($found[$id].Name) (pid $id), left by the earlier run"
        Stop-Process -Id $id -Force -ErrorAction SilentlyContinue
    }
}

function Invoke-RunServer($Server, [string]$Action, [string]$LogFolder) {
    $before = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    try { & powershell -NoProfile -ExecutionPolicy Bypass -File $Server.script -Action $Action -Control $Server.control -Lane $Server.lane -LogFolder $LogFolder 2>&1 | ForEach-Object { Write-Host "run-cleanup: server ${Action}: $_" }
          return $LASTEXITCODE }
    finally { $ErrorActionPreference = $before }
}

function Invoke-RunCleanup([string]$Kind) {
    $folder = Get-RunRecordFolder
    foreach ($file in @(Get-ChildItem -LiteralPath $folder -Filter "$Kind-*.json" -ErrorAction SilentlyContinue)) {
        $state = Get-Content -Raw -LiteralPath $file.FullName | ConvertFrom-Json
        if ($state.done -or (Test-RunProcess $state.owner)) { continue }
        Write-Host "run-cleanup: an earlier $Kind run ended without finishing ($($file.Name))"
        $complete = $true
        Stop-RunLeftovers $state
        if ($Kind -like "live-*") {
            # A running region goes on counting a viewer that ended without logging out until it times it out, and refuses the
            # account's next login until then. Its marks are in the grid's own database, which is never touched: the next start waits.
            $settle = 90
            if ($env:NV_RUN_SETTLE_SECONDS -match '^\d{1,4}$') { $settle = [int]$env:NV_RUN_SETTLE_SECONDS }
            Write-Host "run-cleanup: waiting $settle s for the region to drop the dead viewer's account"
            Start-Sleep -Seconds $settle
        }
        $wrapperAlive = @(@($state.wrappers) | Where-Object { Test-RunProcess $_ }).Count -gt 0
        $release = New-Object System.Collections.Generic.List[string]
        foreach ($t in @($state.claims)) { if ($t) { $release.Add([string]$t) } }
        if ($state.server) {
            $logs = $folder
            $up = (Invoke-RunServer $state.server "status" $logs) -eq 0
            $serverClaims = @(@($state.server.claims) | Where-Object { $_ })
            if ($up) {
                # up: it is the dead run's only while that run's claim on it is still held
                $held = @(Get-RunHeldTokens)
                $ours = @($serverClaims | Where-Object { $held -contains $_ }).Count -gt 0
                if ($ours) { [void](Invoke-RunServer $state.server "stop" $logs); $up = (Invoke-RunServer $state.server "status" $logs) -eq 0 }
                else { Write-Host "run-cleanup: a server is up that cannot be shown to be the earlier run's: left alone" }
            }
            if (-not $up) {
                if ($state.server.userDb) {
                    try { $n = Invoke-RunSql $state.server.userDb ("UPDATE GridUser SET Online='false' WHERE lower(Online)='true' AND CAST(Login AS INTEGER) >= " + [long]$state.started)
                          Write-Host "run-cleanup: cleared $n online mark(s) on the test server's user database" }
                    catch { Write-Host "run-cleanup: the online marks were not cleared: $($_.Exception.Message)"; $complete = $false }
                } else { Write-Host "run-cleanup: no user database named (NV_STOCK_USER_DB): online marks left as they are" }
                # the claim on the server is the server's, which is down: no wrapper releases it
                foreach ($t in $serverClaims) {
                    if (-not (Get-RunLaneLock)) { $complete = $false; continue }
                    foreach ($line in @(Invoke-RunLaneLock @("release", $t, "run-cleanup: the server the claim was for is down"))) { Write-Host "run-cleanup: $line" }
                }
            }
        }
        if ($wrapperAlive) { Write-Host "run-cleanup: a claim wrapper of that run is still running: its claims are its own to release"; $complete = $false }
        elseif ($release.Count -gt 0) {
            if (-not (Get-RunLaneLock)) { Write-Host "run-cleanup: no lane lock named: claims left as they are"; $complete = $false }
            else {
                foreach ($t in $release) {
                    if ($t -eq $env:CLAIM_TOKEN) { continue }
                    foreach ($line in @(Invoke-RunLaneLock @("release", $t, "run-cleanup: the run that held it has ended"))) { Write-Host "run-cleanup: $line" }
                }
            }
        }
        if ($complete) { $state.done = $true; Save-RunRecord @{ Path = $file.FullName; State = $state } }
    }
}

if ($CleanKind) {
    $ErrorActionPreference = "Stop"
    Invoke-RunCleanup -Kind $CleanKind
}
