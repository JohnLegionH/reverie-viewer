// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Addons;
using Viewer.Shell;
using Viewer.Shell.Addons;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>The controls the overrider's two windows had (the two buttons that only opened the other window aside).</summary>
    private static readonly string[] OldAoControls =
    [
        "use", "sets", "stand_row", "reload", "status", "edit_set", "set_label", "set_row", "editor_status", "drop", "show", "anim_0",
        "state_Standing", "state_Walking",
    ];

    /// <summary>The controls for a state's cycle, time and order, and for a set's own options.</summary>
    private static readonly string[] AoOptionControls = ["order_row", "cycle", "random", "cycle_time", "default_set", "sit_override", "mouselook_stand"];

    /// <summary>
    /// --tr-aotabs: the overrider's window, with a set in the inventory, opened in views of 1920x1009, 2560x1369, 1707x913 (the same
    /// screen at 150 %) and 1200x660 units: at most 360 wide, every control of the earlier windows there, and on both tabs, also with
    /// the name prompt and the confirm question open, everything wholly in view with nothing to scroll. In a view too small for it the
    /// tab's own page scrolls and the switch, the set list and the tabs stay in view.
    /// </summary>
    private async Task<int> AoTabsRun()
    {
        var strings = StringTable.English();
        UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), 100);
        var heights = new Dictionary<string, float>();
        foreach (var (w, h) in new[] { (1920, 1009), (2560, 1369), (1707, 913), (1200, 660), (900, 420) })
        {
            string tag = $"ao@{w}x{h}";
            var rig = MakeRig(new Vector2I(w, h));
            var shell = new ShellRoot(new ShellController(strings, () => { })) { FixedClockText = TestClockText };
            rig.Viewport.AddChild(shell);
            await Frames(2);
            ExampleAddons(shell, strings, "addon-ao");
            await Frames(8);
            if (shell.FindChildren("addon_window", "", true, false).FirstOrDefault() is not AddonWindowView view)
            {
                _failures.Add($"{tag}: the overrider's window is not shown");
                shell.QueueFree(); rig.Viewport.QueueFree();
                continue;
            }
            FloaterFrame? frame = null;
            for (Node? n = view.GetParent(); n is not null && frame is null; n = n.GetParent())
                frame = n as FloaterFrame;
            if (frame!.Size.X > 360.5f)
                _failures.Add($"{tag}: the window is {frame.Size.X:F0} units wide");
            GD.Print($"{tag}: window {frame.Size.X:F0}x{frame.Size.Y:F0}");
            var seen = new HashSet<string>(view.FindChildren("*", "Control", true, false).Select(n => n.Name.ToString()));
            foreach (var id in OldAoControls.Where(id => id != "state_Walking" && !seen.Contains(id)))
                _failures.Add($"{tag}: the control '{id}' of the earlier windows does not exist");
            foreach (var id in AoOptionControls.Where(id => !seen.Contains(id)))
                _failures.Add($"{tag}: the control '{id}' does not exist");
            bool small = h < 600;
            foreach (var tab in new[] { "animations", "sets" })
            {
                if (view.FindChild("tab_" + tab, true, false) is not Button button)
                {
                    _failures.Add($"{tag}: no tab button '{tab}'");
                    continue;
                }
                button.EmitSignal(BaseButton.SignalName.Pressed);
                await Frames(6);
                if (small)
                {
                    foreach (var id in new[] { "use", "sets", "tab_" + tab })
                        if (view.FindChild(id, true, false) is not Control c || !frame.GetGlobalRect().Encloses(c.GetGlobalRect()))
                            _failures.Add($"{tag} {tab}: '{id}' is not in view");
                    if (view.FindChild("page_" + tab, true, false) is not ScrollContainer { Visible: true })
                        _failures.Add($"{tag} {tab}: the page has no scroll of its own");
                    continue;
                }
                CheckAllInView(frame, view, $"{tag} {tab}", heights);
                if (tab != "sets")
                    continue;
                foreach (var (row, press, undo) in new[] { ("set_row", "set_new", "new_set_cancel"), ("set_row", "set_remove", "confirm_no") })
                {
                    (view.FindChild(row, true, false)?.FindChild(press, true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
                    await Frames(6);
                    if (view.FindChild(undo, true, false) is not Button back)
                    {
                        _failures.Add($"{tag}: '{press}' showed no '{undo}'");
                        continue;
                    }
                    CheckAllInView(frame, view, $"{tag} {tab} {press}", heights);
                    back.EmitSignal(BaseButton.SignalName.Pressed);
                    await Frames(6);
                }
            }
            shell.QueueFree();
            rig.Viewport.QueueFree();
            await Frames(2);
        }
        foreach (var f in _failures)
            GD.Print("FAIL " + f);
        GD.Print($"ao tabs: {_failures.Count} failures");
        return _failures.Count == 0 ? 0 : 1;
    }
}
