# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# texture-panel-driver.ps1 - sets Texture tab fields on a prim, in a test viewer, through the panel's own named controls.
#
# It selects the prim, turns Select Face on for the named faces and sets each field by its control name (glow, scale_u, scale_v,
# offset_u, offset_v, texture_rotation, transparency): the automation's edit command (face_select, face_field) sets the number field,
# so the panel's change handler runs and the edit goes out as a person's edit does. No key is pressed and nothing is dragged. It then waits
# until the world, as the simulator last told it, shows the new value on the face (the server's reply is the proof the save went out),
# and prints what it did as JSON.
#
# Used as a script:
#   powershell -NoProfile -File <repo>\tools\texture-panel-driver.ps1 -Sandbox <new folder> -Credentials <accounts file> -Account <alias>
#       -GridInfoUrl <get_grid_info URL> -Start <start location> -Local <prim local id> -Face 0 -Field glow -Value 0.5 [-Exe <development export>]
# which starts the viewer, logs in, makes the edit and logs out. The caller holds the claims (an avatar claim on the account and a
# live-test claim on the region; tools\claim-guard.ps1 checks them).
#
# A live check that already has a viewer in the world dot-sources tools	exture-panel-lib.ps1 instead (tools\live-driver.ps1 loaded):
#   Select-PanelFaces -Local 12 -Faces 0          Set-PanelField -Local 12 -Field glow -Value 0.5       (both answer an object, see below)
#   Get-PanelFaceReading -State <edit state> -Field glow                                              the number the world shows for a field
# =====================================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Sandbox,
    [string]$Credentials = "",
    [string]$Account = "",
    [string]$GridInfoUrl = "",
    [string]$Start = "",
    [uint32]$Local = 0,
    [string]$Face = "0",
    [string]$Field = "glow",
    [double]$Value = 0,
    [string]$Exe = ""
)

# ---- script mode ----
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "live-driver.ps1")
. (Join-Path $PSScriptRoot "texture-panel-lib.ps1")
if (-not $Exe) { $Exe = Join-Path (Split-Path -Parent $PSScriptRoot) "host\Viewer.Godot\build\dev\Reverie.console.exe" }
$problems = @()
if ($Local -eq 0) { $problems += "-Local (the prim's local id) is required" }
if (-not $script:PanelFields.Contains($Field)) { $problems += "-Field must be one of: $($script:PanelFields.Keys -join ', ')" }
foreach ($p in @($Credentials)) { if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { $problems += "-Credentials is not a file" } }
$loginUri = $null
try { $loginUri = ([xml](Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 $GridInfoUrl).Content).gridinfo.login } catch { }
if (-not $loginUri) { $problems += "the grid's get_grid_info did not answer with a login URI" }
if ($problems.Count -gt 0) { $problems | ForEach-Object { Write-Output "BLOCKED: $_" }; exit 3 }
if (-not $env:NV_CHARACTER_DIR) { $env:NV_CHARACTER_DIR = Join-Path (Split-Path -Parent $PSScriptRoot) "vendor\second-life-character" }
$result = $null
try {
    if (-not (Start-LiveViewer -Sandbox $Sandbox -Exe $Exe)) { Write-Output "the viewer did not start"; exit 5 }
    if (-not (Enter-LiveWorld -Credentials $Credentials -Account $Account -LoginUri $loginUri -Start $Start)) { Write-Output "not in the world"; exit 5 }
    [void](Enter-BuildMode)
    $sel = Select-PanelFaces -Local $Local -Faces $Face
    $set = Set-PanelField -Field $Field -Value $Value
    $result = [ordered]@{ selection = $sel; edit = $set }
    $result | ConvertTo-Json -Depth 6
} finally { Stop-LiveViewer }
if ($result -and $result.edit.saved) { exit 0 } else { exit 1 }
