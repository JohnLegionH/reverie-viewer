# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later
<#
.SYNOPSIS
  Makes the optional video pack from an extracted VLC folder, or checks a pack that exists.

.DESCRIPTION
  Build: copies libvlc.dll, libvlccore.dll and the plugins that tools\media-pack\video-plugins.tsv lists as "include" into -Output,
  with the licence text, a source pointer and a list of each plugin's licence. VLC's plugins state their licence as a sentence inside
  the file; every copied plugin must state the LGPL 2.1 or later, and only that. A plugin that states the GPL, both or nothing, a row
  that could leave the plugins folder, a file listed twice, and a missing input all stop the build before anything is written.
  Nothing is deleted: an -Output folder that already holds files is refused.

  Verify (-Verify <pack folder>): every file of a pack must be one the list allows and every plugin must still state the LGPL.

  Libraries inside plugins: tools\media-pack\video-libraries.tsv names each library that sits inside an included plugin, with the notice text it has to
  ship with (a file in tools\media-pack\notices\, its own licence and copyright text kept exactly as its source has it). Every included plugin whose
  list note says it "embeds" something must be named by a library row. The build stops, before writing anything, when a library has no notice file or an
  empty one; the pack then carries each notice byte for byte under LICENSES/third-party/ with a library-licences.tsv, and -Verify compares them again. A library with
  several texts names them all in that column, separated by a semicolon. When a library named FFmpeg is in the pack, NOTICE.txt also carries the credit to the Independent JPEG Group that FFmpeg's own
  licence note asks for.
  -CheckList only reads the two lists and reports problems in them (no VLC folder needed).

  A library inside a plugin (FFmpeg, libvorbis and so on) has its own licence that the plugin's sentence does not cover; the list's
  note names each one, and an "exclude" row keeps out plugins known to hold a GPL library.

  Exit codes: 0 done; 1 an unexpected error; 2 a licence, notice or list problem; 3 an input file or folder is missing; 64 wrong use.
  Build mode writes nothing until every check on the VLC folder has passed. A plugin in the VLC folder that the list has no include row
  for is simply not copied; -Verify is the check that refuses such a file inside a pack.
  With -Zip the pack is also written as a zip (forward slash entry names) and its size and SHA-256 are printed for the pack manifest.

.EXAMPLE
  build-video-pack.ps1 -VlcFolder <extracted vlc> -SourceFolder <extracted vlc source> -Output <new folder> -Zip <new zip file>
#>
param(
    [string]$VlcFolder,
    [string]$SourceFolder,
    [string]$Output,
    [string]$Zip,
    [string]$Verify,
    [string]$List = (Join-Path $PSScriptRoot 'media-pack\video-plugins.tsv'),
    [string]$Libraries = (Join-Path $PSScriptRoot 'media-pack\video-libraries.tsv'),
    [string]$Notices = (Join-Path $PSScriptRoot 'media-pack\notices'),
    [switch]$CheckList
)

$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine("build-video-pack: unexpected error: $_"); exit 1 }
# One meaning for a relative path everywhere: the PowerShell location, as the file cmdlets use it (the .NET file calls use the process folder).
foreach ($n in 'VlcFolder', 'SourceFolder', 'Output', 'Zip', 'Verify', 'List', 'Libraries', 'Notices') {
    $v = Get-Variable -Name $n -ValueOnly
    if ($v) { Set-Variable -Name $n -Value $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($v) }
}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$LgplSentence = 'Licensed under the terms of the GNU Lesser General Public License, version 2.1 or later.'
$GplSentence = 'Licensed under the terms of the GNU General Public License, version 2 or later.'
$Latin1 = [System.Text.Encoding]::GetEncoding(28591)
$Utf8 = New-Object System.Text.UTF8Encoding($false)
$PathPattern = '^[a-z0-9_]+/lib[a-z0-9_]+_plugin\.dll$'

function Stop-With([int]$Code, [string]$Message) {
    [Console]::Error.WriteLine("build-video-pack: $Message")
    exit $Code
}

