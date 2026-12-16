# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later
<#
.SYNOPSIS
  Writes the source offer that goes beside the video pack in a release, from the two lists the pack is built from.

.DESCRIPTION
  The text says that every source archive it names is in the same release as the pack. It names VLC's own source archive (file name and SHA-256,
  as pinned in video-plugins.tsv) and the bundle that holds the libraries' source archives (made by make-source-bundle.ps1). For each library
  that sits inside an included plugin it gives the version, license, the file name inside the bundle and its SHA-512 (as listed in
  video-libraries.tsv); the original source address stays in the text, marked as information. Nothing is downloaded: the text is made from the
  lists alone, so it cannot say something the lists do not. The output is UTF-8 without a byte order mark, with LF line ends, and the
  same lists always give the same bytes.

  -PackVersion is the pack's own version (for example 3.0.24-4), used in the heading and in the file name of the pack zip.
  -Out is a new file; an existing file is refused (nothing is overwritten).
  -SourceArchive is the file name the VLC source archive has in the release (default: the name in the list's @source address).
  -BundleName is the file name the library source bundle has in the release (default: video-pack-library-sources-<PackVersion>.zip).

  Exit codes: 0 done; 2 a list problem; 3 a list file is missing; 64 wrong use.

.EXAMPLE
  make-source-offer.ps1 -PackVersion 3.0.24-4 -Out <new file>.txt
#>
param(
    [string]$PackVersion,
    [string]$Out,
    [string]$SourceArchive,
    [string]$BundleName,
    [string]$List = (Join-Path $PSScriptRoot 'video-plugins.tsv'),
    [string]$Libraries = (Join-Path $PSScriptRoot 'video-libraries.tsv')
)

$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine("make-source-offer: unexpected error: $_"); exit 1 }
foreach ($n in "Out", "List", "Libraries") {
    if (-not (Get-Variable -Name $n -ValueOnly)) { continue }
    Set-Variable -Name $n -Value $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath((Get-Variable -Name $n -ValueOnly))
}
function Stop-With([int]$Code, [string]$Message) { [Console]::Error.WriteLine("make-source-offer: $Message"); exit $Code }

if (-not $PackVersion -or -not $Out) { Stop-With 64 '-PackVersion and -Out are needed' }
if ($PackVersion -cnotmatch '^[0-9]+(\.[0-9]+)*-[0-9]+$') { Stop-With 64 "-PackVersion looks like 3.0.24-4, not '$PackVersion'" }
foreach ($f in $List, $Libraries) { if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { Stop-With 3 "a list file is not there: $f" } }
if (Test-Path -LiteralPath $Out) { Stop-With 64 "the output file exists already: $Out" }

$pins = @{}
foreach ($line in [System.IO.File]::ReadAllLines($List)) {
    if ($line.StartsWith('@')) { $p = $line.Substring(1).Split("`t"); if ($p.Count -eq 2) { $pins[$p[0]] = $p[1] } }
}
foreach ($k in 'version', 'source', 'source-sha256', 'archive', 'archive-sha256') { if (-not $pins.ContainsKey($k)) { Stop-With 2 "the plugin list has no @$k line" } }
if ($pins['source-sha256'] -cnotmatch '^[0-9a-f]{64}$') { Stop-With 2 'the plugin list @source-sha256 is not 64 lower case hex digits' }
if (-not $SourceArchive) { $SourceArchive = [System.IO.Path]::GetFileName(([uri]$pins['source']).AbsolutePath) }
if (-not $BundleName) { $BundleName = "video-pack-library-sources-$PackVersion.zip" }

