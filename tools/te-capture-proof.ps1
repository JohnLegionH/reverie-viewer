# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# te-capture-proof.ps1 - the live proof of the te-capture reader and the Texture tab driver, on one region with two test accounts.
#   1. Account A, in a development-export viewer, rezzes a box.
#   2. Account B reads the box's TextureEntry with `capture te-capture`, twice, with nothing changed between: the two hex dumps must match.
#   3. A sets glow on face 0 through the Texture tab's named control (tools\texture-panel-driver.ps1).
#   4. B reads it again: only face 0's glow may differ from the first read, and the dump is compared field by field.
#   5. A takes the box back into its inventory and logs out.
# Output (in -ProofDir): read1.txt, read2.txt, read3.txt (each te-capture's output), proof.json, diff.txt. Exit: 0 all checks passed,
# 1 a check failed, 3 blocked, 5 the viewer or the login did not come up.
#
#   powershell -NoProfile -File <repo>\tools\te-capture-proof.ps1 -Sandbox <new folder> -ProofDir <new folder> -Credentials <accounts file>
#       -AccountA <alias> -AccountB <alias> -GridInfoUrl <get_grid_info URL> -Start <start location> -CaptureDll <Viewer.Capture.dll> [-Exe <development export>]
#
# The caller holds an avatar claim on each account and a live-test claim on the region (tools\claim-guard.ps1 checks the claim kind).
# =====================================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Sandbox,
    [Parameter(Mandatory)][string]$ProofDir,
    [Parameter(Mandatory)][string]$Credentials,
    [Parameter(Mandatory)][string]$AccountA,
    [Parameter(Mandatory)][string]$AccountB,
    [Parameter(Mandatory)][string]$GridInfoUrl,
    [Parameter(Mandatory)][string]$Start,
    [Parameter(Mandatory)][string]$CaptureDll,
    [string]$Exe = ""
)
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "live-driver.ps1")
. (Join-Path $PSScriptRoot "texture-panel-lib.ps1")
function Build([hashtable]$b) { Invoke-LiveApi "build" $b }
. (Join-Path $PSScriptRoot "live-takeback.ps1")
if (-not $Exe) { $Exe = Join-Path (Split-Path -Parent $PSScriptRoot) "host\Viewer.Godot\build\dev\Reverie.console.exe" }
if (-not $env:NV_CHARACTER_DIR) { $env:NV_CHARACTER_DIR = Join-Path (Split-Path -Parent $PSScriptRoot) "vendor\second-life-character" }

$problems = @()
if (Test-Path -LiteralPath $Sandbox) { $problems += "-Sandbox exists (a fresh sandbox is required)" }
if (Test-Path -LiteralPath $ProofDir) { $problems += "-ProofDir exists (a fresh folder is required)" }
if (-not (Test-Path -LiteralPath $Credentials -PathType Leaf)) { $problems += "-Credentials is not a file" }
if (-not (Test-Path -LiteralPath $CaptureDll -PathType Leaf)) { $problems += "-CaptureDll not found" }
$loginUri = $null
try { $loginUri = ([xml](Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 $GridInfoUrl).Content).gridinfo.login } catch { }
if (-not $loginUri) { $problems += "the grid's get_grid_info did not answer with a login URI" }
if ($problems.Count -gt 0) { $problems | ForEach-Object { Write-Output "BLOCKED: $_" }; exit 3 }
New-Item -ItemType Directory -Force -Path $ProofDir | Out-Null

$checks = New-Object System.Collections.Generic.List[object]
function Check([string]$name, [bool]$pass, [string]$detail) { $checks.Add([ordered]@{ name = $name; pass = $pass; detail = $detail }); Write-LiveNote ("{0,-60} {1} {2}" -f $name, $(if ($pass) { "PASS" } else { "FAIL" }), $detail) }

# One te-capture run as account B: its output kept as the file, the hex line and the face lines returned.
function Read-TextureEntry([string]$Id, [string]$File) {
    $env:NV_LOGIN_URI = $loginUri
    try {
        $out = & dotnet $CaptureDll te-capture --accounts $Credentials --account $AccountB --id $Id --start $Start --faces 6 --wait 90 2>&1 | ForEach-Object { "$_" }
    } finally { Remove-Item Env:NV_LOGIN_URI -ErrorAction SilentlyContinue }
    $code = $LASTEXITCODE
    Set-Content -LiteralPath (Join-Path $ProofDir $File) -Value $out -Encoding utf8
    $hex = (@($out) | Where-Object { $_ -like "TE-HEX *" } | Select-Object -First 1)
    return [ordered]@{ exit = $code; hex = $(if ($hex) { $hex.Substring(7) } else { $null }); lines = @($out | Where-Object { $_ -like "TE-DEFAULT *" -or $_ -like "TE-FACE *" } | ForEach-Object { $_ -replace '^(TE-FACE \d+) (own|default) ', '$1 ' }) }   # whether the server wrote a face as its own entry is how it packed the bytes, not a field
}

