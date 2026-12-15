// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.IO;
using System.Linq;

namespace Viewer.Core.Media.Helper;

/// <summary>
/// Where a release package carries the media helper program. The packaging script puts the helper's own files into the export's
/// runtime folder (the folder that holds the runtime the export runs on), so the helper runs on that runtime and adds no second copy of it.
/// Looking for the helper only tests that its files exist; nothing is started or loaded.
/// </summary>
public static class ShippedMediaHelper
{
    /// <summary>The helper's name, without an extension.</summary>
    public const string Name = "Viewer.MediaHelper";

    /// <summary>The files that make up the helper in a package: the launcher, the program, and the two files that tell the runtime how to load it.</summary>
    public static string[] Files(bool windows) => [windows ? Name + ".exe" : Name, Name + ".dll", Name + ".deps.json", Name + ".runtimeconfig.json"];

    /// <summary>The helper's launcher in the first of <paramref name="folders"/> that holds all of its files, or null when none does.</summary>
    public static string? Find(bool windows, params string?[] folders)
    {
        var files = Files(windows);
        foreach (var folder in folders)
            if (!string.IsNullOrEmpty(folder) && Path.IsPathFullyQualified(folder) && files.All(f => File.Exists(Path.Combine(folder, f))))
                return Path.Combine(folder, files[0]);
        return null;
    }
}
