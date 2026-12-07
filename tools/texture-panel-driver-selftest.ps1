# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# Offline self-test of tools\texture-panel-driver.ps1's reading functions (no viewer, no login): powershell -NoProfile -File <repo>\tools\texture-panel-driver-selftest.ps1. Exit 0 when every case passes.
. (Join-Path $PSScriptRoot "texture-panel-lib.ps1")
$st = [pscustomobject]@{ face = [pscustomobject]@{ glow = 0.5; repeats = @(2, 3); offset = @(0.1, -0.2); rotation = 45; colour = @(1, 1, 1, 0.75) } }
$ok = $true
function T($n, $got, $want) { if ([math]::Abs($got - $want) -gt 1e-9) { $script:ok = $false; "FAIL $n got $got want $want" } else { "ok   $n" } }
T glow (Get-PanelFaceReading $st "glow") 0.5
T scale_u (Get-PanelFaceReading $st "scale_u") 2
T scale_v (Get-PanelFaceReading $st "scale_v") 3
T offset_u (Get-PanelFaceReading $st "offset_u") 0.1
T offset_v (Get-PanelFaceReading $st "offset_v") -0.2
T rotation (Get-PanelFaceReading $st "texture_rotation") 45
T transparency (Get-PanelFaceReading $st "transparency") 25
if ($null -ne (Get-PanelFaceReading $st "nonsense")) { $ok = $false; "FAIL unknown field" } else { "ok   unknown field is null" }
if ($null -ne (Get-PanelFaceReading ([pscustomobject]@{ face = $null }) "glow")) { $ok = $false; "FAIL no face" } else { "ok   no shown face is null" }
"selftest ok=$ok"; if ($ok) { exit 0 } else { exit 1 }