$report = [ordered]@{ account_a = $AccountA; account_b = $AccountB; checks = $null; completed = $false }
$boxId = $null
try {
    if (-not (Start-LiveViewer -Sandbox $Sandbox -Exe $Exe)) { Write-Output "the viewer did not start"; exit 5 }
    $inWorld = Enter-LiveWorld -Credentials $Credentials -Account $AccountA -LoginUri $loginUri -Start $Start
    if (-not $inWorld) { Write-Output "not in the world"; exit 5 }
    Start-Sleep -Seconds 3
    $me = @((Invoke-LiveApi "observe").self.region_position)
    $before = @((Build @{ action = "state" }).own_objects | ForEach-Object { $_.id })
    $spot = @{ x = [double]$me[0] + 3.0; y = [double]$me[1] + 3.0; z = [double]$me[2] - 0.9 }
    [void](Build @{ action = "create"; x = $spot.x; y = $spot.y; z = $spot.z })
    $box = Wait-LiveUntil { @((Build @{ action = "state" }).own_objects | Where-Object { $before -notcontains $_.id }) | Select-Object -First 1 } 20
    if (-not $box) { Check "1 a box is rezzed" $false "none"; throw "no box" }
    Add-Rezzed ([uint32]$box.local)
    $boxId = [string]$box.id; $local = [uint32]$box.local
    Check "1 account A rezzed a box" $true ("local {0}" -f $local)
    # B sees the box only once the simulator has it settled
    Start-Sleep -Seconds 3

    $r1 = Read-TextureEntry $boxId "read1.txt"
    $r2 = Read-TextureEntry $boxId "read2.txt"
    Check "2 te-capture finds the box (read 1)" ($r1.exit -eq 0 -and $r1.hex) ("exit {0}, {1} hex chars" -f $r1.exit, $(if ($r1.hex) { $r1.hex.Length } else { 0 }))
    Check "2 te-capture finds the box (read 2)" ($r2.exit -eq 0 -and $r2.hex) ("exit {0}" -f $r2.exit)
    Check "2 the two reads, nothing changed between, are the same bytes" ($r1.hex -and $r1.hex -eq $r2.hex) ("read 1 == read 2: {0}" -f ($r1.hex -eq $r2.hex))

    [void](Enter-BuildMode)
    $sel = Select-PanelFaces -Local $local -Faces "0"
    Check "3 Select Face holds face 0 only" ($sel.face_select.select_faces -eq $true -and @($sel.face_select.faces).Count -eq 1 -and @($sel.face_select.faces)[0].face -eq 0) ("local {0}, faces {1}, selected {2}, select_faces {3}" -f $sel.local, $sel.faces, (@($sel.selected) -join ","), $sel.face_select.select_faces)
    $set = Set-PanelField -Field "glow" -Value 0.5
    Check "3 the Texture tab's glow control set to 0.5 reaches the world" $set.saved ($set | ConvertTo-Json -Compress)
    Start-Sleep -Seconds 2

    $r3 = Read-TextureEntry $boxId "read3.txt"
    Check "4 te-capture reads the box after the edit" ($r3.exit -eq 0 -and $r3.hex) ("exit {0}" -f $r3.exit)
    $diff = New-Object System.Collections.Generic.List[string]
    $changedFaces = @()
    if ($r1.lines.Count -eq $r3.lines.Count) {
        for ($i = 0; $i -lt $r1.lines.Count; $i++) {
            if ($r1.lines[$i] -ne $r3.lines[$i]) {
                $changedFaces += $i
                $a = $r1.lines[$i] -split " "; $b = $r3.lines[$i] -split " "
                $fields = @(0..([math]::Min($a.Count, $b.Count) - 1) | Where-Object { $a[$_] -ne $b[$_] } | ForEach-Object { "{0} -> {1}" -f $a[$_], $b[$_] })
                $label = (($r1.lines[$i] -split " ")[0..1]) -join " "
                $diff.Add(("{0}: {1}" -f $label, ($fields -join "; ")))
            }
        }
    }
    Set-Content -LiteralPath (Join-Path $ProofDir "diff.txt") -Value $diff -Encoding utf8
    # line 0 is TE-DEFAULT, line n+1 is face n: only face 0's line may differ, and only in glowByte
    $onlyFace0Glow = ($changedFaces.Count -eq 1 -and $changedFaces[0] -eq 1 -and $diff.Count -eq 1 -and $diff[0] -match "glowByte=0 -> glowByte=127|glowByte=0 -> glowByte=128" -and ($diff[0] -split "; ").Count -eq 1)
    Check "4 only face 0's glow changed between read 1 and read 3" $onlyFace0Glow ($diff -join " | ")
    $report.hex = [ordered]@{ read1 = $r1.hex; read2 = $r2.hex; read3 = $r3.hex }
    $report.differences = @($diff)
} finally {
    $tb = $null
    try { $tb = Invoke-TakeBack -Seconds 30 } catch { Write-LiveNote "take back failed: $($_.Exception.Message)" }
    $report.take_back = $tb
    Check "5 the box is taken back" ($tb -and $tb.ok) ($tb | ConvertTo-Json -Compress)
    Stop-LiveViewer
}
$report.checks = $checks
$report.completed = $true
$report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $ProofDir "proof.json") -Encoding utf8
$failed = @($checks | Where-Object { -not $_.pass }).Count
Write-Output ("te-capture proof: {0} checks, {1} failed" -f $checks.Count, $failed)
if ($failed -eq 0) { exit 0 } else { exit 1 }
