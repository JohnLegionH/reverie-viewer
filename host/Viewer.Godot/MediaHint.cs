// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Godot;

namespace Viewer.Godot;

/// <summary>
/// The small note that follows the pointer over a face that has media: what a click on it does (play, or stop). It takes no input, sits above the
/// world and is kept inside the window. Main thread only.
/// </summary>
public sealed partial class MediaHint : PanelContainer
{
    private readonly Label _label;

    public MediaHint()
    {
        Name = "media_hint";
        MouseFilter = MouseFilterEnum.Ignore;
        ZIndex = 100;
        Visible = false;
        _label = new Label { Name = "text", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_label);
    }

    /// <summary>The words now shown (empty while hidden).</summary>
    public string Text => Visible ? _label.Text : "";

    /// <summary>Shows the note beside <paramref name="pointer"/>, below and to the right of it, moved back inside <paramref name="view"/> when it would run out.</summary>
    public void ShowAt(string text, Vector2 pointer, Vector2 view)
    {
        _label.Text = text;
        AccessibilityName = text;
        Visible = true;
        ResetSize();
        var size = GetCombinedMinimumSize();
        var at = pointer + new Vector2(18, 22);
        if (at.X + size.X > view.X)
            at.X = Mathf.Max(0, pointer.X - size.X - 6);
        if (at.Y + size.Y > view.Y)
            at.Y = Mathf.Max(0, pointer.Y - size.Y - 6);
        Position = at;
    }

    public void Clear() => Visible = false;
}
