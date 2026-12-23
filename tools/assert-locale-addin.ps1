# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# Checks an export folder for the Windows locale add-in (native\reverie-locale). Exit 1 with the reason when it is wrong.
#   -Os windows  reverie_locale.dll is beside the program, is the committed build (its recorded SHA-256), and the pack
#                names the extension file, without which the engine would not load it
#   -Os linux    neither the library nor the extension file is there
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [ValidateSet("windows", "linux")][string]$Os = "windows"
)
$ErrorActionPreference = "Stop"
$record = Join-Path (Split-Path -Parent $PSScriptRoot) "native\reverie-locale\reverie_locale.dll.sha256"
$want = ((Get-Content -Raw -LiteralPath $record) -split '\s+')[0]
$pck = Join-Path $Path "Reverie.pck"
if (-not (Test-Path -LiteralPath $pck)) { Write-Output "locale add-in: no Reverie.pck in $Path"; exit 1 }
# The engine loads only what its extension list names. That list is a text file in the pack, one path to a line; the path also
# stands elsewhere in the pack (the file's own entry), where no line end follows it.
$text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($pck))
$named = [regex]::IsMatch($text, 'res://native_locale/reverie_locale\.gdextension\r?\n')
$libraries = @(Get-ChildItem -LiteralPath $Path -Recurse -File -Filter "reverie_locale*.dll")
if ($Os -eq "linux") {
    if ($libraries.Count -gt 0 -or $text.Contains("native_locale/reverie_locale.gdextension")) { Write-Output "locale add-in: a Linux export holds it (libraries $($libraries.Count), named in the pack $($text.Contains('native_locale/reverie_locale.gdextension')))"; exit 1 }
    Write-Output "locale add-in: not in this Linux export"
    exit 0
}
$dll = Join-Path $Path "reverie_locale.dll"
if (-not (Test-Path -LiteralPath $dll)) { Write-Output "locale add-in: reverie_locale.dll is missing from $Path"; exit 1 }
if ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $want) { Write-Output "locale add-in: $dll is not the committed build"; exit 1 }
if (-not $named) { Write-Output "locale add-in: the pack's extension list does not name the extension file, so the engine would not load it"; exit 1 }
Write-Output "locale add-in: present, the committed build, named in the pack"
exit 0
