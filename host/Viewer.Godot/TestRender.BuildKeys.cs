// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Shell;
using Viewer.Shell.Build;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>
    /// --tr-buildkeys: the keyboard after a value is set in the Build window. The events go into the view's own input path with a pointer
    /// position, and the pointer stays over the window: after each way of setting a value (a typed number with Enter or the keypad's
    /// Enter, a name, an arrow step, a tick box, a drop-down, Paste) no text box holds the keyboard unless one is being typed in, the
    /// object stays selected, and Ctrl+Z and Ctrl+Y reach the Undo and Redo commands. While a box is being typed in, Ctrl+Z stays with it.
    /// </summary>
    private async Task<int> BuildKeysRun()
    {
        var strings = StringTable.English();
        UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), 100);
        var rig = MakeRig(new Vector2I(1920, 1009));
        var shell = new ShellRoot(new ShellController(strings, () => { })) { FixedClockText = TestClockText };
        rig.Viewport.AddChild(shell);
        EditPanel? panel = null;
        var edit = ExampleBuild(shell, strings, "build", p => panel = p);
        int undone = 0, redone = 0;
        shell.Shell.Commands.Register(BuildMenu.UndoCommand, () => undone++);
        shell.Shell.Commands.Register(BuildMenu.RedoCommand, () => redone++);
        BuildMenu.InstallEditing(shell.Shell.Menus, () => true, () => edit, () => edit.Selection.Count > 0);
        shell.ShowWorldRows(true);
        shell.Shell.Floaters.Open(EditPanel.FloaterId);
        await Frames(8);

        var vp = rig.Viewport;
        var at = Vector2.Zero;
        T Find<T>(string name) where T : Control => (T)panel!.FindChild(name, true, false);
        string Holder() => vp.GuiGetFocusOwner() is { } h ? $"{h.GetType().Name} '{h.GetParent()?.Name}/{h.Name}'" : "nothing";

        async Task Move(Vector2 p)
        {
            vp.PushInput(new InputEventMouseMotion { Position = p, GlobalPosition = p, Relative = p - at });
            at = p;
            await Frames(2);
        }
        async Task Click(Vector2 p)
        {
            await Move(p);
            vp.PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, ButtonIndex = MouseButton.Left, ButtonMask = MouseButtonMask.Left, Pressed = true });
            await Frames(3);
            vp.PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, ButtonIndex = MouseButton.Left, Pressed = false });
            await Frames(3);
        }
        async Task Stroke(Key key, char typed = '\0', bool ctrl = false)
        {
            vp.PushInput(new InputEventKey { Keycode = key, PhysicalKeycode = key, Unicode = typed, CtrlPressed = ctrl, Pressed = true });
            await Frames(3);
            vp.PushInput(new InputEventKey { Keycode = key, PhysicalKeycode = key, CtrlPressed = ctrl, Pressed = false });
            await Frames(3);
        }
        async Task Chord(Key key)
        {
            vp.PushInput(new InputEventKey { Keycode = Key.Ctrl, PhysicalKeycode = Key.Ctrl, CtrlPressed = true, Pressed = true });
            await Stroke(key, ctrl: true);
            vp.PushInput(new InputEventKey { Keycode = Key.Ctrl, PhysicalKeycode = Key.Ctrl, Pressed = false });
            await Frames(2);
        }
        async Task Type(string text)
        {
            foreach (char c in text)
                await Stroke(c == '.' ? Key.Period : c == ' ' ? Key.Space : (Key)char.ToUpperInvariant(c), c);
        }
        async Task Tab(string tab)
        {
            Find<Button>("tab_" + tab).EmitSignal(BaseButton.SignalName.Pressed);
            await Frames(6);
        }
        async Task Check(string how, bool mayHold = false)
        {
            await Move(at + new Vector2(2, 1));   // the pointer stays over the window
            string holder = Holder();
            bool typing = vp.GuiGetFocusOwner() is LineEdit { Editable: true } or TextEdit { Editable: true };
            int u = undone, r = redone;
            await Chord(Key.Z);
            await Chord(Key.Y);
            GD.Print($"build keys: {how}: keyboard {holder}; selected {edit.Selection.Count}; Ctrl+Z ran Undo {undone - u}, Ctrl+Y ran Redo {redone - r}");
            if (edit.Selection.Count != 1)
                _failures.Add($"{how}: {edit.Selection.Count} objects selected");
            if (typing && !mayHold)
                _failures.Add($"{how}: {holder} still has the keyboard");
            if (undone - u != 1 || redone - r != 1)
                _failures.Add($"{how}: Ctrl+Z ran Undo {undone - u} times and Ctrl+Y Redo {redone - r} times (keyboard {holder})");
        }
        Vector2 Middle(Control c) => c.GetGlobalRect().GetCenter();
        async Task TypeInto(Control box, string value, Key enter)
        {
            await Click(Middle(box));
            await Chord(Key.A);
            await Type(value);
            await Stroke(enter);
        }

        await Tab("object");
        var size = Find<SpinBox>("size_x");
        await TypeInto(size.GetLineEdit(), "2.5", Key.Enter);
        await Check("number, Enter");
        await TypeInto(size.GetLineEdit(), "3.5", Key.KpEnter);
        await Check("number, keypad Enter");
        await TypeInto(size.GetLineEdit(), "3.5", Key.Enter);
        await Check("the same number again, Enter");
        var sizeRect = size.GetGlobalRect();
        await Click(new Vector2(sizeRect.End.X - 6, sizeRect.Position.Y + sizeRect.Size.Y * 0.25f));
        await Check("arrow step");
        await TypeInto(size.GetLineEdit(), "1.5", Key.Enter);
        await Click(Middle(Find<Button>("copy_size")));
        await Click(Middle(Find<Button>("paste_size")));
        await Check("Copy and Paste");

        // while a box is being typed in, Ctrl+Z is the box's own
        await Click(Middle(size.GetLineEdit()));
        await Chord(Key.A);
        await Type("7");
        int before = undone;
        await Chord(Key.Z);
        GD.Print($"build keys: typing in a box: Ctrl+Z ran Undo {undone - before}, box '{size.GetLineEdit().Text}'");
        if (undone != before)
            _failures.Add("typing in a box: Ctrl+Z ran the build Undo");
        if (size.GetLineEdit().Text == "7")
            _failures.Add("typing in a box: Ctrl+Z did not undo the typing");
        await Stroke(Key.Enter);

        await Tab("general");
        await TypeInto(Find<LineEdit>("name"), "Box", Key.Enter);
        await Check("name, Enter");
        var click = Find<OptionButton>("click_action");
        await Click(Middle(click));
        await Stroke(Key.Down);
        await Stroke(Key.Down);
        await Stroke(Key.Enter);
        await Check("drop-down");
        await TypeInto(Find<SpinBox>("sale_price").GetLineEdit(), "5", Key.Enter);
        await Check("price, Enter");

        await Tab("object");
        var locked = panel!.FindChild("phantom", true, false) as CheckBox;
        await Click(Middle(locked!));
        await Check("tick box");

        // the Build window's search box keeps the keyboard after Enter but is no longer being typed in
        await TypeInto(Find<LineEdit>("build_search"), "size", Key.Enter);
        var search = Find<LineEdit>("build_search");
        await Check("search box, Enter", mayHold: !search.IsEditing());
        search.Text = string.Empty;
        search.ReleaseFocus();
        // Enter once more after a value opens the chat bar: it holds the keyboard with nothing typed and nothing to undo
        shell.SetConnected(true);
        shell.Chat.Input.Editable = true;   // no session here: the bar is switched on as a session would leave it
        shell.Chat.Input.GrabFocus();
        await Frames(6);
        if (vp.GuiGetFocusOwner() != shell.Chat.Input)
            _failures.Add($"empty chat bar: the chat bar did not take the keyboard ({Holder()})");
        await Check("empty chat bar", mayHold: true);
        // with something typed, Ctrl+Z is the chat bar's own again
        await Type("hi");
        int chatBefore = undone;
        await Chord(Key.Z);
        GD.Print($"build keys: typed chat: Ctrl+Z ran Undo {undone - chatBefore}, chat '{shell.Chat.Input.Text}'");
        if (undone != chatBefore)
            _failures.Add("typed chat: Ctrl+Z ran the build Undo");

        foreach (var f in _failures)
            GD.Print("FAIL " + f);
        GD.Print($"build keys: {_failures.Count} failures");
        shell.QueueFree();
        rig.Viewport.QueueFree();
        return _failures.Count == 0 ? 0 : 1;
    }
}
