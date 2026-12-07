# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# texture-panel-lib.ps1 - the functions of tools	exture-panel-driver.ps1 (select faces, set a Texture tab field by its control name and wait for the
# world to show it, read a field's value from the edit state). Dot-source it after tools\live-driver.ps1; it has no parameters, so it changes no variable of the caller.

# Where each field's value shows in the edit command's state ("face" of the shown face), and how to read it there.
$script:PanelFields = [ordered]@{
    glow             = { param($f) [double]$f.glow }
    scale_u          = { param($f) [double]@($f.repeats)[0] }
    scale_v          = { param($f) [double]@($f.repeats)[1] }
    offset_u         = { param($f) [double]@($f.offset)[0] }
    offset_v         = { param($f) [double]@($f.offset)[1] }
    texture_rotation = { param($f) [double]$f.rotation }
    transparency     = { param($f) [math]::Round((1 - [double]@($f.colour)[3]) * 100, 4) }
}

# The value the world shows for a field on the shown face, from an edit state answer; $null when the state has no shown face or the field is unknown.
function Get-PanelFaceReading($State, [string]$Field) {
    if (-not $State -or -not $State.face -or -not $script:PanelFields.Contains($Field)) { return $null }
    return & $script:PanelFields[$Field] $State.face
}

# How far a shown value may sit from the one set: the panel's own step for the field (a number field rounds to its step).
function Get-PanelTolerance([string]$Field) {
    switch ($Field) { "glow" { 0.0051 } "offset_u" { 0.00051 } "offset_v" { 0.00051 } "texture_rotation" { 0.051 } "transparency" { 0.51 } default { 0.0051 } }
}

function Select-PanelFaces([uint32]$Local, [string]$Faces) {
    $s = Invoke-LiveApi "edit" @{ action = "select"; text = "$Local" }
    $f = Invoke-LiveApi "edit" @{ action = "face_select"; text = $Faces }
    return [ordered]@{ local = $Local; faces = $Faces; selected = @($s.selection); face_select = $f }
}

# Sets one field on the selected faces and waits for the world to show it. Answers field, value, set (the panel took the name), shown
# (what the world shows now), saved (shown is within the panel's step of value).
function Set-PanelField([string]$Field, [double]$Value, [double]$Seconds = 15) {
    $set = Invoke-LiveApi "edit" @{ action = "face_field"; text = $Field; x = $Value }
    $tol = Get-PanelTolerance $Field
    $shown = $null
    $hit = Wait-LiveUntil { $st = Invoke-LiveApi "edit" @{ action = "state" }; $v = Get-PanelFaceReading $st $Field; if ($null -ne $v) { $script:lastShown = $v }; if ($null -ne $v -and [math]::Abs($v - $Value) -le $tol) { $v } } $Seconds
    $shown = if ($null -ne $hit) { $hit } else { $script:lastShown }
    return [ordered]@{ field = $Field; value = $Value; set = [bool]$set; shown = $shown; saved = ($null -ne $hit) }
}

function Enter-BuildMode {
    $st = Invoke-LiveApi "edit" @{ action = "state" }
    if (-not $st.build_mode) { [void](Invoke-LiveApi "edit" @{ action = "toggle" }) }
    [void](Invoke-LiveApi "edit" @{ action = "tool"; text = "edit" })
    return Wait-LiveUntil { $s = Invoke-LiveApi "edit" @{ action = "state" }; if ($s -and $s.build_mode) { $s } } 5
}
