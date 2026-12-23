// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Building;

/// <summary>
/// The work one model file may cause. A file can name the same data over and over (one mesh shown by many nodes, many accessors over the same
/// bytes), so a small file could otherwise ask for any amount of memory and time. A reader spends one unit for each value it decodes, each
/// vertex and index it makes and each step it takes through shared data; past the limit the file is refused as too large.
/// </summary>
internal sealed class ModelWork
{
    /// <summary>Far above any model that can be uploaded (eight faces of 65,535 vertices a mesh), and reached in seconds.</summary>
    public const long Limit = 64_000_000;

    private long _left = Limit;

    public void Spend(long units)
    {
        if (units < 0 || (_left -= units) < 0)
            throw new ModelFileTooLargeException();
    }
}
