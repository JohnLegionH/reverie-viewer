# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# menu-open-live.ps1 - the live check that a menu of the top bar stays open while the menu bar is asked to be drawn again. A feature that
# adds or removes a menu entry (an add-on's periodic update did, every 15 seconds) makes the bar draw again, and a redraw that replaced
# the bar closed the menu the person was using. With the Build, Inventory and World map windows open, the check:
#   1. opens the app menu with a pointer click, asks for two redraws (the menus command's refresh action), and reads that the menu is
#      still open at once and after 5 seconds of nothing; then presses Down five times and Enter, which logs out;
#   2. logs in again, opens the app menu the same way, waits the same, finds the Log out entry by moving the pointer down the menu and
#      presses it with the pointer: the session ends;
#   3. logs in again, opens the World menu, asks for the redraws, reads that it stays open for 5 seconds, and closes it with a click on the view;
#   4. logs out and in twice more with the windows open: nothing of the world is left over the login card.
# Every input goes through the engine's input path (the automation's input command), none through the operating system.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File <repo>\tools\menu-open-live.ps1 -Sandbox <new folder> -ShotsDir <existing folder>
#     [-Exe <development export>]   (accounts file, grid address and account come from the run's settings and the avatar claim)
#
# Run it under an avatar claim and a live-login claim. Output: one PASS or FAIL line per check. Exit: 0 all checks passed, 1 a check failed,
# 3 blocked, 5 the viewer or the login did not come up.
# =====================================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Sandbox,
    [Parameter(Mandatory)][string]$ShotsDir,
    [string]$Credentials = $env:NV_TEST_ACCOUNTS,
    [string]$Account = $(if ($env:CLAIM_AVATAR) { $env:CLAIM_AVATAR } elseif ($env:NV_LIVE_ACCOUNT) { $env:NV_LIVE_ACCOUNT } else { "viewer1" }),
    [string]$GridInfoUrl = $env:NV_GRID_INFO_URL,
    [string]$Exe = "",
    [int]$HoldSeconds = 5
)
if (-not $Credentials) { $Credentials = & "$PSScriptRoot\live-env.ps1" NV_TEST_ACCOUNTS }
if (-not $GridInfoUrl) { $GridInfoUrl = & "$PSScriptRoot\live-env.ps1" NV_GRID_INFO_URL }
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "claim-guard.ps1")
Assert-ClaimGranted
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Exe) { $Exe = Join-Path $repo "host\Viewer.Godot\build\dev\Reverie.console.exe" }
$godot = Join-Path $PSScriptRoot "godot.ps1"
$problems = New-Object System.Collections.Generic.List[string]
if (Test-Path -LiteralPath $Sandbox) { $problems.Add("-Sandbox exists (a fresh sandbox is required): $Sandbox") }
if (-not (Test-Path -LiteralPath $ShotsDir -PathType Container)) { $problems.Add("-ShotsDir must be an existing folder") }
if (-not (Test-Path -LiteralPath $Credentials -PathType Leaf)) { $problems.Add("-Credentials is not a file") }
if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { $problems.Add("-Exe not found: $Exe") }
$loginUri = $null
try { $loginUri = ([xml](Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 $GridInfoUrl).Content).gridinfo.login } catch { }
if (-not $loginUri) { $problems.Add("the grid's get_grid_info did not answer with a login URI") }
if ($problems.Count -gt 0) { $problems | ForEach-Object { Write-Output "BLOCKED: $_" }; exit 3 }