function Get-StatedLicence([string]$File) {
    $text = $Latin1.GetString([System.IO.File]::ReadAllBytes($File))
    $lgpl = $text.IndexOf($LgplSentence, [StringComparison]::Ordinal) -ge 0
    $gpl = $text.IndexOf($GplSentence, [StringComparison]::Ordinal) -ge 0
    if ($lgpl -and -not $gpl) { return 'LGPL-2.1+' }
    if ($gpl -and -not $lgpl) { return 'GPL-2+' }
    if ($lgpl -and $gpl) { return 'both' }
    return 'none'
}

function Read-PluginList([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { Stop-With 3 "the plugin list is not there: $Path" }
    $pins = @{}
    $rows = New-Object System.Collections.Generic.List[object]
    $seen = @{}
    $problems = New-Object System.Collections.Generic.List[string]
    foreach ($line in [System.IO.File]::ReadAllLines($Path)) {
        if ($line.Trim().Length -eq 0 -or $line.StartsWith('#')) { continue }
        $f = $line.Split("`t")
        if ($line.StartsWith('@')) {
            if ($f.Count -ne 2 -or $f[1].Trim().Length -eq 0) { $problems.Add("bad pin line: $line"); continue }
            $pins[$f[0]] = $f[1].Trim()
            continue
        }
        if ($f.Count -ne 4) { $problems.Add("a row needs four tab separated fields: $line"); continue }
        $p = $f[0]; $status = $f[1]; $licence = $f[2]; $note = $f[3]
        if ($p -cnotmatch $PathPattern) { $problems.Add("not a plugin path under plugins/: $p"); continue }
        if ($seen.ContainsKey($p.ToLowerInvariant())) { $problems.Add("listed twice: $p"); continue }
        $seen[$p.ToLowerInvariant()] = $true
        if ($status -ne 'include' -and $status -ne 'exclude') { $problems.Add("status must be include or exclude: $p"); continue }
        if ($status -eq 'include' -and $licence -ne 'LGPL-2.1+') { $problems.Add("an include row must say LGPL-2.1+: $p"); continue }
        if ($status -eq 'exclude' -and $note.Trim().Length -eq 0) { $problems.Add("an exclude row needs its reason: $p"); continue }
        $rows.Add([pscustomobject]@{ Path = $p; Status = $status; Licence = $licence; Note = $note })
    }
    foreach ($pin in '@version', '@source', '@source-sha256', '@archive', '@archive-sha256') {
        if (-not $pins.ContainsKey($pin)) { $problems.Add("the list does not pin $pin") }
    }
    if ($problems.Count -gt 0) {
        foreach ($m in $problems) { [Console]::Error.WriteLine("build-video-pack: $m") }
        exit 2
    }
    return [pscustomobject]@{ Pins = $pins; Rows = $rows }
}

# The libraries inside the plugins: seven tab separated fields per row (see the list file's head). Problems stop the script with exit 2.
function Read-LibraryList([string]$Path, $Plist) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { Stop-With 3 "the library list is not there: $Path" }
    $rows = New-Object System.Collections.Generic.List[object]
    $problems = New-Object System.Collections.Generic.List[string]
    $names = @{}; $noticeFiles = @{}; $covered = @{}
    $includePaths = @{}
    foreach ($r in $Plist.Rows) { if ($r.Status -eq 'include') { $includePaths[$r.Path] = $r } }
    foreach ($line in [System.IO.File]::ReadAllLines($Path)) {
        if ($line.Trim().Length -eq 0 -or $line.StartsWith('#')) { continue }
        $f = $line.Split("`t")
        if ($f.Count -ne 7) { $problems.Add("a library row needs seven tab separated fields: $line"); continue }
        $name = $f[0]; $notice = $f[3]
        $noticeList = @($notice.Split(';'))
        if ($name.Trim().Length -eq 0 -or $f[1].Trim().Length -eq 0 -or $f[2].Trim().Length -eq 0) { $problems.Add("a library row needs a name, a version and a licence: $line"); continue }
        $badNotice = @($noticeList | Where-Object { $_ -cnotmatch '^[a-z0-9][a-z0-9._-]*\.txt$' })
        if ($badNotice.Count -gt 0) { $problems.Add("not a plain notice file name (lower case letters, digits, dot, hyphen, underscore, ending in .txt; several are separated by ;): $($badNotice[0]) ($name)"); continue }
        if ($names.ContainsKey($name.ToLowerInvariant())) { $problems.Add("library listed twice: $name"); continue }
        $usedTwice = @($noticeList | Where-Object { $noticeFiles.ContainsKey($_) })
        if ($usedTwice.Count -gt 0) { $problems.Add("notice file used by two libraries: $($usedTwice[0])"); continue }
        if (@($noticeList | Select-Object -Unique).Count -ne $noticeList.Count) { $problems.Add("notice file listed twice for $($name): $notice"); continue }
        if ($f[5] -cnotmatch '^https?://[^\s]+$') { $problems.Add("the source address of $name is not an http or https address: $($f[5])"); continue }
        if ($f[6] -cnotmatch '^[0-9a-f]{128}$') { $problems.Add("the source hash of $name is not 128 lower case hex digits (SHA-512)"); continue }
        $plugins = @($f[4].Split(';') | Where-Object { $_.Length -gt 0 })
        if ($plugins.Count -eq 0) { $problems.Add("library $name names no plugin"); continue }
        $bad = $false
        foreach ($pl in $plugins) {
            if (-not $includePaths.ContainsKey($pl)) { $problems.Add("library $name names a plugin the list has no include row for: $pl"); $bad = $true } else { $covered[$pl] = $true }
        }
        if ($bad) { continue }
        $names[$name.ToLowerInvariant()] = $true; foreach ($nf in $noticeList) { $noticeFiles[$nf] = $true }
        $rows.Add([pscustomobject]@{ Name = $name; Version = $f[1]; Licence = $f[2]; Notice = $notice; NoticeFiles = $noticeList; Plugins = ($plugins -join ';'); Source = $f[5]; Hash = $f[6] })
    }
    foreach ($r in $includePaths.Values) {
        if ($r.Note -match '\bembeds\b' -and -not $covered.ContainsKey($r.Path)) { $problems.Add("the list says $($r.Path) embeds libraries, but no library row names that plugin") }
    }
    if ($problems.Count -gt 0) {
        foreach ($m in $problems) { [Console]::Error.WriteLine("build-video-pack: $m") }
        exit 2
    }
    return $rows
}

