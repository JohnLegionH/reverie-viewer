# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# media-edit-live.ps1 - the media editor on a stock upstream OpenSim, two sessions: A sets, changes and removes media on one face of its own box
# from the Build window, B (a second account) receives it (read from B own viewer log), media survives A relogging, and the controls are
# disabled on an object A may not modify. The server is started and stopped through tools\stock-server.ps1 as stock-smoke.ps1 does.
# Steps: 1 server, 2 two sessions, 3 add, 4 B receives, 5 edit, 6 remove, 7 relog, 8 controls disabled, 9 logout, 10 server stopped.
# Pictures: <Sandbox>\pictures. Every box this run makes is recorded by id and taken back by id at the end.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File <repo>\tools\media-edit-live.ps1 -Sandbox <new evidence folder>
#     [-Credentials <accounts file>] [-AccountA <alias>] [-AccountB <alias>] [-Region <name>] [-GridInfoUrl <url>]
#     [-ServerControl <bash script>] [-Views <folder for the 3 m pictures>] [-Exe <development export>] [-DryRun] [-CheckClaimsOnly]
#     [-ViewerProcessName <wildcard>]   (default Reverie*.exe: the check that no viewer that can log in is running; tests name a program of their own)
#
# Settings come from the parameters or the environment: NV_TEST_ACCOUNTS (the accounts file the viewer reads at login; this script
# never opens it), NV_STOCK_ACCOUNT_A and NV_STOCK_ACCOUNT_B (the two aliases), NV_STOCK_REGION (the region name),
# NV_STOCK_GRID_INFO_URL (the stock server's get_grid_info address), NV_STOCK_SERVER_CONTROL (the control script stock-server.ps1
# uses). Any of them can instead be a NAME=VALUE line of one settings file kept outside the repository, named by -Settings or
# NV_STOCK_SETTINGS (tools\stock-settings.ps1); a parameter wins over the environment, which wins over the file. With a setting
# missing the script exits 3 and names it and where it looked. The accounts must exist on the stock server and be in the viewer's test-account pool file (NV_AVATAR_POOL). Nothing here touches any other grid.
# Claims: when NV_CLAIM_WRAPPER names a bash script that runs a command under a lane claim (claim.sh's form), the script runs itself
# under an avatar claim for each account, for the lane NV_CLAIM_LANE (default viewer), and inside them a build claim on this checkout:
# the avatar claims keep two sessions off an account, the build claim is the kind the machine's guard accepts for starting a viewer.
# Every Godot process goes through tools\godot.ps1, which refuses to start without a granted claim when the machine's guard is set
# (tools\claim-guard.ps1).
# Output: the sandbox folder (live.txt, smoke.json, screenshots, observe answers, each viewer's log). Only ids, counts and numbers
# are written, never message text.
# -DryRun checks every input and prints the claim command it would run; it starts nothing.
# -CheckClaimsOnly runs under the claims as usual, then stops right after the guard has accepted them (prints "claims accepted"):
# it starts no server and no viewer and writes nothing.
# =====================================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Sandbox,
    [string]$Credentials = $env:NV_TEST_ACCOUNTS,
    [string]$AccountA = $env:NV_STOCK_ACCOUNT_A,
    [string]$AccountB = $env:NV_STOCK_ACCOUNT_B,
    [string]$Region = $env:NV_STOCK_REGION,
    [string]$GridInfoUrl = $env:NV_STOCK_GRID_INFO_URL,
    [string]$ServerControl = $env:NV_STOCK_SERVER_CONTROL,
    [string]$Views = $env:NV_STOCK_VIEWS,   # a folder (made when needed): after step 4b each viewer's picture of the other avatar from 3 m, seen-by-A.png and seen-by-B.png
    [string]$Exe = "",   # default: the development export, host\Viewer.Godot\build\dev\Reverie.console.exe
    [string]$Settings = "",   # a settings file (NAME=VALUE lines) for every setting above that is not given; default NV_STOCK_SETTINGS (tools\stock-settings.ps1)
    [string]$ViewerProcessName = "Reverie*.exe",   # the program name (a wildcard) of a viewer that can log in, for the check that none is already running
    [int]$StartSeconds = 150,   # the wait for each viewer's automation token; the same as the wait for the world after a login
    [switch]$DryRun,
    [switch]$CheckClaimsOnly
)
$ErrorActionPreference = "Stop"
$godot = Join-Path $PSScriptRoot "godot.ps1"
$serverScript = Join-Path $PSScriptRoot "stock-server.ps1"
if (-not $Exe) { $Exe = Join-Path (Split-Path -Parent $PSScriptRoot) "host\Viewer.Godot\build\dev\Reverie.console.exe" }

