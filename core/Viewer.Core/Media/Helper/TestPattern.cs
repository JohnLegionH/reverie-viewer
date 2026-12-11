// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;

namespace Viewer.Core.Media.Helper;

/// <summary>The picture the test engine draws: four coloured quarters and a white bar that moves four pixels a frame.</summary>
public static class TestPattern
{
    public static void Fill(Span<byte> rgba, int width, int height, long frame)
    {
        int bar = (int)(frame * 4 % width), wide = Math.Max(1, width / 16);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                bool left = x < width / 2, top = y < height / 2;
                var (r, g, b) = (x - bar + width) % width < wide ? ((byte)255, (byte)255, (byte)255)
                    : top ? left ? ((byte)200, (byte)40, (byte)40) : ((byte)40, (byte)180, (byte)40)
                    : left ? ((byte)40, (byte)60, (byte)200) : ((byte)220, (byte)200, (byte)40);
                int at = (y * width + x) * 4;
                (rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]) = (r, g, b, 255);
            }
    }
}
