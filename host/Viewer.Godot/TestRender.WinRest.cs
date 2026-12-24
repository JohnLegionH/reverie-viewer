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
    private const float CompactW = 700, CompactH = 660;

    /// <summary>The windows laid out compactly: every control each had, and the groups that now stand side by side.</summary>
    private static readonly (string Id, string[] Controls, string[] SideBySide)[] CompactWindows =
    [
        (MediaSettingsWindow.FloaterId,
            ["notice", "limit_notice", "address_summary", "home_url", "current_url", "auto_scale", "width", "height", "play_summary", "auto_play", "auto_loop",
             "auto_zoom", "first_click", "who_summary", "controls", "interact_0", "interact_1", "interact_2", "control_0", "control_1", "control_2",
             "sites_summary", "whitelist_on", "sites", "site_entry", "site_add", "site_delete", "ok", "apply", "cancel"],
            ["address_section", "who_section"]),
        (PersonalLightingFeature.FloaterId,
            ["swatch_Ambient", "swatch_BlueHorizon", "swatch_BlueDensity", "swatch_SunColor", "swatch_CloudColor", "slider_HazeHorizon", "slider_HazeDensity",
             "slider_CloudCoverage", "slider_CloudScale", "slider_SceneGamma", "slider_GlowSize", "slider_GlowFocus", "value_HazeHorizon", "value_HazeDensity",
             "value_CloudCoverage", "value_CloudScale", "value_SceneGamma", "value_GlowSize", "value_GlowFocus", "reset"],
            ["row_Ambient", "row_HazeHorizon", "row_GlowSize"]),
        (AddonsPanel.FloaterId, ["intro", "jobs", "job_ao", "job_rlv", "list", "addon_ao", "addon_rlv"], []),
        ("addon.ao.main",
            ["use", "sets", "status", "editor_status", "tab_animations", "tab_sets", "set_label", "show", "state_Standing", "anim_0", "order_row", "move_up",
             "move_down", "cycle", "random", "cycle_time", "stand_row", "edit_set", "set_row", "default_set", "sit_override", "mouselook_stand", "drop", "reload"],
            []),
    ];

    /// <summary>
    /// --tr-winrest: the media settings, Personal Lighting, Add-ons and Animation Overrider windows as they first open in a view of
    /// 1920x1009 units: at most 700 wide and 660 high with nothing hidden, every control there exactly once, the groups side by side
    /// and the overrider's cycle and random controls on one line.
    /// </summary>
    private async Task<int> WinRestRun()
    {
        var (viewport, shell, _, _, floaters, failed) = await FitShell(StringTable.English(), 1920, 1009, 100, false);
        foreach (var f in failed)
            _failures.Add("setup failed: " + f);
        foreach (var (id, controls, sideBySide) in CompactWindows)
        {
            if (!floaters.Open(id))
            {
                _failures.Add($"{id}: did not open");
                continue;
            }
            await Frames(12);
            var frame = shell.Frames[id];
            var hid = FitHidden(frame);
            GD.Print($"{id}: {frame.Size.X:F0}x{frame.Size.Y:F0}, hidden {hid.X:F0}x{hid.Y:F0}");
            if (frame.Size.X > CompactW + 0.5f || frame.Size.Y > CompactH + 0.5f)
                _failures.Add($"{id}: the window is {frame.Size.X:F0}x{frame.Size.Y:F0}, over {CompactW}x{CompactH}");
            if (hid.X > 1 || hid.Y > 1)
                _failures.Add($"{id}: {hid.X:F0} wide and {hid.Y:F0} high is hidden");
            var all = frame.FindChildren("*", "Control", true, false).OfType<Control>().ToList();
            foreach (var name in controls)
                if (all.Count(c => c.Name == name) is var n && n != 1)
                    _failures.Add($"{id}: the control '{name}' is there {n} times");
            if (id == AddonsPanel.FloaterId)
            {
                // each job's list and each add-on's switch, details and permissions, once
                foreach (var (holder, parts) in new[] { ("job_ao", new[] { "choice" }), ("job_rlv", new[] { "choice" }),
                             ("addon_ao", new[] { "on", "details", "permissions" }), ("addon_rlv", new[] { "on", "details", "permissions" }) })
                    foreach (var part in parts)
                        if (all.FirstOrDefault(c => c.Name == holder)?.FindChildren("*", "Control", true, false).Count(c => c.Name == part) is var n && n != 1)
                            _failures.Add($"{id}: '{holder}' has '{part}' {n ?? 0} times");
            }
            foreach (var name in sideBySide.Where(name => all.All(c => c.Name != name)))
                _failures.Add($"{id}: the group '{name}' is not there");
            var groups = sideBySide.Select(n => all.FirstOrDefault(c => c.Name == n)).OfType<Control>().Select(c => c.GetGlobalRect()).ToList();
            for (int i = 1; i < groups.Count; i++)
                if (groups[i].Position.X < groups[i - 1].End.X)
                    _failures.Add($"{id}: '{sideBySide[i]}' is not beside '{sideBySide[i - 1]}'");
            if (id == "addon.ao.main")
            {
                var line = new[] { "cycle", "random" }.Select(n => all.FirstOrDefault(c => c.Name == n)).OfType<Control>().Select(c => c.GetGlobalRect().GetCenter().Y).ToList();
                if (line.Count == 2 && line.Max() - line.Min() > 4)
                    _failures.Add($"{id}: the cycle and random controls are not on one line");
            }
            floaters.Close(id, force: true);
            await Frames(2);
        }
        viewport.QueueFree();
        await Frames(2);
        foreach (var f in _failures)
            GD.Print("FAIL " + f);
        GD.Print($"compact windows: {_failures.Count} failures");
        return _failures.Count == 0 ? 0 : 1;
    }
}
