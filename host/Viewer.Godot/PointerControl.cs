// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

/// <summary>
/// The only code that asks the engine to hold, hide or move the system pointer; everything else goes through <see cref="Gate"/>.
/// In a test viewer it also covers the one control that captures the pointer inside the engine: a SpinBox, when the left button
/// is dragged on it (scene/gui/spin_box.cpp, gui_input). Its gui_input signal comes first, and an accepted event does not reach
/// the engine's own handling.
/// </summary>
public static class PointerControl
{
    /// <summary>Until <see cref="Install"/> runs, nothing is passed to the engine.</summary>
    public static PointerGate Gate { get; private set; } = new(true, _ => { }, (_, _) => { });

    public static void Install(Node host, bool developmentBuild, string[] userArguments, Action<string, bool> requested)
    {
        Gate = new PointerGate(PointerGate.IsTestViewer(developmentBuild, userArguments),
            captured => global::Godot.Input.MouseMode = captured ? global::Godot.Input.MouseModeEnum.Captured : global::Godot.Input.MouseModeEnum.Visible,
            (x, y) => host.GetViewport().WarpMouse(new Vector2(x, y)))
        { Requested = requested };
        if (Gate.TestViewer)
            host.GetTree().NodeAdded += Cover;
    }

    private static void Cover(Node node)
    {
        if (node is not SpinBox box)
            return;
        box.GuiInput += e =>
        {
            if (Gate.TakesNumberBoxDrag(e is InputEventMouseMotion, e is InputEventMouseMotion m && (m.ButtonMask & MouseButtonMask.Left) != 0))
                box.AcceptEvent();
        };
    }
}