$libs = New-Object System.Collections.Generic.List[object]
foreach ($line in [System.IO.File]::ReadAllLines($Libraries)) {
    if ($line.Trim().Length -eq 0 -or $line.StartsWith('#')) { continue }
    $f = $line.Split("`t")
    if ($f.Count -ne 7) { Stop-With 2 "a library row needs seven tab separated fields: $line" }
    if ($f[6] -cnotmatch '^[0-9a-f]{128}$') { Stop-With 2 "the source hash of $($f[0]) is not 128 lower case hex digits" }
    $original = $f[5].Substring($f[5].LastIndexOf('/') + 1)
    if ($original -cnotmatch '^[A-Za-z0-9][A-Za-z0-9._+-]*$') { Stop-With 2 "the source address of $($f[0]) does not end in a plain file name: $($f[5])" }
    $libs.Add([pscustomobject]@{ Name = $f[0]; Version = $f[1]; Licence = $f[2]; Source = $f[5]; Hash = $f[6]; File = $original })
}
if (($libs | ForEach-Object { $_.File } | Select-Object -Unique).Count -ne $libs.Count) { Stop-With 2 'two library rows give the same original file name' }
if ($libs.Count -eq 0) { Stop-With 2 'the library list has no rows' }

$t = New-Object System.Collections.Generic.List[string]
$t.Add("Source code for the Reverie video pack $PackVersion (Windows x64)")
$t.Add('')
$t.Add("The video pack holds unmodified files of VLC media player $($pins['version']) for Windows x64: libvlc.dll, libvlccore.dll and the plugins")
$t.Add('named in plugin-licences.tsv inside the pack, with the license texts under LICENSES/ and the list of libraries in library-licences.tsv.')
$t.Add('This page says where the source code of those files is.')
$t.Add('')
$t.Add("Every source archive named here is in the same release as the pack: VLC's source archive $SourceArchive and the library bundle $BundleName.")
$t.Add('')
$t.Add("1. VLC media player $($pins['version'])")
$t.Add('')
$t.Add("The source code of exactly this release is the archive $SourceArchive, in the same release as the pack.")
$t.Add("  file     $SourceArchive")
$t.Add("  sha256   $($pins['source-sha256'])")
$t.Add("  origin   $($pins['source'])   (for information)")
$t.Add('')
$t.Add("The pack's files are taken from VideoLAN's own Windows x64 release:")
$t.Add("  archive  $($pins['archive'])")
$t.Add("  sha256   $($pins['archive-sha256'])")
$t.Add('')
$t.Add('2. Libraries inside the plugins')
$t.Add('')
$t.Add("Some plugins contain libraries that keep their own licenses. The source files of all $($libs.Count) of them are in the same release, in one zip file, $BundleName.")
$t.Add('Each file is stored unmodified under its original file name, the last part of its original address, given below. The zip also holds SOURCES.txt, which lists every file with its SHA-512; after unpacking,')
$t.Add('"sha512sum -c SOURCES.txt" checks them. Each library is listed here with its version, the license its own files state, the file name in the bundle and the')
$t.Add("SHA-512 of that file, which is the one VLC $($pins['version'])'s own build recipes name for the source file. If you fetch a file from its original address instead, check it")
$t.Add('against the SHA-512 before you use it. Each library''s own licence and copyright text is in the pack under LICENSES/third-party/.')
$t.Add('Whether the Windows release was built from exactly these versions has not been confirmed: the shipped binaries carry no version strings that settle it.')
$t.Add("The original source address of each library is given for information. The addresses of LAME and libgsm no longer answer; VLC's recipes fall back to")
$t.Add('VideoLAN''s contrib mirror (http://downloads.videolan.org/pub/contrib/<name>/<file>), which holds the same file, with the same SHA-512.')
$t.Add('')
foreach ($l in $libs) {
    $t.Add("$($l.Name) $($l.Version) ($($l.Licence))")
    $t.Add("  file     $($l.File)   (in $BundleName)")
    $t.Add("  sha512   $($l.Hash)")
    $t.Add("  address  $($l.Source)   (for information)")
}
$t.Add('')

$text = ($t -join "`n")
[System.IO.File]::WriteAllText($Out, $text, (New-Object System.Text.UTF8Encoding($false)))
Write-Output "source offer: $Out libraries=$($libs.Count) bytes=$((Get-Item -LiteralPath $Out).Length)"
exit 0
