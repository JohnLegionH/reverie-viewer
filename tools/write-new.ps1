# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# write-new.ps1 - dot-sourced by the scripts that write into a build folder (s1.ps1, package.ps1, ship-export.ps1, build-stamp.ps1).
# A build's files are hard-linked into launch folders (test-launch.ps1) and kept copies, so a file is never written into: the new
# contents are written beside it under another name and renamed over it, and every link keeps the old contents.
# The engine's own export needs none of this: it writes the program, the pack and the assemblies as new files.
# Each function throws when it cannot finish; the unfinished file is then still beside the destination.
# =====================================================================================

# Renames the finished file $New over $To (a read-only $To included).
function Move-IntoPlace([string]$New, [string]$To) {
    if (Test-Path -LiteralPath $To) {
        $old = Get-Item -LiteralPath $To -Force
        if ($old.IsReadOnly) { $old.IsReadOnly = $false }
        [IO.File]::Replace($New, $To, [NullString]::Value)
    } else {
        [IO.File]::Move($New, $To)
    }
}

# Copies $From to $To as a new file. The write time of $From is kept, as Copy-Item does.
function Copy-FileNew([string]$From, [string]$To, [string]$Suffix = ".write-new") {
    $new = "$To$Suffix"
    Copy-Item -LiteralPath $From -Destination $new -Force -ErrorAction Stop
    (Get-Item -LiteralPath $new -Force).IsReadOnly = $false   # a read-only source passes the attribute to the copy, which then cannot be renamed over a file
    Move-IntoPlace $new $To
}

# Writes $Text (UTF-8, no byte order mark) to $To as a new file.
function Set-TextNew([string]$To, [string]$Text) {
    $new = "$To.write-new"
    [IO.File]::WriteAllText($new, $Text)
    Move-IntoPlace $new $To
}
