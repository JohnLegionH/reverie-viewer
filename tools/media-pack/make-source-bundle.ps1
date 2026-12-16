# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later
<#
.SYNOPSIS
  Packs the source archives of the libraries inside the video pack into one zip file, unmodified, with a list of each file's name and SHA-512.

.DESCRIPTION
  For every row of video-libraries.tsv the script takes the kept source archive <Name>-<Version>.archive from -SourceFolder, checks its SHA-512
  against the list (the hash VLC's own build recipes name), and stores it in the bundle byte for byte under its original file name: the last part
  of the row's source address (for example ffmpeg-8.1.2.tar.xz). An address with no such name, or two rows with the same name, stop the script. The first entry,
  SOURCES.txt, lists every file as "<sha512>  <name>" (the layout sha512sum -c reads), with the original address of each library in a comment
  line above the list. Nothing is downloaded and no archive is changed.

  The bundle is deterministic: entries are in a fixed order (SOURCES.txt, then the archives by name), stored without compression (the zip's "no compression" level), with one fixed
  time stamp; the same bytes need the same PowerShell and .NET runtime, so the same inputs always give the same bytes.

  -PackVersion is the pack's own version (for example 3.0.24-4), named in SOURCES.txt.
  -SourceFolder holds the kept archives.
  -Out is a new file; an existing file is refused (nothing is overwritten). When any step fails, no file is left behind.

  Exit codes: 0 done; 2 a list problem; 3 a list file, the folder or an archive is missing; 4 an archive does not match its SHA-512; 64 wrong use.

.EXAMPLE
  make-source-bundle.ps1 -PackVersion 3.0.24-4 -SourceFolder <folder of kept archives> -Out <new file>.zip
#>
param(
    [string]$PackVersion,
    [string]$SourceFolder,
    [string]$Out,
    [string]$Libraries = (Join-Path $PSScriptRoot 'video-libraries.tsv')
)

$ErrorActionPreference = 'Stop'
$partial = $null
trap {
    if ($partial -and (Test-Path -LiteralPath $partial)) { try { [System.IO.File]::Delete($partial) } catch { } }   # only the half-written bundle this run created
    [Console]::Error.WriteLine("make-source-bundle: unexpected error: $_"); exit 1
}
foreach ($n in "SourceFolder", "Out", "Libraries") {
    if (-not (Get-Variable -Name $n -ValueOnly)) { continue }
    Set-Variable -Name $n -Value $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath((Get-Variable -Name $n -ValueOnly))
}
function Stop-With([int]$Code, [string]$Message) { [Console]::Error.WriteLine("make-source-bundle: $Message"); exit $Code }

if (-not $PackVersion -or -not $SourceFolder -or -not $Out) { Stop-With 64 '-PackVersion, -SourceFolder and -Out are needed' }
if ($PackVersion -cnotmatch '^[0-9]+(\.[0-9]+)*-[0-9]+$') { Stop-With 64 "-PackVersion looks like 3.0.24-4, not '$PackVersion'" }
if (-not (Test-Path -LiteralPath $Libraries -PathType Leaf)) { Stop-With 3 "the library list is not there: $Libraries" }
if (-not (Test-Path -LiteralPath $SourceFolder -PathType Container)) { Stop-With 3 "the source folder is not there: $SourceFolder" }
if (Test-Path -LiteralPath $Out) { Stop-With 64 "the output file exists already: $Out" }

$libs = New-Object System.Collections.Generic.List[object]
foreach ($line in [System.IO.File]::ReadAllLines($Libraries)) {
    if ($line.Trim().Length -eq 0 -or $line.StartsWith('#')) { continue }
    $f = $line.Split("`t")
    if ($f.Count -ne 7) { Stop-With 2 "a library row needs seven tab separated fields: $line" }
    if ($f[6] -cnotmatch '^[0-9a-f]{128}$') { Stop-With 2 "the source hash of $($f[0]) is not 128 lower case hex digits" }
    if ("$($f[0])-$($f[1])" -cnotmatch '^[A-Za-z0-9._+]+-[A-Za-z0-9._+-]+$') { Stop-With 2 "the name or version of a library is not a plain file name part: $($f[0]) $($f[1])" }
    $original = $f[5].Substring($f[5].LastIndexOf('/') + 1)
    if ($original -cnotmatch '^[A-Za-z0-9][A-Za-z0-9._+-]*$') { Stop-With 2 "the source address of $($f[0]) does not end in a plain file name: $($f[5])" }
    $libs.Add([pscustomobject]@{ Name = $f[0]; Version = $f[1]; Source = $f[5]; Hash = $f[6]; Kept = "$($f[0])-$($f[1]).archive"; File = $original })
}
if ($libs.Count -eq 0) { Stop-With 2 'the library list has no rows' }
$files = [string[]]($libs | ForEach-Object { $_.File })
[Array]::Sort($files, [System.StringComparer]::Ordinal)
if (($files | Select-Object -Unique).Count -ne $files.Count) { Stop-With 2 'two library rows give the same original file name' }
$byFile = @{}
foreach ($l in $libs) { $byFile[$l.File] = $l }

# each archive is read once; the hash is checked on the very bytes that are stored, so the bundle cannot hold bytes other than the ones that matched
$content = @{}
foreach ($name in $files) {
    $path = Join-Path $SourceFolder $byFile[$name].Kept
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { Stop-With 3 "the source archive of $name is not there: $path" }
    $bytes = [System.IO.File]::ReadAllBytes($path)
    $sha = [System.Security.Cryptography.SHA512]::Create()
    try { $got = ([System.BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').ToLowerInvariant() } finally { $sha.Dispose() }
    if ($got -cne $byFile[$name].Hash) { Stop-With 4 "$name does not match its SHA-512 in the list (got $got)" }
    $content[$name] = $bytes
}

$t = New-Object System.Collections.Generic.List[string]
$t.Add("# Source archives of the libraries inside the Reverie video pack $PackVersion (Windows x64).")
$t.Add('# Each file below is stored in this zip exactly as it was kept, unmodified. The SHA-512 is the one the video library list names for it;')
$t.Add('# check the files with:  sha512sum -c SOURCES.txt  (after unpacking). The original address of each source is given for information.')
foreach ($name in $files) { $l = $byFile[$name]; $t.Add("# $($l.Name) $($l.Version): $($l.Source)") }
foreach ($name in $files) { $t.Add("$($byFile[$name].Hash)  $name") }
$t.Add('')
$listBytes = (New-Object System.Text.UTF8Encoding($false)).GetBytes(($t -join "`n"))

Add-Type -AssemblyName System.IO.Compression
$stamp = New-Object System.DateTimeOffset(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
$fs = [System.IO.File]::Open($Out, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
$partial = $Out
try {
    $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create, $false)
    try {
        $e = $zip.CreateEntry('SOURCES.txt', [System.IO.Compression.CompressionLevel]::NoCompression)
        $e.LastWriteTime = $stamp
        $s = $e.Open(); try { $s.Write($listBytes, 0, $listBytes.Length) } finally { $s.Dispose() }
        foreach ($name in $files) {
            $e = $zip.CreateEntry($name, [System.IO.Compression.CompressionLevel]::NoCompression)
            $e.LastWriteTime = $stamp
            $s = $e.Open()
            try { $s.Write($content[$name], 0, $content[$name].Length) } finally { $s.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $fs.Dispose() }
$partial = $null
Write-Output "source bundle: $Out files=$($files.Count) bytes=$((Get-Item -LiteralPath $Out).Length)"
exit 0
