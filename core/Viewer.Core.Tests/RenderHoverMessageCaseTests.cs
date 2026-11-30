// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The pictures of the hover height window with a typed word's message (fixtures\ui\golden-ui-hover*-message*) are compared by
/// render cases of their own (tools\render.ps1), so the render set checks them: three interface sizes, the usual picture and the
/// smallest window, on each backend.
/// </summary>
public sealed class RenderHoverMessageCaseTests
{
    private static readonly string[] Scenes = { "hover", "hover-150", "hover-200" };

    private static string Render => File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "tools", "render.ps1"));

    [Fact]
    public void Every_hover_message_reference_is_one_the_render_cases_name()
    {
        var expected = (from scene in Scenes
                        from small in new[] { "", "-small" }
                        from backend in new[] { "vulkan", "d3d12" }
                        select $"golden-ui-{scene}-message{small}-classic-{backend}.png").OrderBy(n => n, StringComparer.Ordinal).ToArray();
        var there = Directory.EnumerateFiles(Path.Combine(TestPaths.RepoRoot, "fixtures", "ui"), "golden-ui-hover*-message*.png")
            .Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, there);
        Assert.Contains("fixtures\\ui\\golden-ui-$sc-message$size-classic-$be.png", Render);
    }

    [Fact]
    public void The_cases_draw_the_message_at_both_window_sizes_and_compare_with_the_reference()
    {
        string render = Render;
        Assert.Contains("foreach ($sc in @(\"hover\", \"hover-150\", \"hover-200\"))", render);
        Assert.Contains("foreach ($size in @(\"\", \"-small\"))", render);
        Assert.Matches(@"--tr-ui=\$sc --tr-theme=classic --tr-hover-message\$\(if \(\$size\) \{ "" --tr-ui-small-window"" \}\)", render);
        Assert.Contains("\"`\"--tr-golden=$golden`\" $drawn\"", render);
    }
}