function Find-Bash {
    foreach ($candidate in @((Get-Command bash.exe -ErrorAction SilentlyContinue | ForEach-Object { $_.Source }),
                             (Join-Path $env:ProgramFiles "Git\bin\bash.exe"), (Join-Path $env:ProgramFiles "Git\usr\bin\bash.exe"))) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate }
    }
    return $null
}
function ToUnixPath([string]$p) { $u = $p -replace '\\', '/'; if ($u -match '^([A-Za-z]):(.*)$') { $u = "/" + $Matches[1].ToLower() + $Matches[2] }; return $u }

# ---------------- inputs (also the whole of -DryRun) ----------------
# a setting not given as a parameter or an environment variable is read from the settings file, if one is named
. (Join-Path $PSScriptRoot "stock-settings.ps1")
$loaded = Read-StockSettings $Settings
$Credentials = Resolve-StockSetting $Credentials "NV_TEST_ACCOUNTS" $loaded
$AccountA = Resolve-StockSetting $AccountA "NV_STOCK_ACCOUNT_A" $loaded
$AccountB = Resolve-StockSetting $AccountB "NV_STOCK_ACCOUNT_B" $loaded
$Region = Resolve-StockSetting $Region "NV_STOCK_REGION" $loaded
$GridInfoUrl = Resolve-StockSetting $GridInfoUrl "NV_STOCK_GRID_INFO_URL" $loaded
$ServerControl = Resolve-StockSetting $ServerControl "NV_STOCK_SERVER_CONTROL" $loaded
Set-StockOptionalEnvironment $loaded
$problems = New-Object System.Collections.Generic.List[string]
if (-not [System.IO.Path]::IsPathRooted($Sandbox)) { $problems.Add("-Sandbox must be an absolute path") }
elseif (Test-Path -LiteralPath $Sandbox) { $problems.Add("-Sandbox exists (a fresh evidence folder is required): $Sandbox") }
if (-not $Credentials -or -not (Test-Path -LiteralPath $Credentials -PathType Leaf)) { $problems.Add("-Credentials (or NV_TEST_ACCOUNTS) is not a file") }
if (-not $AccountA) { $problems.Add("-AccountA (or NV_STOCK_ACCOUNT_A) is required") }
if (-not $AccountB) { $problems.Add("-AccountB (or NV_STOCK_ACCOUNT_B) is required") }
if ($AccountA -and $AccountB -and $AccountA -eq $AccountB) { $problems.Add("-AccountA and -AccountB must be two different accounts") }
if (-not $Region) { $problems.Add("-Region (or NV_STOCK_REGION) is required") }
elseif ($Region -notmatch '^[A-Za-z0-9 _-]{1,64}$') { $problems.Add("-Region must be a plain region name") }
if (-not $GridInfoUrl) { $problems.Add("-GridInfoUrl (or NV_STOCK_GRID_INFO_URL) is required") }
if (-not $ServerControl -or -not (Test-Path -LiteralPath $ServerControl -PathType Leaf)) { $problems.Add("-ServerControl (or NV_STOCK_SERVER_CONTROL) is not a file") }
if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { $problems.Add("-Exe not found (build the development export): $Exe") }
if (-not (Test-Path -LiteralPath $godot -PathType Leaf)) { $problems.Add("tools\godot.ps1 not found") }
if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Output "BLOCKED: $_" }
    Write-Output ("settings file: " + $(if ($loaded.File) { "read $($loaded.File)" } else { "none found; looked at: $($loaded.Looked)" }) + ". A setting comes from its parameter, its environment variable (NV_...) or a NAME=VALUE line of the settings file.")
    exit 3
}
Write-Output ("preconditions ok: region {0}, accounts {1} and {2}" -f $Region, $AccountA, $AccountB)

# ---------------- the lane claims: run this script again under them ----------------
if ($env:NV_CLAIM_WRAPPER -and -not $env:NV_MEDIA_LIVE_CLAIMED) {
    $lane = if ($env:NV_CLAIM_LANE) { $env:NV_CLAIM_LANE } else { "viewer" }
    $order = if ($env:NV_CLAIM_ORDER) { @("--order", $env:NV_CLAIM_ORDER, "--label", "media-edit-live") } else { @() }
    $wrapper = ToUnixPath $env:NV_CLAIM_WRAPPER
    $inner = @("powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $PSCommandPath, "-Sandbox", $Sandbox, "-Credentials", $Credentials,
        "-AccountA", $AccountA, "-AccountB", $AccountB, "-Region", $Region, "-GridInfoUrl", $GridInfoUrl, "-ServerControl", $ServerControl,
        "-Exe", $Exe, "-StartSeconds", "$StartSeconds", "-ViewerProcessName", $ViewerProcessName)
    if ($loaded.File) { $inner += @("-Settings", $loaded.File) }
    if ($CheckClaimsOnly) { $inner += "-CheckClaimsOnly" }
    # the innermost claim is the one the viewer guard looks at, and the guard accepts build, measure, live-test and live-login, not avatar
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $cmd = @("bash", $wrapper) + $order + @("--resource", $AccountA, $lane, "avatar", "media edit live", "--",
            "bash", $wrapper) + $order + @("--resource", $AccountB, $lane, "avatar", "media edit live", "--",
            "bash", $wrapper) + $order + @("--resource", (ToUnixPath $repoRoot), $lane, "build", "media edit live", "--") + $inner
    if ($DryRun) { Write-Output ("would run under claims: " + ($cmd -join " ")); Write-Output "dry run: nothing started, nothing logged in"; exit 0 }
    $env:NV_MEDIA_LIVE_CLAIMED = "1"
    if (-not $env:CLAIM_WAIT) { $env:CLAIM_WAIT = "30" }
    $bash = Find-Bash
    if (-not $bash) { Write-Output "BLOCKED: bash not found, so the claim wrapper cannot run"; exit 3 }
    & $bash @($cmd[1..($cmd.Count - 1)])
    $code = $LASTEXITCODE
    if ($code -eq 125) { Write-Output "SKIPPED: a claim was not granted within CLAIM_WAIT minutes; nothing was started"; exit 4 }
    exit $code
}
if ($DryRun) { Write-Output "dry run: nothing started, nothing logged in"; exit 0 }

