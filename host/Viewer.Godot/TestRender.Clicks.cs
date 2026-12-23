// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    private const int HeldFrames = 6;

    private sealed record ClickTally(List<string> Faults, StringBuilder Rows)
    {
        public int Clicked { get; set; }
    }

    /// <summary>
    /// --tr-clicks=&lt;table&gt;: every tick box, button and drop-down of every window and Preferences page, in two views too small for the
    /// windows, each clicked once with mouse events given to the engine (the pointer moves there, the button goes down, is held for a
    /// few frames and comes up): each reacts exactly once, and neither it nor any scroll area around it moves while the button is down.
    /// The control's own handlers are set aside for the click, so nothing is saved, sent or opened by it.
    /// </summary>
    private async Task<int> ClicksRun(string outFile)
    {
        var args = OS.GetCmdlineUserArgs();
        // view width, view height (interface units), interface size percent
        var configs = (Arg(args, "--tr-click-configs=") ?? "1152:648:100;683:492:150").Split(';');
        var only = Arg(args, "--tr-click-only=");
        var strings = StringTable.English();
        ReverieRestyle.Enabled = true;
        // some thousands of frames with nothing to look at: not held to the screen's refresh
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        var tally = new ClickTally([], new StringBuilder("setup\twindow\tcontrol\tresult\n"));
        foreach (var config in configs)
        {
            var parts = config.Split(':');
            int w = int.Parse(parts[0]), h = int.Parse(parts[1]), pct = int.Parse(parts[2]);
            string view = $"{w}x{h}@{pct}";
            var set = await FitShell(strings, w, h, pct, remembered: false);
            set.Viewport.GuiEmbedSubwindows = true;   // a drop-down stays inside the test view, never a window of its own
            foreach (var f in set.Failed)
                tally.Faults.Add($"{view}: setup failed: {f}");
            foreach (var spec in set.Floaters.Specs.ToArray())
            {
                if (only is not null && !spec.Id.Contains(only, StringComparison.Ordinal))
                    continue;
                if (!set.Floaters.Open(spec.Id))
                    continue;
                await Frames(12);
                var frame = set.Shell.Frames[spec.Id];
                var done = new HashSet<ulong>();
                if (spec.Id == PreferencesFeature.FloaterId)
                {
                    foreach (var (category, tab) in PreferencesPanel.Categories.SelectMany(c => PreferenceTabs.Of(c).Select(t => (c, t))))
                    {
                        set.Preferences.ShowCategory(category, tab);
                        await Frames(6);
                        await ClickAll(set, frame, spec.Id, $"{view} preferences/{category}/{tab}", done, tally);
                    }
                }
                else
                {
                    await ClickAll(set, frame, spec.Id, $"{view} {spec.Id}", done, tally);
                    await FitEachTab(frame, async tab => await ClickAll(set, frame, spec.Id, $"{view} {spec.Id}/{tab}", done, tally));
                    await ClickWhileArriving(set, frame, spec.Id, $"{view} {spec.Id}#arriving", tally);
                }
                set.Floaters.Close(spec.Id, force: true);
                await Frames(2);
            }
            set.Shell.QueueFree();
            set.Viewport.QueueFree();
            await Frames(3);
        }
        File.WriteAllText(outFile, tally.Rows.ToString());
        foreach (var f in tally.Faults)
            GD.Print("FAIL " + f);
        GD.Print($"clicks: {tally.Clicked} controls clicked, {tally.Faults.Count} faults");
        _result["clicks"] = new { clicked = tally.Clicked, faults = tally.Faults.Count };
        _failures.AddRange(tally.Faults);
        return _failures.Count == 0 ? 0 : 1;
    }

    // one press held while a row arrives in the window: on a tick box (one on a tab's page before any other) where it has one, else
    // on its first button below the title bar. The row may reflow its own column; the window and what is scrolled stay
    private async Task ClickWhileArriving(FitSetup set, FloaterFrame frame, string id, string label, ClickTally tally)
    {
        set.Floaters.Close(id, force: true);
        set.Floaters.Open(id);
        await Frames(10);
        var buttons = frame.FindChildren("*", "BaseButton", true, false).OfType<BaseButton>()
            .Where(b => b.IsVisibleInTree() && !b.Disabled && b is not OptionButton and not MenuButton && !frame.TitleBar.IsAncestorOf(b)).ToArray();
        var button = buttons.FirstOrDefault(b => b is CheckBox && AreasAround(b, frame).Any(a => a.HasMeta(FloaterFrame.PageAlternative)))
            ?? buttons.FirstOrDefault(b => b is CheckBox) ?? buttons.FirstOrDefault();
        if (button is null)
            return;
        string name = button.Name, kind = button.GetClass();
        bool arrived = false;
        var fault = await ClickOne(set, frame, id, button, () =>
        {
            var row = ArrivingRow(frame);
            arrived = row is not null;
            return row;
        });
        if (fault == DrawnAnew)
            return;
        // the window with a tick box on a tab's page is the one a row's arrival used to take the press from: a row must arrive there
        if (fault is null && !arrived && AreasAround(button, frame).Any(a => a.HasMeta(FloaterFrame.PageAlternative)))
            fault = $"no row could be made to arrive (lists {frame.FindChildren("*", "ScrollContainer", true, false).Count(n => n.HasMeta(FloaterFrame.ScrollingList))}, content {frame.FindChild("content_pad", true, false)?.GetChildOrNull<Node>(0)?.GetType().Name})";
        tally.Clicked++;
        tally.Rows.AppendLine(string.Join('\t', label, name, fault ?? "ok"));
        if (fault is not null)
            tally.Faults.Add($"{label}: {kind} '{name}': {fault}");
    }

    // a row in the window's first long list, as rows from the grid come; else one under its contents
    private static Control? ArrivingRow(FloaterFrame frame)
    {
        var list = frame.FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>()
            .FirstOrDefault(a => a.HasMeta(FloaterFrame.ScrollingList) && a.IsVisibleInTree());
        if (list?.GetChildren().OfType<Container>().FirstOrDefault() is not { } body)
            return FitLateRow(frame);
        var row = new Button { Name = "late_row", CustomMinimumSize = new Vector2(0, 80) };
        body.AddChild(row);
        return row;
    }

    private static IEnumerable<ScrollContainer> AreasAround(Control c, Node upTo)
    {
        for (var up = c.GetParent(); up is not null && up != upTo; up = up.GetParent())
            if (up is ScrollContainer area)
                yield return area;
    }

    // the part of a control a person can see and point at
    private static Rect2 Seen(Control c, Control frame)
    {
        var r = c.GetGlobalRect().Intersection(frame.GetGlobalRect());
        foreach (var area in AreasAround(c, frame))
            r = r.Intersection(area.GetGlobalRect());
        return r;
    }

    private async Task ClickAll(FitSetup set, FloaterFrame frame, string id, string label, HashSet<ulong> done, ClickTally tally)
    {
        // a window may redraw itself meanwhile: the controls drawn anew are looked for once more
        for (int pass = 0; pass < 2; pass++)
        {
            var controls = frame.FindChildren("*", "BaseButton", true, false).OfType<BaseButton>()
                .Where(b => b.IsVisibleInTree() && !b.Disabled && b.MouseFilter != Control.MouseFilterEnum.Ignore && !done.Contains(b.GetInstanceId())).ToArray();
            foreach (var button in controls)
            {
                if (!IsInstanceValid(button) || !button.IsVisibleInTree() || button.Disabled)
                    continue;
                done.Add(button.GetInstanceId());
                string name = button.Name, kind = button.GetClass();
                var fault = await ClickOne(set, frame, id, button);
                if (fault == DrawnAnew)
                {
                    tally.Rows.AppendLine(string.Join('\t', label, name, "not clicked: the window drew itself anew"));
                    continue;
                }
                tally.Clicked++;
                tally.Rows.AppendLine(string.Join('\t', label, name, fault ?? "ok"));
                if (fault is not null)
                    tally.Faults.Add($"{label}: {kind} '{name}': {fault}");
            }
        }
    }

    private const string DrawnAnew = "drawn anew";

    // null when the one click worked and nothing moved while the button was down
    // "arrives" adds to the window while the button is down, as rows from the grid can at any moment
    private async Task<string?> ClickOne(FitSetup set, FloaterFrame frame, string id, BaseButton button, Func<Control?>? arrives = null)
    {
        var viewport = set.Viewport;
        if (set.Floaters.IsMinimized(id) || !set.Floaters.IsOpen(id))
        {
            set.Floaters.Open(id);
            await Frames(6);
        }
        viewport.GuiReleaseFocus();
        // a pointer moves before it presses: a drop-down's popup takes the release of the press that opened it, and the window waits for
        // the next motion to know no button is down, then lays out. Scroll and aim only once that has happened.
        viewport.PushInput(new InputEventMouseMotion { Position = Vector2.One, GlobalPosition = Vector2.One }, false);
        await Frames(6);
        // scrolled into view first, as a person would, the innermost area before those around it
        // Twice: an inner area's new position moves the control under the outer one only once it has been drawn.
        for (int round = 0; round < 2; round++)
            foreach (var area in AreasAround(button, frame).ToArray())
            {
                area.EnsureControlVisible(button);
                await Frames(2);
                if (!IsInstanceValid(button))
                    return DrawnAnew;
            }
        await Frames(1);
        if (!IsInstanceValid(button) || !button.IsVisibleInTree())
            return DrawnAnew;   // the control that took its place is clicked in the next pass
        var seen = Seen(button, frame);
        if (seen.Size.X < 2 || seen.Size.Y < 2)
            return $"cannot be scrolled into view (rect {button.GetGlobalRect()}, window {frame.GetGlobalRect()})";
        var at = seen.GetCenter();
        viewport.PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at }, false);
        await Frames(1);
        // a pointer is never quite still: a second move finds what is under it, should a layout in that frame have dropped it
        viewport.PushInput(new InputEventMouseMotion { Position = at + Vector2.Right, GlobalPosition = at + Vector2.Right }, false);
        viewport.PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at }, false);
        await Frames(1);
        if (!IsInstanceValid(button))
            return DrawnAnew;
        var under = viewport.GuiGetHoveredControl();
        if (under != button && (under is null || !button.IsAncestorOf(under)))
            return $"another control is over it at {at}: {under?.GetClass()} '{under?.Name}' (its rect {button.GetGlobalRect()}, shown {button.IsVisibleInTree()}, window {frame.GetGlobalRect()})";

        // a drop-down's reaction is its list opening; a tick box's or a toggle's is its change; any other button's is its press
        var popup = button switch { OptionButton o => o.GetPopup(), MenuButton m => m.GetPopup(), _ => null };
        bool toggles = button.ToggleMode && popup is null, was = button.ButtonPressed;
        var grouped = button.ButtonGroup?.GetPressedButton();
        var signal = toggles ? BaseButton.SignalName.Toggled : BaseButton.SignalName.Pressed;
        // a list row takes the press in its own input handler, which stays: its reaction is that handler hearing one press
        bool ownInput = button.ThemeTypeVariation == ReverieStyle.ListRow && button.GetSignalConnectionList(Control.SignalName.GuiInput).Count > 0 && popup is null;
        var aside = new List<(StringName Signal, Callable Handler, uint Flags)>();
        foreach (var name in new[] { BaseButton.SignalName.Pressed, BaseButton.SignalName.Toggled })
            foreach (var c in button.GetSignalConnectionList(name))
            {
                var handler = c["callable"].AsCallable();
                aside.Add((name, handler, c["flags"].AsUInt32()));
                button.Disconnect(name, handler);
            }
        int reactions = 0;
        var count = toggles ? Callable.From((bool _) => { reactions++; }) : Callable.From(() => { reactions++; });
        var heard = Callable.From((InputEvent e) => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) reactions++; });
        if (ownInput)
            button.Connect(Control.SignalName.GuiInput, heard);
        else if (popup is null)
            button.Connect(signal, count);
        else
            popup.Connect(Window.SignalName.AboutToPopup, count);
        var events = new List<string>();
        int frameNo = 0;
        // a drop-down's list takes the keyboard as it opens: that is its reaction
        void Left() { if (popup is null) events.Add($"focus left it in held frame {frameNo}"); }
        void Hidden() { if (!button.IsVisibleInTree()) events.Add($"it was hidden in held frame {frameNo}"); }
        button.FocusExited += Left;
        button.VisibilityChanged += Hidden;

        string Where() => $"rect {(arrives is null ? button.GetGlobalRect().ToString() : "(its own column may reflow)")} scrolled [{string.Join(",", AreasAround(button, frame).Select(a => a.ScrollVertical))}] window {frame.GetGlobalRect()}";
        string before = Where();
        viewport.PushInput(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = MouseButton.Left, ButtonMask = MouseButtonMask.Left, Pressed = true }, false);
        Control? late = null;
        for (frameNo = 1; frameNo <= HeldFrames && IsInstanceValid(button); frameNo++)
        {
            if (frameNo == 2)
                late = arrives?.Invoke();
            await Frames(1);
            if (IsInstanceValid(button) && Where() is var now && now != before && !events.Any(e => e.StartsWith("moved", StringComparison.Ordinal)))
                events.Add($"moved in held frame {frameNo}: {before} -> {now}");
        }
        string release = IsInstanceValid(button) ? $"at release, the pointer at {at}: its rect {button.GetGlobalRect()}, over '{viewport.GuiGetHoveredControl()?.Name}'" : "gone at release";
        // a row that arrived may push the control itself from under the pointer within its own column: that press lands nowhere,
        // as anywhere. A control hidden, or a window or scroll position that moved, is still a fault
        bool pushedAway = late is not null && IsInstanceValid(button) && !button.GetGlobalRect().HasPoint(at);
        viewport.PushInput(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = MouseButton.Left, Pressed = false }, false);
        await Frames(2);

        foreach (var open in viewport.GetEmbeddedSubwindows())
            open.Hide();
        if (IsInstanceValid(button))
        {
            button.FocusExited -= Left;
            button.VisibilityChanged -= Hidden;
            if (ownInput)
                button.Disconnect(Control.SignalName.GuiInput, heard);
            else if (popup is null)
                button.Disconnect(signal, count);
            else
                popup.Disconnect(Window.SignalName.AboutToPopup, count);
            if (button.ToggleMode)
                button.SetPressedNoSignal(was);
            if (grouped is not null && IsInstanceValid(grouped))
                grouped.SetPressedNoSignal(true);
            foreach (var (name, handler, flags) in aside)
                button.Connect(name, handler, flags);
        }
        if (late is not null && IsInstanceValid(late))
        {
            late.GetParent().RemoveChild(late);
            late.QueueFree();
        }
        await Frames(2);
        if ((reactions == 1 || (reactions == 0 && pushedAway)) && events.Count == 0)
            return null;
        return $"reacted {reactions} times; {(events.Count == 0 ? "nothing seen to move" : string.Join("; ", events))}; at press: {before}; {release}";
    }
}
