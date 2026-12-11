// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Globalization;

namespace Viewer.Core.Media.Helper;

/// <summary>One line the viewer sends to the media helper.</summary>
public sealed record HelperCommand(string Verb, int Id = 0, int Width = 0, int Height = 0, string Map = "");

/// <summary>The lines between the viewer and the media helper, one message each, over the helper's input and output.</summary>
public static class HelperWire
{
    public const int Version = 1;

    /// <summary>The largest side of a surface, in pixels.</summary>
    public const int MaxSide = 1024;

    public static string Format(HelperCommand c) => c.Verb switch
    {
        "open" => string.Create(CultureInfo.InvariantCulture, $"open {c.Id} {c.Width} {c.Height} {c.Map}"),
        "close" => string.Create(CultureInfo.InvariantCulture, $"close {c.Id}"),
        _ => c.Verb,
    };

    /// <summary>Null for a line that is not a well formed command.</summary>
    public static HelperCommand? Parse(string line)
    {
        // the map's name is the rest of the line: on Linux it is a path
        var parts = line.Split(' ', 5);
        if (parts is ["quit"]) return new("quit");
        if (parts is ["close", var gone] && Number(gone, out int closed)) return new("close", closed);
        if (parts is ["open", var id, var width, var height, var map] && Number(id, out int n) && Side(width, out int w) && Side(height, out int h) && map.Length > 0)
            return new("open", n, w, h, map);
        return null;

        static bool Number(string s, out int value) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        static bool Side(string s, out int value) => Number(s, out value) && value is >= 1 and <= MaxSide;
    }
}