. (Join-Path $PSScriptRoot "claim-guard.ps1")
Assert-ClaimGranted   # no viewer or engine process without a granted lane claim (claim-guard.ps1)
if ($CheckClaimsOnly) { Write-Output "claims accepted: nothing started"; exit 0 }
$viewers = @(Get-CimInstance Win32_Process | Where-Object { $_.Name -like $ViewerProcessName -and $_.CommandLine -match "--automation" })
if ($viewers.Count -gt 0) { Write-Output "BLOCKED: a viewer that can log in is already running ($($viewers.Count)): one account in one session at a time"; exit 3 }

# ---------------- helpers ----------------
New-Item -ItemType Directory -Force -Path $Sandbox | Out-Null
$report = [ordered]@{ started_utc = (Get-Date).ToUniversalTime().ToString("o"); steps = @() }
$textLog = Join-Path $Sandbox "live.txt"
function Say([string]$line) { Write-Output $line; Add-Content -LiteralPath $textLog -Value $line -Encoding utf8 }
function Record([string]$n, [string]$name, [bool]$pass, [string]$detail) {
    $script:report.steps += [ordered]@{ step = $n; name = $name; pass = $pass; detail = $detail }
    Say ("STEP {0} {1}: {2}  {3}" -f $n, $name, $(if ($pass) { "PASS" } else { "FAIL" }), $detail)
}
function Invoke-Api($v, [string]$command, $body) {
    $json = if ($body -is [string]) { $body } else { $body | ConvertTo-Json -Compress -Depth 5 }
    $tcp = New-Object System.Net.Sockets.TcpClient
    $tcp.Connect([System.Net.IPAddress]::Loopback, $v.Port)
    try {
        $s = $tcp.GetStream()
        $b = [System.Text.Encoding]::UTF8.GetBytes($json)
        $h = "POST /v1/$command HTTP/1.1`r`nHost: 127.0.0.1:$($v.Port)`r`nAuthorization: Bearer $($v.Token)`r`nContent-Type: application/json`r`nContent-Length: $($b.Length)`r`n`r`n"
        $hb = [System.Text.Encoding]::ASCII.GetBytes($h)
        $s.Write($hb, 0, $hb.Length); $s.Write($b, 0, $b.Length)
        $all = (New-Object System.IO.StreamReader($s)).ReadToEnd()
        $i = $all.IndexOf("`r`n`r`n")
        return @{ Status = [int]($all.Split(' ')[1]); Body = $all.Substring($i + 4) }
    } finally { $tcp.Close() }
}
function Api($v, [string]$command, $body) { $r = Invoke-Api $v $command $body; if ($r.Body) { try { $r.Body | ConvertFrom-Json } catch { $null } } else { $null } }
function State($v) { Api $v "session" '{"action":"state"}' }
function Wait-Until([scriptblock]$cond, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) { $r = & $cond; if ($r) { return $r }; Start-Sleep -Milliseconds 400 }
    return $null
}
function Dist2D($p, $q) { [math]::Round([math]::Sqrt([math]::Pow($p[0] - $q[0], 2) + [math]::Pow($p[1] - $q[1], 2)), 2) }
function Save-Json([string]$name, $obj) { $obj | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Sandbox $name) -Encoding utf8 }
function Shot($v, [string]$name) { try { [void](Api $v "screenshot" @{ dir = $Sandbox; name = $name }) } catch { } }
function Start-Viewer([string]$label) {
    $local = Join-Path $Sandbox "localappdata-$label"
    $appdata = Join-Path $Sandbox "appdata-$label"
    New-Item -ItemType Directory -Force -Path $appdata | Out-Null
    $vlog = Join-Path $Sandbox "viewer-$label.log"
    $vp = Start-OwnedProcess $Sandbox { Start-Process -FilePath "powershell" -PassThru -WindowStyle Hidden -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$godot`"",
        "-Exe", "`"$Exe`"", "-AppDataDir", "`"$appdata`"", "-LocalAppDataDir", "`"$local`"", "-TimeoutSeconds", "1500", "-HangSnapshotSeconds", "0",
        "-DiagDir", "`"$Sandbox`"", "-LogFile", "`"$vlog`"", "-ArgLine", "`"--rendering-driver vulkan -- --automation`"") }
    $script:startedViewers += $vp   # recorded at once, so the end stops it even when this start fails
    $tf = Wait-Until { $f = @(Get-ChildItem -LiteralPath (Join-Path $local "ReverieViewer\Automation") -Filter "automation-*.json" -ErrorAction SilentlyContinue); if ($f.Count -gt 0) { $f[0].FullName } } $StartSeconds
    if (-not $tf) { throw "viewer $label has no token file" }
    Start-Sleep -Milliseconds 300
    $j = Get-Content -Raw -LiteralPath $tf | ConvertFrom-Json
    return @{ Label = $label; Proc = $vp; Log = $vlog; Port = [int]$j.port; Token = [string]$j.token }
}
# the login, and the seconds until the world is up (the world stage), or $null
function Login($v, [string]$account, [string]$start) {
    $l = Invoke-Api $v "session" @{ action = "login"; accounts_file = $Credentials; account = $account; login_uri = $script:loginUri; start = $start }
    if ($l.Status -ne 200) { return $null }
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $st = Wait-Until { $s = State $v; if ($s -and $s.has_session -and -not $s.ended -and $s.stage -eq "InWorld") { $s } } 150
    if ($st) { return $clock.Elapsed.TotalSeconds } else { return $null }
}
function Others($obs) { @($obs.presentation.avatars.each | Where-Object { -not $_.self }) }
# the server script runs with its output in files: the server it starts inherits the output handles, and a pipe would stay open
# until the server ended (this call would never return)
function Server([string]$action) {
    $o = Join-Path $Sandbox "server-$action.out"; $e = Join-Path $Sandbox "server-$action.err"
    $lane = if ($env:NV_CLAIM_LANE) { $env:NV_CLAIM_LANE } else { "viewer" }
    $p = Start-Process -FilePath "powershell" -NoNewWindow -PassThru -RedirectStandardOutput $o -RedirectStandardError $e -ArgumentList @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$serverScript`"", "-Action", $action, "-Control", "`"$ServerControl`"",
        "-GridInfoUrl", "`"$GridInfoUrl`"", "-Lane", $lane, "-LogFolder", "`"$Sandbox`"")
    $null = $p.Handle
    $p.WaitForExit()
    foreach ($f in @($o, $e)) { if (Test-Path -LiteralPath $f) { Get-Content -LiteralPath $f -ErrorAction SilentlyContinue | ForEach-Object { Add-Content -LiteralPath $textLog -Value "$_" -Encoding utf8 } } }
    return $p.ExitCode
}

