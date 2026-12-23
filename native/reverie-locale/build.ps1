# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# Builds reverie_locale.dll (Windows x64) from reverie_locale.c and records its SHA-256. The built file and the hash are
# committed, so building the viewer needs no C compiler; run this only after changing the source.
# Needs LLVM (clang and lld) and the Visual Studio C++ build tools with a Windows SDK. The build is reproducible: the
# same source and tools give the same bytes (/Brepro, no debug information, no C runtime).
#   -OutDir       where the DLL goes (default: the viewer project's native_locale folder)
#   -Clang        the clang executable (default: clang on PATH)
#   -TestFailure  a test build whose call fails, to see the log line; needs an -OutDir of its own
[CmdletBinding()]
param(
    [string]$OutDir = "",
    [string]$Clang = "clang",
    [switch]$TestFailure
)
$ErrorActionPreference = "Stop"
$source = $PSScriptRoot
$repo = Split-Path -Parent (Split-Path -Parent $source)
$shipped = Join-Path $repo "host\Viewer.Godot\native_locale"
if ($TestFailure -and -not $OutDir) { Write-Output "reverie-locale: -TestFailure needs -OutDir"; exit 1 }
if (-not $OutDir) { $OutDir = $shipped }
$OutDir = [IO.Path]::GetFullPath($OutDir).TrimEnd('\')
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$dll = Join-Path $OutDir "reverie_locale.dll"
# the import library the linker writes beside a DLL is not used by anything
$implib = Join-Path ([IO.Path]::GetTempPath()) "reverie_locale.lib"
$flags = @("--target=x86_64-pc-windows-msvc", "-O2", "-Wall", "-Wextra", "-ffreestanding", "-fno-stack-protector", "-mno-stack-arg-probe",
    "-shared", "-nostdlib", "-fuse-ld=lld", "-Wl,/noentry,/Brepro,/implib:$implib", "-lkernel32")
if ($TestFailure) { $flags += "-DREVERIE_LOCALE_TEST_FAILURE" }
& $Clang @flags -o $dll (Join-Path $source "reverie_locale.c")
if ($LASTEXITCODE -ne 0) { Write-Output "reverie-locale: build failed (exit $LASTEXITCODE)"; exit 1 }
$hash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLowerInvariant()
if ($OutDir -eq $shipped) { [IO.File]::WriteAllText((Join-Path $source "reverie_locale.dll.sha256"), "$hash  reverie_locale.dll`n") }
Write-Output "reverie-locale: $dll sha256 $hash"
exit 0