function New-LibrariesText($Libs) {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("# library`tversion`tlicence`tnotice`tplugins`tsource`tsource sha512")
    foreach ($l in (Sort-Ordinal @($Libs) { $_.Name })) { $lines.Add("$($l.Name)`t$($l.Version)`t$($l.Licence)`t$((@($l.NoticeFiles) | ForEach-Object { "LICENSES/third-party/$_" }) -join ';')`t$($l.Plugins)`t$($l.Source)`t$($l.Hash)") }
    return (($lines -join "`n") + "`n")
}

# The notice files of the libraries that are missing or blank in the repository's notices folder.
function Get-NoticeProblems($Libs, [string]$NoticesDir) {
    foreach ($l in $Libs) {
        foreach ($nf in $l.NoticeFiles) {
            $file = Join-Path $NoticesDir $nf
            if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { "no notice text for $($l.Name): $nf is not in $NoticesDir" }
            elseif ([System.IO.File]::ReadAllText($file).Trim().Length -eq 0) { "the notice text for $($l.Name) is empty: $nf" }
        }
    }
}

# What a library's own licence text asks to be said in the notice that comes with the pack: FFmpeg's licence note asks for the credit to the
# Independent JPEG Group; LAME's licence file asks to "fully acknowledge that you are using LAME, and give a link to our web site", the address it names.
# NOTICE.txt is made with these lines and -Verify refuses a pack whose NOTICE.txt lacks one.
function Get-Acknowledgements($Libs) {
    if (@($Libs | Where-Object { $_.Name -ceq 'FFmpeg' }).Count -gt 0) {
        'This software is based in part on the work of the Independent JPEG Group (parts of FFmpeg''s libavcodec; see LICENSES/third-party/ffmpeg-license.md.txt).'
    }
    foreach ($l in @($Libs | Where-Object { $_.Name -ceq 'LAME' })) {
        "This software uses LAME $($l.Version), an MP3 codec library inside FFmpeg's libavcodec. LAME's web site: http://www.mp3dev.org (see LICENSES/third-party/lame-license.txt)."
    }
}

