// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Building;

/// <summary>The Texture tab's number boxes for repeats, offsets and rotation (degrees): how many decimals each shows, and how far an arrow
/// moves it. A box's own step is the last decimal it shows, so a stored value is held to that and no coarser; the arrows keep their
/// larger step.</summary>
public static class TexturePanelSpecs
{
    public const int OffsetDecimals = 4;
    public const int RepeatDecimals = 5;
    public const int RotationDecimals = 2;
    public const double OffsetArrowStep = 0.001;
    public const double RepeatArrowStep = 0.01;
    public const double RotationArrowStep = 0.1;

    /// <summary>The smallest step of a box that shows <paramref name="decimals"/> decimals.</summary>
    public static double StepFor(int decimals) => Math.Pow(10, -decimals);
}