$app = Join-Path $Sandbox "appdata"; $local = Join-Path $Sandbox "localappdata"; $diag = Join-Path $Sandbox "run"
New-Item -ItemType Directory -Force -Path $app, $local, $diag | Out-Null
$clock = [System.Diagnostics.Stopwatch]::StartNew()
$script:failed = 0
function Note([string]$what) { Write-Output ("{0,7:N2} {1}" -f $clock.Elapsed.TotalSeconds, $what) }
function Check([string]$name, [bool]$ok, [string]$detail) { if (-not $ok) { $script:failed++ }; Note ("{0} {1}: {2}" -f $(if ($ok) { "PASS" } else { "FAIL" }), $name, $detail) }
function Invoke-Raw([string]$command, [string]$body = "{}") {
    $tf = @(Get-ChildItem -LiteralPath "$local\ReverieViewer\Automation" -Filter "automation-*.json" | Sort-Object LastWriteTime -Descending)[0]
    $j = Get-Content -Raw -LiteralPath $tf.FullName | ConvertFrom-Json
    $tcp = New-Object System.Net.Sockets.TcpClient
    $tcp.Connect([System.Net.IPAddress]::Loopback, [int]$j.port)
    try {
        $s = $tcp.GetStream()
        $b = [System.Text.Encoding]::UTF8.GetBytes($body)
        $h = "POST /v1/$command HTTP/1.1`r`nHost: 127.0.0.1:$($j.port)`r`nAuthorization: Bearer $($j.token)`r`nContent-Type: application/json`r`nContent-Length: $($b.Length)`r`n`r`n"
        $hb = [System.Text.Encoding]::ASCII.GetBytes($h)
        $s.Write($hb, 0, $hb.Length); $s.Write($b, 0, $b.Length)
        $all = (New-Object System.IO.StreamReader($s)).ReadToEnd()
        $i = $all.IndexOf("`r`n`r`n")
        return @{ Status = [int]($all.Split(' ')[1]); Body = $all.Substring($i + 4) }
    } finally { $tcp.Close() }
}
function Api([string]$command, [hashtable]$body = @{}) { $r = Invoke-Raw $command ($body | ConvertTo-Json -Compress); if ($r.Status -ne 200) { return $null }; try { return $r.Body | ConvertFrom-Json } catch { return $null } }
function Shot([string]$name) { [void](Api "screenshot" @{ dir = $ShotsDir; name = $name }) }
function Menus() { Api "menus" }
function Titles() { (Api "topbar" @{ action = "state" }).titles }
function Key([string]$k, [bool]$ctrl = $false) { foreach ($d in @($true, $false)) { [void](Api "input" @{ kind = "key"; key = $k; down = $d; ctrl = $ctrl; shift = $false; alt = $false }) } }
function Mouse([string]$button, [bool]$down, [double]$x, [double]$y) { [void](Api "input" @{ kind = "mouse"; button = $button; down = $down; x = $x; y = $y }) }
function ClickAt($p) { Mouse "none" $false $p[0] $p[1]; Start-Sleep -Milliseconds 120; Mouse "left" $true $p[0] $p[1]; Start-Sleep -Milliseconds 120; Mouse "left" $false $p[0] $p[1]; Start-Sleep -Milliseconds 500 }
function Ended() { [bool](Api "session" @{ action = "state" }).ended }
function WaitEnded([int]$seconds) { $deadline = (Get-Date).AddSeconds($seconds); while ((Get-Date) -lt $deadline) { if (Ended) { return $true }; Start-Sleep -Milliseconds 200 }; return $false }
function PopupCount() { @((Menus).top_popups_visible).Count }