# Items in ordinal order of a text key, not the machine's culture: the lists written into the pack come out the same on every machine.
function Sort-Ordinal([object[]]$Items, [scriptblock]$Key) {
    $keys = [string[]]@($Items | ForEach-Object { [string](& $Key) })
    $copy = [object[]]@($Items)
    [Array]::Sort($keys, $copy, [System.StringComparer]::Ordinal)
    return $copy
}

function Get-RelativeFiles([string]$Folder) {
    $root = (Resolve-Path -LiteralPath $Folder).ProviderPath.TrimEnd('\')
    $items = Get-ChildItem -LiteralPath $root -Recurse -Force -File
    $names = foreach ($i in $items) { $i.FullName.Substring($root.Length + 1).Replace('\', '/') }
    # Ordinal order, not the machine's culture, so the zip lists its entries the same way on every machine.
    $sorted = [string[]]@($names)
    [Array]::Sort($sorted, [System.StringComparer]::Ordinal)
    return $sorted
}

function New-LicencesText($Plist) {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("# plugin`tlicence`tnote")
    foreach ($row in (Sort-Ordinal @($Plist.Rows | Where-Object { $_.Status -eq 'include' }) { $_.Path })) { $lines.Add("plugins/$($row.Path)`t$($row.Licence)`t$($row.Note)") }
    return (($lines -join "`n") + "`n")
}

# Checks a pack folder against the list; returns the problems found.
function Test-Pack([string]$Folder, $Plist, $Libs, [string]$NoticesDir) {
    $problems = New-Object System.Collections.Generic.List[string]
    $allowedTop = @('libvlc.dll', 'libvlccore.dll', 'NOTICE.txt', 'SOURCE.txt', 'plugin-licences.tsv', 'LICENSES/COPYING.LIB')
    if (@($Libs).Count -gt 0) { $allowedTop += 'library-licences.tsv'; foreach ($l in $Libs) { foreach ($nf in $l.NoticeFiles) { $allowedTop += "LICENSES/third-party/$nf" } } }
    $byPath = @{}
    foreach ($r in $Plist.Rows) { $byPath[$r.Path.ToLowerInvariant()] = $r }
    $files = Get-RelativeFiles $Folder
    foreach ($link in (Get-ChildItem -LiteralPath $Folder -Recurse -Force | Where-Object { $_.Attributes -band [System.IO.FileAttributes]::ReparsePoint })) { $problems.Add("a link, not a file: $($link.Name)") }
    foreach ($need in 'libvlc.dll', 'libvlccore.dll') {
        if ($files -cnotcontains $need) { $problems.Add("missing from the pack: $need") }
    }
    foreach ($rel in $files) {
        if ($rel.StartsWith('plugins/')) {
            $p = $rel.Substring(8)
            if ($p -cnotmatch $PathPattern) { $problems.Add("not a plugin file: $p"); continue }
            $row = $byPath[$p.ToLowerInvariant()]
            if ($null -eq $row) { $problems.Add("not on the list: $p"); continue }
            if ($row.Status -ne 'include') { $problems.Add("the list excludes it: $p"); continue }
            $stated = Get-StatedLicence (Join-Path $Folder $rel)
            if ($stated -ne 'LGPL-2.1+') { $problems.Add("states $stated, not the LGPL 2.1 or later: $p") }
        }
        elseif ($allowedTop -cnotcontains $rel) {
            $problems.Add("not part of a pack: $rel")
        }
    }
    if ($files -ccontains 'libvlccore.dll' -and (Get-StatedLicence (Join-Path $Folder 'libvlccore.dll')) -ne 'LGPL-2.1+') { $problems.Add('libvlccore.dll does not state the LGPL 2.1 or later') }
    if ($files -ccontains 'plugin-licences.tsv' -and [System.IO.File]::ReadAllText((Join-Path $Folder 'plugin-licences.tsv')) -cne (New-LicencesText $Plist)) { $problems.Add('plugin-licences.tsv is not the list the pack was made from') }
    foreach ($l in $Libs) {
      foreach ($nf in $l.NoticeFiles) {
        $rel = "LICENSES/third-party/$nf"
        $inPack = Join-Path $Folder $rel.Replace('/', '\')
        $inRepo = Join-Path $NoticesDir $nf
        if ($files -cnotcontains $rel) { $problems.Add("missing from the pack: $rel ($($l.Name))"); continue }
        if (-not (Test-Path -LiteralPath $inRepo -PathType Leaf)) { $problems.Add("no notice text for $($l.Name) to compare with: $nf"); continue }
        if ([System.IO.File]::ReadAllText($inPack).Trim().Length -eq 0) { $problems.Add("the notice text for $($l.Name) in the pack is empty: $rel"); continue }
        if ((Get-FileHash -LiteralPath $inPack -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $inRepo -Algorithm SHA256).Hash) { $problems.Add("$rel is not the notice text of $($l.Name) as the repository has it") }
      }
    }
    if ($files -ccontains 'NOTICE.txt') {
        $noticeText = [System.IO.File]::ReadAllText((Join-Path $Folder 'NOTICE.txt'))
        foreach ($line in (Get-Acknowledgements $Libs)) {
            if (-not $noticeText.Contains($line)) { $problems.Add("NOTICE.txt lacks the acknowledgement a library's licence asks for: $line") }
        }
    }
    if (@($Libs).Count -gt 0 -and $files -cnotcontains 'library-licences.tsv') { $problems.Add('missing from the pack: library-licences.tsv') }
    if (@($Libs).Count -gt 0 -and $files -ccontains 'library-licences.tsv' -and [System.IO.File]::ReadAllText((Join-Path $Folder 'library-licences.tsv')) -cne (New-LibrariesText $Libs)) { $problems.Add('library-licences.tsv is not the list the pack was made from') }
    return $problems
}

if (-not (Test-Path -LiteralPath $List -PathType Leaf) -and $Verify) { Stop-With 3 "the plugin list is not there: $List" }

if ($CheckList) {
    $plist = Read-PluginList $List
    $libs = @(Read-LibraryList $Libraries $plist)
    Write-Output "lists ok: $($plist.Rows.Count) plugin rows, $($libs.Count) libraries"
    exit 0
}

if ($Verify) {
    if (-not (Test-Path -LiteralPath $Verify -PathType Container)) { Stop-With 3 "no pack folder: $Verify" }
    $plist = Read-PluginList $List
    $libs = @(Read-LibraryList $Libraries $plist)
    $problems = Test-Pack $Verify $plist $libs $Notices
    if ($problems.Count -gt 0) {
        foreach ($m in $problems) { [Console]::Error.WriteLine("build-video-pack: $m") }
        exit 2
    }
    Write-Output "pack ok: $Verify"
    exit 0
}

if (-not $VlcFolder -or -not $SourceFolder -or -not $Output) { Stop-With 64 'give -VlcFolder, -SourceFolder and -Output (or -Verify <pack folder>)' }
if ((Test-Path -LiteralPath $Output) -and (Get-ChildItem -LiteralPath $Output -Force | Select-Object -First 1)) { Stop-With 64 "the output folder already holds files and is left alone: $Output" }
if ($Zip -and (Test-Path -LiteralPath $Zip)) { Stop-With 64 "the zip already exists and is left alone: $Zip" }
if ($Zip -and -not (Test-Path -LiteralPath (Split-Path -Parent $Zip) -PathType Container)) { Stop-With 64 "the folder for the zip is not there: $(Split-Path -Parent $Zip)" }

$plist = Read-PluginList $List
$libs = @(Read-LibraryList $Libraries $plist)
$vlcPlugins = Join-Path $VlcFolder 'plugins'
foreach ($need in @((Join-Path $VlcFolder 'libvlc.dll'), (Join-Path $VlcFolder 'libvlccore.dll'), (Join-Path $SourceFolder 'COPYING.LIB'))) {
    if (-not (Test-Path -LiteralPath $need -PathType Leaf)) { Stop-With 3 "missing: $need" }
}
$version = (Get-Item -LiteralPath (Join-Path $VlcFolder 'libvlc.dll')).VersionInfo.FileVersion
if ($version -and $version -ne $plist.Pins['@version']) { Stop-With 2 "libvlc.dll is version $version, the list was read against $($plist.Pins['@version'])" }
$includes = @($plist.Rows | Where-Object { $_.Status -eq 'include' })
$missing = @($includes | Where-Object { -not (Test-Path -LiteralPath (Join-Path $vlcPlugins $_.Path) -PathType Leaf) })
if ($missing.Count -gt 0) {
    foreach ($m in $missing) { [Console]::Error.WriteLine("build-video-pack: listed but not in the VLC folder: $($m.Path)") }
    exit 3
}
$bad = 0
$coreStated = Get-StatedLicence (Join-Path $VlcFolder 'libvlccore.dll')
if ($coreStated -ne 'LGPL-2.1+') {
    [Console]::Error.WriteLine("build-video-pack: states $coreStated, not the LGPL 2.1 or later: libvlccore.dll")
    $bad++
}
foreach ($row in $includes) {
    $stated = Get-StatedLicence (Join-Path $vlcPlugins $row.Path)
    if ($stated -ne 'LGPL-2.1+') {
        [Console]::Error.WriteLine("build-video-pack: states $stated, not the LGPL 2.1 or later: $($row.Path)")
        $bad++
    }
}
if ($bad -gt 0) { exit 2 }
$noticeProblems = @(Get-NoticeProblems $libs $Notices)
if ($noticeProblems.Count -gt 0) {
    foreach ($m in $noticeProblems) { [Console]::Error.WriteLine("build-video-pack: $m") }
    exit 2
}

# Everything checked; now write.
New-Item -ItemType Directory -Force -Path $Output | Out-Null
Copy-Item -LiteralPath (Join-Path $VlcFolder 'libvlc.dll') -Destination $Output
Copy-Item -LiteralPath (Join-Path $VlcFolder 'libvlccore.dll') -Destination $Output
foreach ($row in $includes) {
    $to = Join-Path (Join-Path $Output 'plugins') $row.Path.Replace('/', '\')
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $to) | Out-Null
    Copy-Item -LiteralPath (Join-Path $vlcPlugins $row.Path) -Destination $to
}
New-Item -ItemType Directory -Force -Path (Join-Path $Output 'LICENSES') | Out-Null
Copy-Item -LiteralPath (Join-Path $SourceFolder 'COPYING.LIB') -Destination (Join-Path $Output 'LICENSES\COPYING.LIB')

if ($libs.Count -gt 0) {
    New-Item -ItemType Directory -Force -Path (Join-Path $Output 'LICENSES\third-party') | Out-Null
    foreach ($l in $libs) { foreach ($nf in $l.NoticeFiles) { Copy-Item -LiteralPath (Join-Path $Notices $nf) -Destination (Join-Path $Output "LICENSES\third-party\$nf") } }
    [System.IO.File]::WriteAllText((Join-Path $Output 'library-licences.tsv'), (New-LibrariesText $libs), $Utf8)
}

$pins = $plist.Pins
$sourceText = @(
    "This pack holds unmodified files of VLC media player $($pins['@version']): libvlc.dll, libvlccore.dll and the plugins named in plugin-licences.tsv.",
    "They are taken from VideoLAN's own Windows x64 release:",
    "  archive  $($pins['@archive'])",
    "  sha256   $($pins['@archive-sha256'])",
    "The source code of exactly this release is VideoLAN's:",
    "  source   $($pins['@source'])",
    "  sha256   $($pins['@source-sha256'])",
    ''
) -join "`n"
[System.IO.File]::WriteAllText((Join-Path $Output 'SOURCE.txt'), $sourceText, $Utf8)

$noticeLines = @(
    "Video pack: libvlc $($pins['@version'])",
    '',
    'VideoLAN publishes libvlc and libvlccore under the GNU Lesser General Public License, version 2.1 or later (the licence text is',
    'LICENSES/COPYING.LIB), and VLC''s own code in each plugin here under the same licence: each plugin file states it, and the pack is',
    'built only from plugins that do. They are separate files: you may replace them with a build of the same source made from the',
    'release named in SOURCE.txt.',
    '',
    'A plugin can contain libraries that keep their own licences (for example FFmpeg inside the avcodec plugin). plugin-licences.tsv',
    'gives each plugin''s own licence and a note on the libraries that were identified in it; the note may not be complete.',
    ''
)
if ($libs.Count -gt 0) {
    $noticeLines += @(
        'library-licences.tsv names each library inside the included plugins with its version, licence and the address and SHA-512 of its source, and',
        'LICENSES/third-party/ holds the licence and copyright text of each of them, as the library''s source has it.',
        ''
    )
}
# FFmpeg's own licence file asks for the IJG credit when only executables are distributed (three libavcodec files come from the IJG's libjpeg),
# and LAME's licence file asks to be acknowledged with a link
foreach ($line in (Get-Acknowledgements $libs)) { $noticeLines += @($line, '') }
$noticeText = $noticeLines -join "`n"
[System.IO.File]::WriteAllText((Join-Path $Output 'NOTICE.txt'), $noticeText, $Utf8)

[System.IO.File]::WriteAllText((Join-Path $Output 'plugin-licences.tsv'), (New-LicencesText $plist), $Utf8)

$problems = Test-Pack $Output $plist $libs $Notices
if ($problems.Count -gt 0) {
    foreach ($m in $problems) { [Console]::Error.WriteLine("build-video-pack: the finished pack fails its own check: $m") }
    exit 2
}

$files = Get-RelativeFiles $Output
$total = 0L
foreach ($rel in $files) { $total += (Get-Item -LiteralPath (Join-Path $Output $rel.Replace('/', '\'))).Length }
Write-Output "pack folder: $Output  files=$($files.Count) uncompressed=$total"

if ($Zip) {
    $archive = [System.IO.Compression.ZipFile]::Open($Zip, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        # The same inputs give the same zip byte for byte, in any folder and at any time: entries in ordinal order (Get-RelativeFiles) and
        # one fixed time stamp on every entry, instead of the file's own time (the files the build writes itself carry the build time).
        $entryTime = New-Object System.DateTimeOffset(2000, 1, 1, 0, 0, 0, [System.TimeSpan]::Zero)
        foreach ($rel in $files) {
            $entry = $archive.CreateEntry($rel, [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $entryTime
            $in = [System.IO.File]::OpenRead((Join-Path $Output $rel.Replace('/', '\')))
            try {
                $out = $entry.Open()
                try { $in.CopyTo($out) } finally { $out.Dispose() }
            }
            finally { $in.Dispose() }
        }
    }
    finally { $archive.Dispose() }
    $length = (Get-Item -LiteralPath $Zip).Length
    $hash = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Output "zip: $Zip bytes=$length sha256=$hash"
}
exit 0
