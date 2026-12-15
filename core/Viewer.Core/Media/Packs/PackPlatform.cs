// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Runtime.InteropServices;

namespace Viewer.Core.Media.Packs;

/// <summary>The name a manifest entry uses for the system the viewer runs on.</summary>
public static class PackPlatform
{
    /// <summary>The name for the system this process runs on, or null for a system with no name here.</summary>
    public static string? Current() =>
        For(OperatingSystem.IsWindows(), OperatingSystem.IsLinux(), OperatingSystem.IsMacOS(), RuntimeInformation.OSArchitecture);

    public static string? For(bool windows, bool linux, bool mac, Architecture architecture)
    {
        string? system = windows ? "win" : linux ? "linux" : mac ? "osx" : null;
        string? chip = architecture switch { Architecture.X64 => "x64", Architecture.Arm64 => "arm64", _ => null };
        return system is null || chip is null ? null : system + "-" + chip;
    }
}