$A = $null; $B = $null; $allPass = $true; $loginUri = $null; $serverStarted = $false; $startCode = $null; $startedViewers = @()
# a process still running at the end is force-stopped only through its launch record (own-processes.ps1)
. (Join-Path $PSScriptRoot "own-processes.ps1")
function Stop-Tree([int]$rootId) { return @(Stop-OwnedLaunch $rootId) }
function Step([string]$n, [string]$name, [scriptblock]$body) {
    $r = $null
    try { $r = & $body }
    catch { $r = @{ pass = $false; detail = ("error at line {0}: {1}" -f $_.InvocationInfo.ScriptLineNumber, $_.Exception.Message) } }
    Record $n $name ([bool]$r.pass) ([string]$r.detail)
    if (-not $r.pass) { $script:allPass = $false }
}

# Before the server is started: the online marks a stopped run left on this run's accounts are reset (run-cleanup.ps1, which
# does it only while the claim on the server is held and the server is confirmed down). The claim is asked for here, for that step
# alone and without waiting: the wrapper that takes it ends it when the step ends, and the server's start then takes its own.
function Reset-OnlineMarks {
    if (-not $env:NV_STOCK_USER_DB -or -not $env:NV_STOCK_SERVER_CLAIM -or -not $env:NV_CLAIM_WRAPPER) {
        Say "online marks left as they are (this needs NV_STOCK_USER_DB, NV_STOCK_SERVER_CLAIM and NV_CLAIM_WRAPPER)"
        return
    }
    $bash = Find-Bash
    if (-not $bash) { Say "online marks left as they are (bash not found)"; return }
    $lane = if ($env:NV_CLAIM_LANE) { $env:NV_CLAIM_LANE } else { "viewer" }
    $order = if ($env:NV_CLAIM_ORDER) { @("--order", $env:NV_CLAIM_ORDER, "--label", "stock-marks") } else { @() }
    $words = @((ToUnixPath $env:NV_CLAIM_WRAPPER)) + $order + @("--resource", $env:NV_STOCK_SERVER_CLAIM, $lane, "avatar", "stock marks", "--",
        "powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $PSScriptRoot "run-cleanup.ps1"),
        "-Database", $env:NV_STOCK_USER_DB, "-Accounts", "$AccountA,$AccountB", "-Control", $ServerControl, "-ServerClaim", $env:NV_STOCK_SERVER_CLAIM)
    $waitBefore = $env:CLAIM_WAIT; $before = $ErrorActionPreference
    $env:CLAIM_WAIT = "0"; $ErrorActionPreference = "Continue"   # the wrapper's progress goes to the error output
    try { & $bash @words 2>&1 | ForEach-Object { Say "$_" }; $code = $LASTEXITCODE }
    finally { $env:CLAIM_WAIT = $waitBefore; $ErrorActionPreference = $before }
    if ($code -eq 125) { Say "the stock server claim was not granted: online marks left as they are" }
    elseif ($code -ne 0) { Say "the step that resets the online marks failed (exit $code)" }
}

