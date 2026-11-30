# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# run-cleanup.ps1 - the one thing tools\stock-smoke.ps1 tidies before it starts the stock test server: the "online" marks of its
# own two accounts in that server's own user file. A run that was stopped part way leaves them set, and the server then refuses
# the account's next login.
#
# It does this only when both are shown:
#   1 this command runs under the claim on the stock server: CLAIM_TOKEN is a held avatar claim naming -ServerClaim (so nobody
#     else can start that server through its control script while the file is changed);
#   2 the server is down: the control script's status exits 1 and says DOWN. Exit 0 is up; anything else is not clear.
# Otherwise it changes nothing and says why.
#
# It reaches nothing else. The lane lock is only asked for its status and the control script only for the server's status. The
# one thing written is the user file named by -Database, a SQLite file of a stand-alone TEST server (no database server is ever
# opened; SQLite keeps its journal beside the file while it writes, and compiling the binding to it uses the temp folder).
# That the file, the control script and the claim name belong to one server is the settings' to say: nothing here can check it. The accounts' ids are read, read-only, from userprofiles.db beside it; an account is named by its first and last name
# run together, in lower case. It ends no process and gives up no claim: a stopped run's claims are left to the lane lock's own
# expiry, and its processes to the stop path (job-guard.ps1).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File <repo>\tools\run-cleanup.ps1 -Database <user file> -Accounts <a,b>
#     -Control <server control script> -ServerClaim <resource name>
# The lane lock is lane-lock.sh beside NV_CLAIM_WRAPPER, or NV_LANE_LOCK. Exit 0 whether the marks were reset or left.
# =====================================================================================
param([string]$Database, [string]$Accounts, [string]$Control, [string]$ServerClaim)

function Get-UnixPath([string]$p) { $u = $p -replace '\\', '/'; if ($u -match '^([A-Za-z]):(.*)$') { $u = "/" + $Matches[1].ToLower() + $Matches[2] }; return $u }

# runs a bash script and gives back its exit code and its lines, read through a pipe: no file is made
function Invoke-ReadingScript([string]$Script, [string]$Word) {
    $bash = @((Get-Command bash.exe -ErrorAction SilentlyContinue | ForEach-Object { $_.Source }),
              (Join-Path $env:ProgramFiles "Git\bin\bash.exe")) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
    if (-not $bash -or -not $Script -or -not (Test-Path -LiteralPath $Script -PathType Leaf)) { return @{ Exit = -1; Lines = @() } }
    $before = $ErrorActionPreference; $ErrorActionPreference = "Continue"   # progress goes to the error output
    try { $lines = @(& $bash (Get-UnixPath $Script) $Word 2>&1 | ForEach-Object { "$_" }); return @{ Exit = $LASTEXITCODE; Lines = $lines } }
    finally { $ErrorActionPreference = $before }
}

function Test-HoldsServerClaim([string]$Name) {
    if (-not $env:CLAIM_TOKEN -or -not $Name) { return $false }
    $lock = $env:NV_LANE_LOCK
    # the wrapper may be named the way a Unix shell writes a Windows path, with the drive letter as the first folder
    if (-not $lock -and $env:NV_CLAIM_WRAPPER) { $lock = Join-Path (Split-Path -Parent ($env:NV_CLAIM_WRAPPER -replace '^/([A-Za-z])/', '$1:/')) "lane-lock.sh" }
    foreach ($line in (Invoke-ReadingScript $lock "status").Lines) {
        if ($line -match '^ACTIVE\s+avatar\s.*\stoken=(\S+)\s.*\sres=(\S+)' -and $Matches[1] -ceq $env:CLAIM_TOKEN) { return @($Matches[2].Split(',')) -contains $Name }
    }
    return $false
}

# "down", "up" or "unclear"
function Get-ServerState([string]$ControlScript) {
    $r = Invoke-ReadingScript $ControlScript "status"
    if ($r.Exit -eq 0) { return "up" }
    if ($r.Exit -eq 1 -and @($r.Lines | Where-Object { $_ -cmatch '\bDOWN\b' }).Count -gt 0) { return "down" }
    return "unclear"
}

# the number of the accounts' rows that were marked online and are not any more
function Reset-Marks([string]$File, [string[]]$Names) {
    if (-not ([System.Management.Automation.PSTypeName]'NvMarksSql').Type) {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class NvMarksSql
{
    [DllImport("winsqlite3.dll")] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_changes(IntPtr db);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);

    // Runs the statements on an existing file, in one open; the number of rows the last one changed.
    public static int Run(string file, string[] statements)
    {
        IntPtr db;
        // 2: read and write, never make the file. 0x40: a file: address, so the second file can be attached read-only
        int rc = sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out db, 2 | 0x40, IntPtr.Zero);
        try
        {
            if (rc != 0) throw new InvalidOperationException("the user file cannot be opened (SQLite " + rc + ")");
            sqlite3_busy_timeout(db, 10000);
            foreach (string sql in statements)
            {
                rc = sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (rc != 0) throw new InvalidOperationException("the statement failed (SQLite " + rc + ")");
            }
            return sqlite3_changes(db);
        }
        finally { sqlite3_close(db); }
    }
}
"@
    }
    $profiles = ([Uri](Join-Path (Split-Path -Parent $File) "userprofiles.db")).AbsoluteUri.Replace("'", "''")
    $list = (@($Names | ForEach-Object { "'" + $_.ToLower() + "'" }) -join ",")
    return [NvMarksSql]::Run($File, [string[]]@(
        "ATTACH DATABASE '$profiles`?mode=ro' AS accounts",
        "UPDATE main.GridUser SET Online='False' WHERE lower(Online)='true' AND UserID IN (SELECT PrincipalID FROM accounts.UserAccounts WHERE lower(FirstName || LastName) IN ($list))"))
}

function Invoke-MarkReset {
    $names = @($Accounts -split ',' | Where-Object { $_ })
    if (-not $Database -or -not [IO.Path]::IsPathRooted($Database) -or -not (Test-Path -LiteralPath $Database -PathType Leaf)) { return "no user file at the path given: online marks left as they are" }
    if ($names.Count -eq 0 -or @($names | Where-Object { $_ -notmatch '^[A-Za-z0-9_-]{1,64}$' }).Count -gt 0) { return "no plain account names given: online marks left as they are" }
    if (-not (Test-HoldsServerClaim $ServerClaim)) { return "the stock server claim is not held by this command: online marks left as they are" }
    $state = Get-ServerState $Control
    if ($state -eq "up") { return "the server is up: online marks left as they are" }
    if ($state -ne "down") { return "the server status is not clear: online marks left as they are" }
    try { return "the server is down and its claim is held: reset $(Reset-Marks $Database $names) online mark(s) of $($names -join ' and ')" }
    catch { return "the online marks were not reset: $($_.Exception.Message)" }
}

Write-Output "run-cleanup: $(Invoke-MarkReset)"
exit 0
