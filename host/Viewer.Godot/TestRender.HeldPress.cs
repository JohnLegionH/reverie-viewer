// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Actions;
using Viewer.Shell;
using Viewer.Shell.Build;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>
    /// --tr-heldpress: what one Ctrl+Z takes back after real gestures. The Build window is in the root window, the viewer's own press
    /// watcher (Main.WatchPresses) tells the edit controller which press is held, and the events are given to the engine (never to the
    /// desktop): a held size spinner is one step; of two drags in the face colour picker Ctrl+Z takes back only the second; two quick
    /// clicks on a spinner are two steps; a press released outside the window does not join the next edit.
    /// </summary>
    private async Task<int> HeldPressRun()
    {
        var strings = StringTable.English();
        UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), 100);
        var root = GetTree().Root;
        var shell = new ShellRoot(new ShellController(strings, () => { })) { ScaleSink = _ => { }, FixedClockText = TestClockText };
        // The interface is in a view of its own that is not on the screen: the engine's held-arrow repeat asks where the pointer is, and for
        // anything on the screen that is the desktop's pointer, which a test never moves. Events are given to the engine and arrive at the
        // root window, where the watcher sees them first, as in the viewer, and are then handed on to the view.
        var view = new SubViewport { Size = (Vector2I)root.GetVisibleRect().Size, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        root.AddChild(view);
        view.AddChild(shell);
        var watched = Main.WatchPresses(root);
        var screen = root.GetFinalTransform();   // the interface's units to the window's pixels
        Window.WindowInputEventHandler hand = e => view.PushInput((InputEvent)e.XformedBy(screen.AffineInverse()));
        root.WindowInput += hand;
        var log = new List<ActionIntent>();
        EditPanel? panel = null;
        var edit = ExampleBuild(shell, strings, "build", p => panel = p, (intent, resize) =>
        {
            log.Add(intent);
            if (intent is UpdateObjectIntent { Scale: { } size })
                resize(size);
        });
        edit.HeldPress = watched;
        shell.Shell.Commands.Register(BuildMenu.UndoCommand, () => edit.Undo());
        shell.Shell.Commands.Register(BuildMenu.RedoCommand, () => edit.Redo());
        BuildMenu.InstallEditing(shell.Shell.Menus, () => true, () => edit, () => edit.Selection.Count > 0);
        shell.ShowWorldRows(true);
        shell.Shell.Floaters.Open(EditPanel.FloaterId);
        await Frames(8);

        var steps = new List<string>();
        var fails = new List<string>();

        async Task Give(InputEvent e)
        {
            Input.ParseInputEvent(e);
            Input.FlushBufferedEvents();
            await Frames(2);
        }
        Task Move(Vector2 p, bool held) => Give(new InputEventMouseMotion { Position = screen * p, GlobalPosition = screen * p, ButtonMask = held ? MouseButtonMask.Left : 0 });
        Task Button(Vector2 p, bool pressed) => Give(new InputEventMouseButton { Position = screen * p, GlobalPosition = screen * p, ButtonIndex = MouseButton.Left, Pressed = pressed, ButtonMask = pressed ? MouseButtonMask.Left : 0 });
        async Task Click(Vector2 p)
        {
            await Move(p, false);
            await Button(p, true);
            await Button(p, false);
        }
        async Task Stroke(Key key, bool ctrl = false)
        {
            await Give(new InputEventKey { Keycode = key, PhysicalKeycode = key, CtrlPressed = ctrl, Pressed = true });
            await Give(new InputEventKey { Keycode = key, PhysicalKeycode = key, CtrlPressed = ctrl, Pressed = false });
        }
        // the messages one Ctrl+Z or Ctrl+Y sends
        async Task<List<ActionIntent>> Chord(Key key)
        {
            int from = log.Count;
            await Stroke(key, ctrl: true);
            return log.Skip(from).ToList();
        }
        // how many steps are left to take back; takes them all, so the next case starts with none
        int Left()
        {
            int n = 0;
            while (n < 100 && edit.Undo())
                n++;
            return n;
        }
        T Find<T>(Node inside, string name) where T : Control => (T)inside.FindChild(name, true, false);
        void Expect(bool ok, string what)
        {
            if (!ok)
                fails.Add(what);
        }

        Find<Button>(panel!, "tab_object").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(6);
        var size = Find<SpinBox>(panel!, "size_x");
        var box = size.GetGlobalRect();
        var up = new Vector2(box.End.X - 6, box.Position.Y + box.Size.Y * 0.25f);

        // 1. a held arrow: the engine repeats the step; the pointer does not move, so the spinner never takes the pointer
        float start = 10f;
        await Move(up, false);
        int from = log.Count;
        await Button(up, true);
        var until = Time.GetTicksMsec() + 8000;
        while (log.Count - from < 4 && Time.GetTicksMsec() < until)
            await Frames(1);
        await Button(up, false);
        int held = log.Count - from;
        var back = await Chord(Key.Z);
        float? to = back.OfType<UpdateObjectIntent>().LastOrDefault()?.Scale?.X;
        int left = Left();
        steps.Add($"held spinner: {held} messages, one Ctrl+Z sent size {to}, {left} steps left");
        Expect(held >= 4, $"held spinner: only {held} messages while held");
        Expect(back.Count == 1 && to == start && left == 0, $"held spinner: one Ctrl+Z sent {back.Count} messages (size {to}, wanted {start}) and left {left} steps, wanted 0");

        // 2. two quick clicks
        from = log.Count;
        await Click(up);
        await Click(up);
        int clicks = log.Count - from;
        left = Left();
        steps.Add($"two clicks: {clicks} messages, {left} steps");
        Expect(clicks == 2 && left == 2, $"two clicks: {clicks} messages in {left} steps, wanted 2 in 2");

        // 3. released outside the window, then an edit that presses no button: a typed number with Enter
        from = log.Count;
        await Move(up, false);
        await Button(up, true);
        await Button(new Vector2(-200, -200), false);
        bool still = Input.IsMouseButtonPressed(MouseButton.Left);
        var line = size.GetLineEdit();
        line.GrabFocus();
        await Frames(2);
        line.SelectAll();
        await Give(new InputEventKey { Keycode = Key.Key4, PhysicalKeycode = Key.Key4, Unicode = '4', Pressed = true });
        await Give(new InputEventKey { Keycode = Key.Key4, PhysicalKeycode = Key.Key4, Unicode = '4', Pressed = false });
        await Stroke(Key.Enter);
        int both = log.Count - from;
        left = Left();
        steps.Add($"released outside: {both} messages, {left} steps, button still held {still}");
        Expect(!still && both == 2 && left == 2, $"released outside: {both} messages in {left} steps (button still held {still}), wanted 2 in 2");

        // 4. two drags in the face colour picker
        Find<Button>(panel!, "tab_texture").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(6);
        await Click(panel!.TextureTab.Colour.GetGlobalRect().GetCenter());
        await Frames(6);
        var picker = ColourPickerWindow.Install(shell);
        // no window of its own between the picker and the interface: it is drawn in whichever window the interface is in, the root window in the viewer
        bool inside = picker.IsVisibleInTree() && shell.IsAncestorOf(picker) && picker.GetViewport() == view;
        Expect(inside, $"colour picker: not drawn inside the interface's window (visible {picker.IsVisibleInTree()}, in the interface {shell.IsAncestorOf(picker)}, in its view {picker.GetViewport() == view})");
        var square = Find<Control>(picker, "colour_square").GetGlobalRect();
        Vector2 At(float x, float y) => square.Position + square.Size * new Vector2(x, y);
        async Task<List<ActionIntent>> Drag(float y)
        {
            int f = log.Count;
            await Move(At(0.2f, y), false);
            await Button(At(0.2f, y), true);
            foreach (var x in new[] { 0.4f, 0.6f, 0.8f })
                await Move(At(x, y), true);
            await Button(At(0.8f, y), false);
            return log.Skip(f).ToList();
        }
        var first = await Drag(0.3f);
        var second = await Drag(0.7f);
        back = await Chord(Key.Z);
        var again = await Chord(Key.Y);
        left = Left();
        steps.Add($"two colour drags: {first.Count} and {second.Count} messages, Ctrl+Z sent {back.Count}, Ctrl+Y sent {again.Count}, {left} steps, picker drawn in the interface's own window {inside}");
        Expect(first.Count > 1 && second.Count > 1, $"colour drags: {first.Count} and {second.Count} messages, wanted several each");
        Expect(back.Count == second.Count && again.SequenceEqual(second) && left == 2,
            $"colour drags: Ctrl+Z sent {back.Count} of the second drag's {second.Count}, Ctrl+Y the second drag {again.SequenceEqual(second)}, {left} steps, wanted 2");

        foreach (var step in steps)
            GD.Print("held press: " + step);
        _result["held_press"] = new Dictionary<string, object?> { ["steps"] = steps, ["problems"] = fails };
        foreach (var f in fails)
            _failures.Add("held press: " + f);
        root.WindowInput -= hand;
        view.QueueFree();
        await Frames(2);
        return _failures.Count == 0 ? 0 : 1;
    }
}