try {
    Reset-OnlineMarks   # outside the step, whose own output is its result
    # 1 the server
    Step "1" "server" {
        $code = Server "start"
        # The stop at the end is only for a server that may still be this run's. Exit 1 is a refusal (the server belongs to someone
        # else), 3 started nothing, and 2 is a failed start that stock-server.ps1 has already stopped: a second stop could reach a
        # server another run started since, and the control script's stop also ends whatever claim its token file then names.
        # Any other result, a stop that failed included (4), is stopped at the end.
        $script:serverStarted = (@(1, 2, 3) -notcontains $code)
        $script:startCode = $code
        $uri = $null
        if ($code -eq 0) {
            try { $req = [System.Net.WebRequest]::Create($GridInfoUrl); $req.Timeout = 10000; $resp = $req.GetResponse()
                  try { $script:loginUri = ([xml](New-Object System.IO.StreamReader($resp.GetResponseStream())).ReadToEnd()).gridinfo.login } finally { $resp.Close() } } catch { }
        }
        @{ pass = ($code -eq 0 -and [bool]$script:loginUri); detail = "start exit $code; login address answered $([bool]$script:loginUri)" }
    }

    if ($script:loginUri) {
        $A = Start-Viewer "A"
        $B = Start-Viewer "B"
        $posA = $null


        # ---- helpers of the media steps ----
        function Build($v, [hashtable]$b) { Api $v "build" $b }
        function Edit($v, [hashtable]$b) { Api $v "edit" $b }
        function Shot2($v, [string]$name) { try { [void](Api $v "screenshot" @{ dir = $script:Pictures; name = $name }) } catch { } }
        # the viewer keeps its log open while it writes, so it is read with sharing allowed
        function LogLines($v, [string]$pattern) {
            if (-not (Test-Path -LiteralPath $v.Log)) { return @() }
            $fs = [System.IO.File]::Open($v.Log, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
            try { $text = (New-Object System.IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() }
            return @($text -split "`r?`n" | Where-Object { $_ -match $pattern })
        }
        # what viewer $v holds of the media on object $id, from its own session state (the automation's media_seen), face $face; $null when none
        function Seen($v, [string]$id, [int]$face) {
            $all = @((Edit $v @{ action = "media_seen" }).done)
            $o = @($all | Where-Object { $_ -and [string]$_.id -eq $id }) | Select-Object -First 1
            if (-not $o) { return $null }
            return @(@($o.faces) | Where-Object { $_.face -eq $face }) | Select-Object -First 1
        }
        function MakeBox($v, [double[]]$near, [double]$dx) {
            $before = @((Build $v @{ action = "state" }).own_objects | ForEach-Object { $_.id })
            [void](Build $v @{ action = "create"; x = ($near[0] + $dx); y = $near[1]; z = ($near[2] - 0.9) })
            $box = Wait-Until { @((Build $v @{ action = "state" }).own_objects | Where-Object { $before -notcontains $_.id }) | Select-Object -First 1 } 20
            if ($box) { $script:rezzed += @{ Viewer = $v; Local = [uint32]$box.local; Id = [string]$box.id } }
            return $box
        }
        function Row($v) { (Edit $v @{ action = "media_state" }).done }
        function Select-Face($v, $box, [string]$face) {
            [void](Edit $v @{ action = "tool"; text = "edit" })
            [void](Edit $v @{ action = "select"; text = "$($box.local)" })
            [void](Edit $v @{ action = "face_select"; text = $face })
        }
        $script:Pictures = Join-Path $Sandbox "pictures"; New-Item -ItemType Directory -Force -Path $script:Pictures | Out-Null
        $script:rezzed = @()
        $posA = $null; $boxA = $null; $boxB = $null
        $url1 = "http://one.example.org/first.html"; $url2 = "http://two.example.org/second.html"
        # the viewer log keeps a media address only up to its host (the path is redacted), so what B received is compared by host
        $host1 = "http://one.example.org/"; $host2 = "http://two.example.org/"

        # 2 both accounts are in the world and see each other's region
        Step "2" "two sessions" {
            $secs = Login $A $AccountA ("uri:" + $Region + "&128&128&25")
            if ($null -eq $secs) { return @{ pass = $false; detail = "A did not reach the world" } }
            $script:posA = @((Api $A "observe" '{}').self.region_position)
            $bx = [math]::Min(250.0, [double]$script:posA[0] + 5.0)
            $secsB = Login $B $AccountB ("uri:" + $Region + "&" + [int][math]::Round($bx) + "&" + [int][math]::Round([double]$script:posA[1]) + "&" + [int][math]::Round([double]$script:posA[2]))
            if ($null -eq $secsB) { return @{ pass = $false; detail = "B did not reach the world" } }
            Start-Sleep -Seconds 3
            @{ pass = $true; detail = "A in the world after $([math]::Round($secs,1)) s, B after $([math]::Round($secsB,1)) s" }
        }

        # 3 A makes a box, selects one face, adds media with an http address; the row shows it
        Step "3" "A adds media on one face" {
            $script:boxA = MakeBox $A $script:posA 4.0
            if (-not $script:boxA) { return @{ pass = $false; detail = "no box" } }
            Start-Sleep -Seconds 2
            Select-Face $A $script:boxA "1"
            $r0 = Wait-Until { $x = Row $A; if ($x -and $x.add) { $x } } 10
            Shot2 $A "1-row-before-add"
            $win = (Edit $A @{ action = "media_open"; text = "add" }).done
            Start-Sleep -Milliseconds 800
            [void](Edit $A @{ action = "media_field"; text = "home=$url1" })
            [void](Edit $A @{ action = "media_field"; text = "auto_play=true" })
            Shot2 $A "2-settings-window-add"
            $ok = (Edit $A @{ action = "media_ok" }).done
            $r1 = Wait-Until { $x = Row $A; if ($x -and $x.text -eq $url1) { $x } } 15
            Shot2 $A "3-row-after-add"
            @{ pass = ([bool]$r0 -and $r0.text -eq "None" -and [bool]$ok -and [bool]$r1 -and $r1.remove)
               detail = "row before: '$($r0.text)' (Add enabled $($r0.add)); window opened $([bool]$win); OK pressed $ok; row after: '$($r1.text)', Remove enabled $($r1.remove)" }
        }

        # 4 B receives that face's media with the same address and options (read from B's own log, not from A)
        Step "4" "B receives it" {
            $id = [string]$script:boxA.id
            $got = Wait-Until { $f = Seen $B $id 1; if ($f -and $f.home -eq $url1) { $f } } 30
            $line = if ($got) { $got | ConvertTo-Json -Compress } else { (Seen $B $id 1 | ConvertTo-Json -Compress) }
            Add-Content -LiteralPath $textLog -Value ("B received: " + $line) -Encoding utf8
            $ok = $got -and $got.home -eq $url1 -and $got.auto_play -eq $true -and $got.auto_loop -eq $false -and $got.interact -eq 7 -and $got.control -eq 7
            @{ pass = [bool]$ok; detail = "B's own state for that face: $line" }
        }

        # 5 A edits the address and an option; B receives the change
        Step "5" "A edits, B receives" {
            Select-Face $A $script:boxA "1"
            [void](Wait-Until { $x = Row $A; if ($x -and $x.edit) { $x } } 10)
            $win = (Edit $A @{ action = "media_open"; text = "edit" }).done
            Start-Sleep -Milliseconds 800
            $shown = (Edit $A @{ action = "media_window" }).done
            [void](Edit $A @{ action = "media_field"; text = "home=$url2" })
            [void](Edit $A @{ action = "media_field"; text = "auto_loop=true" })
            Shot2 $A "4-settings-window-edit"
            $ok = (Edit $A @{ action = "media_ok" }).done
            $r = Wait-Until { $x = Row $A; if ($x -and $x.text -eq $url2) { $x } } 15
            Shot2 $A "5-row-after-edit"
            $id = [string]$script:boxA.id
            $got = Wait-Until { $f = Seen $B $id 1; if ($f -and $f.home -eq $url2) { $f } } 30
            $line = if ($got) { $got | ConvertTo-Json -Compress } else { (Seen $B $id 1 | ConvertTo-Json -Compress) }
            Add-Content -LiteralPath $textLog -Value ("B received: " + $line) -Encoding utf8
            @{ pass = ([bool]$r -and [bool]$got -and $got.auto_loop -eq $true -and $got.auto_play -eq $true -and $shown.home -eq $url1)
               detail = "window opened with home '$($shown.home)'; row now '$($r.text)'; B's own state: $line" }
        }

        # 5b the limits as a person meets them: an address that is short in letters and long in bytes, and a site list that is full
        Step "5b" "limits are bytes, with a plain message" {
            Select-Face $A $script:boxA "1"
            [void](Wait-Until { $x = Row $A; if ($x -and $x.edit) { $x } } 10)
            [void](Edit $A @{ action = "media_open"; text = "edit" })
            Start-Sleep -Milliseconds 800
            $accent = [string][char]0x00E9
            $long = "http://media.example.org/" + ($accent * 600)    # 625 letters, 1,225 bytes
            [void](Edit $A @{ action = "media_field"; text = "home=$long" })
            $w1 = (Edit $A @{ action = "media_window" }).done
            Shot2 $A "7-address-too-long-in-bytes"
            [void](Edit $A @{ action = "media_field"; text = "home=$url2" })
            $w2 = (Edit $A @{ action = "media_window" }).done
            [void](Edit $A @{ action = "media_field"; text = "whitelist_on=true" })
            [void](Edit $A @{ action = "media_field"; text = ("site_add=" + ($accent * 600)) })
            $w3 = (Edit $A @{ action = "media_window" }).done
            Shot2 $A "8-site-too-big"
            for ($n = 0; $n -lt 3; $n++) { [void](Edit $A @{ action = "media_field"; text = ("site_add=site$n.example.org/*") }) }
            $w4 = (Edit $A @{ action = "media_window" }).done
            [void](Edit $A @{ action = "media_ok" })
            @{ pass = ((-not $w1.ok_enabled) -and $w1.limit -match "bytes" -and $w2.ok_enabled -and -not $w2.limit -and $w3.limit -match "not added" -and @($w3.sites).Count -eq 0 -and @($w4.sites).Count -eq 3)
               detail = "long address: OK enabled $($w1.ok_enabled), message '$($w1.limit)'; short address again: OK enabled $($w2.ok_enabled); 600 accented letters as a site: '$($w3.limit)', sites $(@($w3.sites).Count); three sites added: $(@($w4.sites).Count)" }
        }

        # 6 A removes it; B sees none
        Step "6" "A removes, B sees none" {
            Select-Face $A $script:boxA "1"
            [void](Wait-Until { $x = Row $A; if ($x -and $x.remove) { $x } } 10)
            [void](Edit $A @{ action = "media_open"; text = "edit" })
            Start-Sleep -Milliseconds 500
            $sent = (Edit $A @{ action = "media_remove" }).done
            $r0 = Row $A    # straight after the press: the region has not answered, so the media is still shown and the window still open
            $r = Wait-Until { $x = Row $A; if ($x -and $x.text -eq "None" -and -not $x.window) { $x } } 15
            Shot2 $A "6-row-after-remove"
            $id = [string]$script:boxA.id
            $none = Wait-Until { if (-not (Seen $B $id 1)) { "none" } } 30
            @{ pass = ([bool]$sent -and [bool]$r -and [bool]$none); detail = "remove sent $sent; straight after: row '$($r0.text)', window open $($r0.window), waiting $($r0.waiting); later: row '$($r.text)', window open $($r.window); B holds no media for the face: $([bool]$none)" }
        }

        # 7 A adds media again and relogs: it is still there
        Step "7" "media survives a relog" {
            Select-Face $A $script:boxA "1"
            [void](Wait-Until { $x = Row $A; if ($x -and $x.add) { $x } } 10)
            [void](Edit $A @{ action = "media_open"; text = "add" }); Start-Sleep -Milliseconds 800
            [void](Edit $A @{ action = "media_field"; text = "home=$url1" })
            [void](Edit $A @{ action = "media_ok" })
            $r = Wait-Until { $x = Row $A; if ($x -and $x.text -eq $url1) { $x } } 15
            if (-not $r) { return @{ pass = $false; detail = "the re-added media never showed" } }
            $before = (Get-Date)
            # relog: A logs out and in again through the same viewer
            [void](Api $A "session" '{"action":"logout"}'); Start-Sleep -Seconds 6
            $secs = Login $A $AccountA ("uri:" + $Region + "&128&128&25")
            if ($null -eq $secs) { return @{ pass = $false; detail = "A did not get back in" } }
            Start-Sleep -Seconds 4
            $obj = Wait-Until { @((Build $A @{ action = "state" }).own_objects | Where-Object { $_.id -eq $script:boxA.id }) | Select-Object -First 1 } 20
            if (-not $obj) { return @{ pass = $false; detail = "the box is not in the region after the relog" } }
            $script:boxA = $obj
            Select-Face $A $obj "1"
            $r2 = Wait-Until { $x = Row $A; if ($x -and $x.text -eq $url1) { $x } } 40
            Shot2 $A "7-row-after-relog"
            @{ pass = [bool]$r2; detail = "after the relog the row shows '$($r2.text)'" }
        }

        # 8 an object A may not modify: the controls are disabled (B's own box)
        Step "8" "controls disabled on another's object" {
            $script:boxB = MakeBox $B @((Api $B "observe" '{}').self.region_position) 3.0
            if (-not $script:boxB) { return @{ pass = $false; detail = "B made no box" } }
            Start-Sleep -Seconds 3
            [void](Edit $A @{ action = "tool"; text = "edit" })
            [void](Edit $A @{ action = "select"; text = "$($script:boxB.local)" })
            [void](Edit $A @{ action = "face_select"; text = "1" })
            Start-Sleep -Seconds 2
            $x = Row $A
            Shot2 $A "8-controls-disabled"
            @{ pass = ($x -and -not $x.add -and -not $x.edit -and -not $x.remove); detail = "row '$($x.text)': Add $($x.add), Edit $($x.edit), Remove $($x.remove)" }
        }

        # take back what this run rezzed, by id (nothing else)
        foreach ($z in $script:rezzed) {
            try {
                [void](Build $z.Viewer @{ action = "take_back"; text = "$($z.Local)" })
                $gone = Wait-Until { -not (@((Build $z.Viewer @{ action = "state" }).own_prims | Where-Object { [uint32]$_.local -eq $z.Local }).Count) } 20
                Say ("take back {0} (local {1}): gone {2}" -f $z.Id, $z.Local, [bool]$gone)
            } catch { Say ("take back failed for {0}: {1}" -f $z.Id, $_.Exception.Message) }
        }
    }
}
catch { Say ("ERROR: " + $_.Exception.Message); $allPass = $false }
finally {
    # 6 logout: both accounts, then both viewers
    $loA = $null; $loB = $null; $exA = "not started"; $exB = "not started"
    foreach ($v in @($B, $A)) {
        if ($null -eq $v) { continue }
        $lo = $null
        try { $lo = (Invoke-Api $v "session" '{"action":"logout"}').Body | ConvertFrom-Json } catch { }
        try { Invoke-Api $v "quit" "{}" | Out-Null } catch { }
        $exited = $v.Proc.WaitForExit(60000)
        $code = if ($exited) { $v.Proc.ExitCode } else { "still running" }
        if ($v.Label -eq "A") { $loA = $lo; $exA = $code } else { $loB = $lo; $exB = $code }
    }
    $pass6 = ($null -ne $A) -and ($null -ne $B) -and ($loA -and $loA.ended) -and ($loB -and $loB.ended) -and ($exA -eq 0) -and ($exB -eq 0)
    Record "9" "logout" ([bool]$pass6) ("A ended {0} (viewer exit {1}), B ended {2} (viewer exit {3})" -f $(if ($loA) { $loA.ended } else { "no session" }), $exA, $(if ($loB) { $loB.ended } else { "no session" }), $exB)
    $allPass = $allPass -and [bool]$pass6
    # every viewer this run started is gone before it ends, whichever way it ended: one that is still running is stopped here
    foreach ($vp in $startedViewers) {
        if ($vp.HasExited) { continue }
        $stopped = Stop-Tree $vp.Id
        Say ("stopped a viewer this run started that was still running: PIDs {0}" -f ($stopped -join ", "))
        $allPass = $false
    }
    # 7 the server: stopped on every way out, whatever happened above
    if ($serverStarted) {
        $stopCode = Server "stop"
        $statusCode = Server "status"
        $pass7 = ($stopCode -eq 0) -and ($statusCode -ne 0)
        Record "10" "server stopped" $pass7 "stop exit $stopCode, status exit $statusCode (1 means down)"
    } elseif ($startCode -eq 2) {
        $statusCode = Server "status"   # read only
        $pass7 = ($statusCode -ne 0)
        Record "10" "server stopped" $pass7 "stopped by the failed start itself, not stopped again; status exit $statusCode (1 means down)"
    } else { $pass7 = $false; Record "10" "server stopped" $false "the server was not started by this run (refused), so it was left alone" }
    $allPass = $allPass -and $pass7
    # after the viewers and the server were asked to stop: whatever else this run started is ended and confirmed gone
    if (-not (Stop-StartedProcesses)) { $allPass = $false }
    $ranSteps = @($report.steps | ForEach-Object { $_.step })
    foreach ($n in @("1", "2", "3", "4", "5", "6", "7", "8", "9", "10")) { if ($ranSteps -notcontains $n) { $report.steps += [ordered]@{ step = $n; name = "not run"; pass = $false; detail = "the run ended before this step" }; $allPass = $false } }
    $report.finished_utc = (Get-Date).ToUniversalTime().ToString("o")
    $report.pass = [bool]$allPass
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $Sandbox "live.json") -Encoding utf8
    Say ("MEDIA EDIT LIVE " + $(if ($allPass) { "PASS" } else { "FAIL" }) + ": " + (@($report.steps | Where-Object { $_.pass }).Count) + " of 10 steps passed")
}
if ($allPass) { exit 0 } else { exit 1 }
