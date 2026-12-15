# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# add-media-helper.ps1 - the one step that puts the media helper into an export, used by the shipping export (s1.ps1) and by the
# release packages (package.ps1), so the two cannot differ.
# The helper (host\Viewer.MediaHelper) is built as a Release for the export's system and its four files go into the export's runtime folder
# (data_Viewer.Godot_*), where it runs on the export's own .NET runtime and brings none. core\Viewer.Core\Media\Helper\ShippedMediaHelper.cs
# names the same four files. Nothing of the video engine goes in.
#   -Repo         the checkout
#   -DataFolder   the export's runtime folder (data_Viewer.Godot_*)
#   -Rid          the .NET runtime id of the export (win-x64, linux-x64, linux-arm64)
#   -Os           windows or linux
#   -WorkFolder   where the helper is built (a folder of its own)
#   -Test         build nothing: only check that -DataFolder holds the four files
# Exit: 0 the four files are in the folder; 1 the helper did not build, a file is missing, or the folder is not there.
# =====================================================================================
param(
    [Parameter(Mandatory = $true)][string]$Repo,
    [Parameter(Mandatory = $true)][string]$DataFolder,
    [string]$Rid = "win-x64",
    [string]$Os = "windows",
    [string]$WorkFolder = "",
    [switch]$Test
)
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "write-new.ps1")
$helperFiles = if ($Os -eq "windows") { @("Viewer.MediaHelper.exe", "Viewer.MediaHelper.dll", "Viewer.MediaHelper.deps.json", "Viewer.MediaHelper.runtimeconfig.json") } else { @("Viewer.MediaHelper", "Viewer.MediaHelper.dll", "Viewer.MediaHelper.deps.json", "Viewer.MediaHelper.runtimeconfig.json") }
if (-not (Test-Path -LiteralPath $DataFolder -PathType Container)) { Write-Output "add-media-helper: no runtime folder at $DataFolder"; exit 1 }
if (-not $Test) {
    if (-not $WorkFolder) { Write-Output "add-media-helper: -WorkFolder is needed to build the helper"; exit 1 }
    $ErrorActionPreference = "Continue"
    $log = & dotnet publish (Join-Path $Repo "host\Viewer.MediaHelper\Viewer.MediaHelper.csproj") -c Release -r $Rid --self-contained true -nodeReuse:false -p:UseSharedCompilation=false -o $WorkFolder 2>&1
    $exit = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
    if ($exit -ne 0) { $log | Select-Object -Last 20 | ForEach-Object { Write-Output "    $_" }; Write-Output "add-media-helper: the media helper did not build for $Rid (exit $exit)"; exit 1 }
    foreach ($file in $helperFiles) {
        $from = Join-Path $WorkFolder $file
        if (-not (Test-Path -LiteralPath $from)) { Write-Output "add-media-helper: the build holds no $file"; exit 1 }
        Copy-FileNew $from (Join-Path $DataFolder $file)
    }
}
$missing = @($helperFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $DataFolder $_)) })
if ($missing.Count -gt 0) { Write-Output ("add-media-helper: missing from {0}: {1}" -f $DataFolder, ($missing -join ", ")); exit 1 }
$bytes = ($helperFiles | ForEach-Object { (Get-Item -LiteralPath (Join-Path $DataFolder $_)).Length } | Measure-Object -Sum).Sum
Write-Output ("helper  {0}  4 files, {1:N0} bytes, in {2}" -f $Rid, $bytes, (Split-Path -Leaf $DataFolder))
exit 0
