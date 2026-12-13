// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>
    /// The media settings window's OK, Apply and Cancel stay in view below the scrolling content (the official floaters keep their buttons
    /// on the floater itself, outside any scroll list), checked on the window as drawn at the case's interface size (100, 150 or 200 %,
    /// one per case) and at the window's smallest size, its default size and a larger one: each button is shown, is not inside the
    /// scrolling content, lies below it, and is wholly seen (not cut by any scroll area or clipping control, and inside the window); and
    /// with the content scrolled to its end the allowed-sites section is wholly seen in the scroll area, so nothing is out of reach.
    /// </summary>
    private async Task MediaSettingsFit(ShellRoot shell, int pct)
    {
        const float slack = 0.5f;
        var problems = new List<string>();
        var table = new List<string>();
        int measured = 0;
        Node? up = shell.FindChild(MediaSettingsWindow.FloaterId, true, false);
        while (up is not null and not FloaterFrame)
            up = up.GetParent();
        var floaters = shell.Shell.Floaters;
        if (up is not FloaterFrame frame || frame.FindChild("content_scroll", true, false) is not ScrollContainer scroll)
        {
            _failures.Add($"media settings at {pct} %: the window or its scrolling content is not found");
            return;
        }
        var spec = floaters.SpecOf(MediaSettingsWindow.FloaterId)!;
        var keep = floaters.RectOf(MediaSettingsWindow.FloaterId);
        float maxW = floaters.Bounds.W, maxH = floaters.Bounds.H;
        var sizes = new[]
        {
            ("minimum", Math.Min(spec.MinSize.W, maxW), Math.Min(spec.MinSize.H, maxH)),
            ("default", Math.Min(spec.DefaultSize.W, maxW), Math.Min(spec.DefaultSize.H, maxH)),
            ("large", Math.Min(spec.DefaultSize.W * 1.5f, maxW), Math.Min(spec.DefaultSize.H * 1.4f, maxH)),
        };
        foreach (var (label, w, h) in sizes)
        {
            floaters.Move(MediaSettingsWindow.FloaterId, floaters.Bounds.X, floaters.Bounds.Y);
            floaters.Resize(MediaSettingsWindow.FloaterId, w, h);
            await Frames(4);
            var box = frame.GetGlobalRect();
            var view = scroll.GetGlobalRect();
            foreach (var name in new[] { "ok", "apply", "cancel" })
            {
                if (frame.FindChild(name, true, false) is not Control button || !button.IsVisibleInTree())
                {
                    problems.Add($"at {pct} %, window {label}: the button {name} is not shown");
                    continue;
                }
                var whole = button.GetGlobalRect();
                var seen = whole;
                for (var a = button.GetParent() as Control; a is not null && a != frame; a = a.GetParent() as Control)
                    if (a.ClipContents)
                        seen = seen.Intersection(a.GetGlobalRect());
                seen = seen.Intersection(box);
                measured++;
                bool inside = scroll.IsAncestorOf(button);
                string line = $"at {pct} %, window {label} ({box.Size.X:F0} x {box.Size.Y:F0} px): {name} {whole} seen as {seen}; scrolling content {view}; inside the scrolling content: {inside}";
                table.Add(line);
                if (inside)
                    problems.Add(line + " (it scrolls away with the content)");
                else if (whole.Position.Y < view.End.Y - slack)
                    problems.Add(line + " (it is not below the content)");
                else if (seen.Size.X < whole.Size.X - slack || seen.Size.Y < whole.Size.Y - slack)
                    problems.Add(line + " (it is cut off)");
            }
            // the content scrolled to its end: the last section is wholly in the scroll area
            scroll.ScrollVertical = (int)scroll.GetVScrollBar().MaxValue;
            await Frames(3);
            if (frame.FindChild("sites_section", true, false) is not Control sites)
                problems.Add($"at {pct} %, window {label}: the allowed-sites section is not found");
            else
            {
                var s = sites.GetGlobalRect();
                view = scroll.GetGlobalRect();
                measured++;
                if (s.End.Y > view.End.Y + slack || s.Position.Y < view.Position.Y - slack && s.Size.Y <= view.Size.Y)
                    problems.Add($"at {pct} %, window {label}: the allowed-sites section {s} is not whole in the scrolling content {view} at its end");
            }
            scroll.ScrollVertical = 0;
        }
        if (keep is { } k)
            floaters.Resize(MediaSettingsWindow.FloaterId, k.W, k.H);
        await Frames(3);
        _result["media_settings_fit"] = new { pct, measured, problems = problems.Count, buttons = table };
        foreach (var line in problems.Take(6))
            _failures.Add("media settings buttons: " + line);
        if (problems.Count > 6)
            _failures.Add($"media settings buttons: {problems.Count - 6} more (media_settings_fit in the result)");
        if (measured == 0)
            _failures.Add("media settings buttons: nothing measured");
    }
}
