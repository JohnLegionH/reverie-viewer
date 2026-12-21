// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>
    /// --tr-uichrome=PCT:WxH [--tr-golden=file]: the in-world frame in a window of W x H pixels at an interface size of PCT %, drawn the way
    /// the window applies its content scale (the viewport's 2D size is W/s x H/s and stretched). The run FAILS unless the top bar, the
    /// chat bar, the dock and the status area are wholly inside the window, the dock sits above the chat bar with every button shown
    /// inside it (it wraps, it hides none), and each open floating window lies inside the main view.
    /// </summary>
    private async Task<int> UiChromeRun(string spec, string? golden, string? alter = null, string? pointer = null)
    {
        // A picture must not depend on the desktop it is taken on: the real pointer is ignored (the viewport takes no input events) and the
        // dock's attention pulse, which runs on the wall clock, is off. --tr-alter=livepointer and --tr-alter=pulse switch one of them back on, as
        // negative controls: with --tr-pointer=notices a pointer hover is put on the Notices button, and the picture MUST then differ (livepointer).
        Dock.PulseEnabled = alter == "pulse";
        var parts = spec.Split(':', 'x');
        if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int pct)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int w) || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int h))
            throw new ArgumentException("--tr-uichrome must be PCT:WxH, e.g. 200:1152x648");
        var strings = StringTable.English();
        UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), pct);
        var rig = MakeRig(new Vector2I(w, h));
        rig.Viewport.Size2DOverride = new Vector2I((int)MathF.Round(w * 100f / pct), (int)MathF.Round(h * 100f / pct));
        rig.Viewport.Size2DOverrideStretch = true;
        var shell = new ShellRoot(new ShellController(strings, () => { })) { ScaleSink = _ => { }, FixedClockText = TestClockText };   // the override above stands in for the window's content scale
        rig.Viewport.AddChild(shell);
        rig.Viewport.GuiDisableInput = alter != "livepointer";   // no pointer or key event of the desktop reaches the windows drawn here
        var settings = new SettingsService(null);
        var backdrop = new TextureRect { Name = "backdrop", Texture = Backdrop(), StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore };
        backdrop.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shell.MainView.AddChild(backdrop);
        var chat = ChatFeature.Install(shell, settings);
        PeopleFeature.Install(shell, settings, chat.Conversations);
        InventoryFeature.Install(shell);
        OutfitFeature.Install(shell);
        TravelFeature.Install(shell, settings);
        NotificationFeature.Install(shell);
        InteractFeature.Install(shell);
        var prefs = PreferencesFeature.Install(shell, settings);
        shell.ShowWorldRows(true);
        shell.SetConnected(true);
        shell.SetBrand(ExampleBranding().Name);
        shell.SetLocation(new LocationParts(null, "Example Region", "128, 128, 30"));
        shell.SetUnread(3);
        shell.Shell.Floaters.Open(ChatFeature.NearbyId);
        shell.Shell.Floaters.Open(PeopleFeature.PeopleId);
        shell.Shell.Floaters.Open(PreferencesFeature.FloaterId);
        await Frames(12);
        if (pointer == "notices" && shell.Dock.Buttons.FirstOrDefault(b => b.Key.Id == "notices").Value is { } hoverTarget)
        {
            var at = hoverTarget.GetGlobalRect().GetCenter();   // a desktop pointer over the Notices button, as the engine would deliver it to the window
            rig.Viewport.PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at }, false);
            await Frames(3);
        }

        var view = shell.GetViewportRect();
        var viewport = new Rect2(view.Position, view.Size);
        const float slack = 0.5f;
        var fails = new List<string>();
        Rect2? Rect(string name)
        {
            var node = shell.FindChild(name, true, false) as Control;
            return node is { Visible: true } && node.IsVisibleInTree() ? node.GetGlobalRect() : null;
        }
        bool Inside(Rect2 outer, Rect2 inner) =>
            inner.Position.X >= outer.Position.X - slack && inner.Position.Y >= outer.Position.Y - slack
            && inner.End.X <= outer.End.X + slack && inner.End.Y <= outer.End.Y + slack;
        var rects = new Dictionary<string, object?>();
        foreach (var name in new[] { "top_bar", "chat_bar", "dock", "time", "connection" })
        {
            var r = Rect(name);
            rects[name] = r is { } q ? new[] { q.Position.X, q.Position.Y, q.Size.X, q.Size.Y } : null;
            if (r is not { } rr)
                fails.Add($"{name} is not shown");
            else if (!Inside(viewport, rr))
                fails.Add($"{name} {rr} is not inside the window {viewport}");
        }
        if (Rect("floater_" + PreferencesFeature.FloaterId) is { } prefsBox)
            rects["preferences"] = new[] { prefsBox.Position.X, prefsBox.Position.Y, prefsBox.Size.X, prefsBox.Size.Y };
        // the rows stack top to bottom without drawing over each other (a bar taller than the room the layout gave it covers its neighbour)
        var column = new[] { "top_bar", "main_view", "chat_bar" };
        for (int i = 0; i + 1 < column.Length; i++)
            if (Rect(column[i]) is { } upper && Rect(column[i + 1]) is { } lower && upper.End.Y > lower.Position.Y + slack)
                fails.Add($"{column[i]} (bottom {upper.End.Y}) covers {column[i + 1]} (top {lower.Position.Y})");
        if (Rect("top_bar") is { } topBar)
            foreach (var name in new[] { "time", "connection", "rv_menu_bar" })
                if (Rect(name) is { } child && !Inside(topBar, child))
                    fails.Add($"{name} {child} is not inside the top bar {topBar}");
        // the dock floats above the chat bar with every button shown inside it (it wraps to more rows, it never hides a button)
        if (Rect("dock") is { } dockRect)
        {
            if (Rect("chat_bar") is { } chatBar && dockRect.End.Y > chatBar.Position.Y + slack)
                fails.Add($"the dock (bottom {dockRect.End.Y}) covers the chat bar (top {chatBar.Position.Y})");
            foreach (var (item, button) in shell.Dock.Buttons)
            {
                if (!button.IsVisibleInTree())
                    fails.Add($"dock button {item.Id} is hidden");
                else if (!Inside(dockRect, button.GetGlobalRect()))
                    fails.Add($"dock button {item.Id} {button.GetGlobalRect()} is not inside the dock {dockRect}");
            }
        }
        if (Rect("main_view") is { } mainView)
            foreach (var f in shell.Shell.Floaters.OpenFloaters)
                if (Rect("floater_" + f.Id) is { } fr)
                {
                    if (!Inside(mainView, fr))
                        fails.Add($"window {f.Id} {fr} is not inside the main view {mainView}");
                }
                else
                    fails.Add($"window {f.Id} is open but not shown");
        // the Preferences window keeps its Reset, Cancel and Save buttons in view at every interface size (a window that needs more room than
        // the main view has must shrink its content, not push the buttons below the window's edge)
        if (shell.FindChild("floater_" + PreferencesFeature.FloaterId, true, false) is Control prefsWindow)
        {
            var prefsRect = prefsWindow.GetGlobalRect();
            foreach (var name in new[] { "reset", "cancel", "save" })
                if (prefsWindow.FindChild(name, true, false) is Control button)
                {
                    var br = button.GetGlobalRect();
                    if (!button.IsVisibleInTree() || !Inside(prefsRect, br))
                        fails.Add($"the Preferences button {name} {br} is not inside its window {prefsRect}");
                }
                else
                    fails.Add($"the Preferences button {name} is not found");
        }
        // the Preferences window keeps the size it had before the Updates and Confirmations sections were added to General: the window opens at
        // the size its General page needs without them (they scroll inside it), so its rectangle equals what the page without them gives,
        // and it never covers the dock where the page without them did not
        if (shell.FindChild("floater_" + PreferencesFeature.FloaterId, true, false) is not FloaterFrame prefsFrame
            || prefsFrame.FindChild("section_updates", true, false) is not Control updatesSection
            || prefsFrame.FindChild("section_confirm", true, false) is not Control confirmSection
            || shell.Shell.Floaters.RectOf(PreferencesFeature.FloaterId) is not { } actualRect || shell.Shell.Floaters.SpecOf(PreferencesFeature.FloaterId) is not { } prefsSpec)
            fails.Add("the Preferences window, its Updates or Confirmations section, its place or its spec was not found: the window size check could not run");
        else
        {
            var withSection = prefsFrame.NeededSize();
            updatesSection.Visible = false;
            confirmSection.Visible = false;
            var without = prefsFrame.NeededSize();
            updatesSection.Visible = true;
            confirmSection.Visible = true;
            if (Math.Abs(withSection.X - without.X) > 0.5f || Math.Abs(withSection.Y - without.Y) > 0.5f)
                fails.Add($"the Preferences window asks for {withSection} with the scrolling sections and {without} without them: they must scroll, not size the window");
            // at 1920x1080 and 100 % the window stands clear of the dock
            if (w == 1920 && h == 1080 && pct == 100 && Rect("dock") is { } dockHere && prefsFrame.GetGlobalRect().Intersects(dockHere))
                fails.Add($"the Preferences window {prefsFrame.GetGlobalRect()} overlaps the dock {dockHere}");
            // the same manager arithmetic as the viewer's, run on the page without the section
            var reference = new FloaterManager();
            reference.Register(prefsSpec);
            reference.SetBounds(shell.Shell.Floaters.Bounds);
            reference.SetDockTop(Rect("dock")?.Position.Y);
            reference.Open(PreferencesFeature.FloaterId);
            reference.FitToContent(PreferencesFeature.FloaterId, without.X, without.Y);
            var refRect = reference.RectOf(PreferencesFeature.FloaterId)!.Value;
            if (Math.Abs(refRect.W - actualRect.W) > 0.5f || Math.Abs(refRect.H - actualRect.H) > 0.5f)
                fails.Add($"the Preferences window is {actualRect.W}x{actualRect.H} with the scrolling sections, {refRect.W}x{refRect.H} without them");
            if (Rect("dock") is { } dockNow)
            {
                var framed = prefsFrame.GetGlobalRect();
                var wasAt = new Rect2(framed.Position.X, framed.Position.Y, refRect.W, refRect.H);   // the window as it would be, at the place it has
                if (framed.Intersects(dockNow) && !wasAt.Intersects(dockNow))
                    fails.Add($"the Preferences window {framed} covers the dock {dockNow}, which the window without the scrolling sections {wasAt} does not");
            }
        }
        _result["ui_chrome"] = new Dictionary<string, object?>
        {
            ["percent"] = pct, ["window"] = $"{w}x{h}", ["logical"] = $"{view.Size.X}x{view.Size.Y}", ["dock_buttons"] = shell.Dock.Buttons.Count, ["dock_rows"] = shell.DockRows,
            ["rects"] = rects, ["problems"] = fails,
        };
        foreach (var f in fails)
            _failures.Add("chrome: " + f);

        var img = rig.Texture.GetImage();
        img.Convert(Image.Format.Rgba8);
        Directory.CreateDirectory(_out);
        img.SavePng(Path.Combine(_out, _tag + ".png"));
        if (golden is not null)
        {
            if (!Path.IsPathFullyQualified(golden) || !File.Exists(golden))
                _failures.Add("golden not found: " + Path.GetFileName(golden));
            else
            {
                var g = Image.LoadFromFile(golden);
                g.Convert(Image.Format.Rgba8);
                var diff = g.GetWidth() != w || g.GetHeight() != h
                    ? new DiffResult(false, g.GetWidth(), g.GetHeight(), 0, 0, 0, 0, "golden size differs")
                    : ImageDiff.Compare(img.GetData(), g.GetData(), w, h, 4, DiffTolerance.Ui);
                _result["diff"] = new Dictionary<string, object?>
                {
                    ["golden"] = Path.GetFileName(golden), ["pass"] = diff.Pass, ["differing"] = diff.Differing,
                    ["differing_fraction"] = diff.DifferingFraction, ["mean_abs_error"] = Math.Round(diff.MeanAbsError, 4),
                    ["max_channel_error"] = diff.MaxChannelError, ["tolerance"] = DiffTolerance.Ui, ["summary"] = diff.ToString(),
                };
                if (!diff.Pass)
                    _failures.Add("diff " + diff);
            }
        }
        // after the picture (the pages are shown one by one, which changes what is drawn): Preferences in the smallest window
        if (w <= 1152)
            await PreferencesSmallWindow(shell, prefs, pct, $"{w}x{h}");
        if (w <= 1152 && pct == 100)
            await PreferencesLayoutSwitch(shell, prefs, rig.Viewport, w, h);
        if (w <= 1152 && pct == 100)
            await PreferencesSizeDropdown(prefs);
        shell.QueueFree();
        UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), 100);
        Dock.PulseEnabled = true;
        return _failures.Count == 0 ? 0 : 1;
    }
}