$p = $null
try {
    $argLine = "--rendering-driver vulkan -- --automation"
    $start = Get-Date
    $p = Start-Process -FilePath "powershell" -PassThru -WindowStyle Hidden -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$godot`"",
        "-Exe", "`"$Exe`"", "-AppDataDir", "`"$app`"", "-LocalAppDataDir", "`"$local`"", "-TimeoutSeconds", "900", "-HangSnapshotSeconds", "0",
        "-DiagDir", "`"$diag`"", "-LogFile", "`"$diag\run.log`"", "-ArgLine", "`"$argLine`"")
    $ready = $false
    for ($i = 0; $i -lt 240; $i++) {
        Start-Sleep -Milliseconds 250
        if (@(Get-ChildItem -LiteralPath "$local\ReverieViewer\Automation" -Filter "automation-*.json" -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $start }).Count) { Start-Sleep -Milliseconds 500; $ready = $true; break }
    }
    if (-not $ready) { Write-Output "the viewer did not come up"; exit 5 }

    function LogIn([string]$label) {
        $r = Invoke-Raw "login_screen" (@{ action = "submit"; accounts_file = $Credentials; account = $Account; login_uri = $loginUri } | ConvertTo-Json -Compress)
        if ($r.Status -ne 200) { throw "login refused: $($r.Status) $($r.Body)" }
        $deadline = (Get-Date).AddSeconds(150); $new = $false
        while ((Get-Date) -lt $deadline) {
            $s = Api "session" @{ action = "state" }
            if (-not $s.ended) { $new = $true }
            if ($new -and $s.ended) { throw "login ended: $($s.end_reason)" }
            if ($new -and $s.stage -eq "InWorld" -and $s.region) { Start-Sleep -Seconds 6; Note "$label in world"; return }
            Start-Sleep -Milliseconds 200
        }
        throw "not in world"
    }
    function SetWindows([string]$label) {
        $want = @("build", "inventory", "world_map"); $keys = @{ build = "B"; inventory = "I"; world_map = "M" }
        foreach ($id in $want) {
            if (@((Menus).open_windows) -notcontains $id) { Key $keys[$id] $true; Start-Sleep -Seconds 2 }
        }
        $now = @((Menus).open_windows)
        Check "$label.windows-open" (@($want | Where-Object { $now -notcontains $_ }).Count -eq 0) "open [$($now -join ',')]"
    }
    # the menu is open now and stays open: read it at once, then every quarter second for the hold time. Answers the three readings.
    function StaysOpen([string]$menuId) {
        $first = @((Menus).top_popups_visible) -contains $menuId
        [void](Api "menus" @{ action = "refresh" })
        Start-Sleep -Milliseconds 300
        $afterRefresh = @((Menus).top_popups_visible) -contains $menuId
        $held = $true; $t0 = Get-Date
        while (((Get-Date) - $t0).TotalSeconds -lt $HoldSeconds) { if (@((Menus).top_popups_visible) -notcontains $menuId) { $held = $false; break }; Start-Sleep -Milliseconds 250 }
        return [pscustomobject]@{ Ok = ($first -and $afterRefresh -and $held); Detail = "open after the click=$first, after two redraws=$afterRefresh, open for $HoldSeconds s=$held" }
    }
    function OpenTitle([string]$name) {
        $t = @(Titles); $i = [array]::IndexOf($t, $name)
        ClickAt (Api "ui" @{ action = "find"; name = "title_$i" }).point
    }
    function LoginCard([string]$label) {
        Start-Sleep -Seconds 4
        $t = (Titles) -join '|'; $m = Menus
        Check "$label.login-card-clean" ((Ended) -and @($m.open_windows).Count -eq 0 -and @($m.top_popups_visible).Count -eq 0) "titles=[$t] open_windows=[$($m.open_windows -join ',')] popups=[$($m.top_popups_visible -join ',')]"
    }
    function EndSession([string]$label) {
        if (-not (WaitEnded 15)) { Shot "$label-failed"; [void](Api "session" @{ action = "logout" }); [void](WaitEnded 30); Start-Sleep -Seconds 4; return $false }
        return $true
    }

    # 1. the app menu by keyboard
    LogIn "keys"; SetWindows "keys"
    ClickAt (Api "ui" @{ action = "find"; name = "title_0" }).point
    $r = StaysOpen "app"; $ok = $r.Ok; Check "keys.app-menu.stays-open" $ok $r.Detail
    Shot "keys-app-menu"
    if ($ok) { foreach ($i in 1..5) { Key "DOWN"; Start-Sleep -Milliseconds 120 }; Key "ENTER" }
    $ended = EndSession "keys"
    Check "keys.logout" ($ok -and $ended) "Log out from the app menu by Down x5 and Enter ended the session=$ended"
    if ($ended) { LoginCard "keys" }

    # 2. the app menu by pointer
    LogIn "pointer"; SetWindows "pointer"
    ClickAt (Api "ui" @{ action = "find"; name = "title_0" }).point
    $r = StaysOpen "app"; $ok = $r.Ok; Check "pointer.app-menu.stays-open" $ok $r.Detail
    $found = $false
    $d = @((Menus).popups_detail)[0]
    if ($ok -and $d) {
        $x = $d.at[0] + [math]::Floor($d.size[0] / 2)
        for ($y = $d.at[1] + 4; $y -lt $d.at[1] + $d.size[1]; $y += 5) {
            Mouse "none" $false $x $y; Start-Sleep -Milliseconds 80
            $t = @((Menus).popups_detail)[0].focused_text
            if ($t -like "Log out*") { $found = $true; Note "Log out found at ($x,$y)"; break }
        }
    }
    Check "pointer.entry-found" $found "the Log out entry was found by moving the pointer down the open menu"
    if ($found) { Mouse "left" $true $x $y; Start-Sleep -Milliseconds 120; Mouse "left" $false $x $y }
    $ended = EndSession "pointer"
    Check "pointer.logout" ($found -and $ended) "a pointer press on Log out ended the session=$ended"
    if ($ended) { LoginCard "pointer" }

    # 3. the World menu
    LogIn "world"; SetWindows "world"
    OpenTitle "World"
    $r = StaysOpen "world"; $ok = $r.Ok; Check "world.world-menu.stays-open" $ok $r.Detail
    ClickAt @(900, 300)
    Check "world.closes" ((PopupCount) -eq 0) "a click on the view closes the World menu"

    # 4. out and in twice more with the windows open
    foreach ($n in 1..2) {
        [void](Api "session" @{ action = "logout" }); [void](WaitEnded 30)
        LoginCard "cycle$n.out"
        LogIn "cycle$n"; SetWindows "cycle$n"
    }
    Write-Output "checks failed: $($script:failed)"
} finally {
    if ($p) {
        try { [void](Invoke-Raw "quit") } catch { Note "quit command failed" }
        if ($p.WaitForExit(60000)) { Note "viewer exited, exit code $($p.ExitCode)" } else { Note "launcher $($p.Id) still running" }
    }
}
if ($script:failed -ne 0) { exit 1 }
exit 0
