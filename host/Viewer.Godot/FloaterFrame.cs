// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

/// <summary>
/// One floating panel's frame, built in code from a <see cref="FloaterSpec"/>: a 24-unit title bar (dragged to move it) with a
/// minimize and a close button only, the panel's content below, and a grip in the bottom-right corner (dragged to resize) when
/// the spec allows it. Minimize folds the window up to its title bar; the same button (which then shows restore), or one click on the bar, restores it at the
/// size and place it had. Where it is, whether it is open and whether it is minimized belong to the <see cref="FloaterManager"/>; this only draws that and reports the pointer's drags back to it.
/// Behaviour taken from the usual floating-window conventions, not from any viewer's layout files.
/// </summary>
public partial class FloaterFrame : PanelContainer
{
    /// <summary>The title bar's height, in interface units.</summary>
    public const float TitleBarHeight = 24;

    /// <summary>The gap between the left edge of the title bar and the title.</summary>
    public const float TitleInset = 8;

    private readonly FloaterManager _floaters;
    private readonly string _id;
    private readonly Control? _grip;
    private readonly Control? _foot;
    private readonly FloaterDrag _drag = new();

    public Label Title { get; }
    public Button CloseButton { get; }
    public Button MinimizeButton { get; }
    public VBoxContainer Body { get; }
    public PanelContainer TitleBar { get; }

    /// <summary>True while the window is folded up to its title bar.</summary>
    public bool Minimized => _floaters.IsMinimized(_id);

    private bool _shownMinimized;
    private readonly StringTable _strings;
    private readonly string _title;

    public FloaterFrame(FloaterManager floaters, FloaterSpec spec, StringTable strings)
    {
        _floaters = floaters;
        _id = spec.Id;
        Name = "floater_" + spec.Id;
        string title = strings.Get(spec.TitleKey);
        _strings = strings;
        _title = title;
        AccessibilityName = title;
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        // the manager keeps the window at least spec.MinSize unless the main view is smaller; the engine's own minimum must not
        // hold the window open past the main view, so it asks only for the title bar and the grip
        CustomMinimumSize = new Vector2(0, TitleBarHeight);
        ThemeTypeVariation = UiTheme.WindowPanel;

        Body = new VBoxContainer();
        Body.AddThemeConstantOverride("separation", 0);
        AddChild(Body);
        TitleBar = new PanelContainer { Name = "title_bar", MouseFilter = MouseFilterEnum.Stop, ThemeTypeVariation = UiTheme.TitleBarPanel, CustomMinimumSize = new Vector2(0, TitleBarHeight) };
        var bar = new HBoxContainer { Name = "title_row", MouseFilter = MouseFilterEnum.Ignore };
        TitleBar.AddChild(bar);
        Body.AddChild(TitleBar);
        Title = new Label { Text = title, SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, ThemeTypeVariation = UiTheme.TitleLabel };
        Title.AccessibilityName = title;
        bar.AddChild(new Control { Name = "title_inset", CustomMinimumSize = new Vector2(TitleInset, 0), MouseFilter = MouseFilterEnum.Ignore });
        bar.AddChild(Title);
        MinimizeButton = TitleButton("minimize", UiIcons.Minimize, strings.Get("floater.minimize"));
        MinimizeButton.AccessibilityName = strings.Get("floater.minimize.named", title);
        MinimizeButton.Pressed += ToggleMinimized;
        bar.AddChild(MinimizeButton);
        CloseButton = TitleButton("close", UiIcons.Close, strings.Get("floater.close"));
        CloseButton.AccessibilityName = strings.Get("floater.close.named", title);
        CloseButton.Pressed += () => _floaters.Close(_id);
        bar.AddChild(CloseButton);
        TitleBar.GuiInput += e => OnBarInput(e);

        // a window without the grip's row is resized by its edges and corners alone, and keeps the row's height for its content
        if (spec.Resizable && !spec.GripRow)
            AddResizeHandles();
        else if (spec.Resizable)
        {
            _grip = new Control { Name = "grip", CustomMinimumSize = new Vector2(14, 14), MouseDefaultCursorShape = CursorShape.Fdiagsize, MouseFilter = MouseFilterEnum.Stop };
            _grip.AccessibilityName = strings.Get("floater.resize.named", title);
            _grip.GuiInput += e => OnGripInput(e);
            // the grip is the last row of the panel, at its right edge
            _foot = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End, MouseFilter = MouseFilterEnum.Ignore };
            _foot.AddChild(_grip);
            Body.AddChild(_foot);
            AddResizeHandles();
        }
        GuiInput += e => { if (e is InputEventMouseButton { Pressed: true }) _floaters.Focus(_id); };
    }

    private Button TitleButton(string name, string icon, string tip)
    {
        var b = new Button { Name = name, TooltipText = tip, ThemeTypeVariation = UiTheme.FlatButton, Flat = true, FocusMode = FocusModeEnum.Click };
        b.Icon = IconCache.Get(icon, 14);
        b.ExpandIcon = false;
        b.AddThemeConstantOverride("icon_max_width", 14);
        return b;
    }

    /// <summary>The content of the panel (below the title bar).</summary>
    public void SetContent(Control content)
    {
        content.SizeFlagsVertical = SizeFlags.ExpandFill;
        _pad = new MarginContainer { Name = "content_pad", SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        foreach (var side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
            _pad.AddThemeConstantOverride(side, (int)PanelPadding.Inner);
        _pad.AddChild(content);
        // the content scrolls when the window is smaller than it needs (a small screen or a large interface size), instead of
        // making the window bigger than the screen; at a size that suits the content nothing scrolls and nothing is drawn extra
        var scroll = new ScrollContainer { Name = "content_scroll", SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(_pad);
        Body.AddChild(scroll);
        if (_foot is not null)
            Body.MoveChild(_foot, -1);   // the grip stays the last row
        AddScrollHint(scroll);
    }

    private Label? _hint;
    private Control? _hintPad;
    private Control? _hintRow;
    private ScrollContainer? _hintScroll;
    private bool _watching;

    /// <summary>Where the content is larger than the window, the window says so in words (a thin scroll bar alone is easy to miss):
    /// "Scrolls: more below" while there is more under the view, "Scrolls: more above" at the end, "Scrolls sideways" for a wide page.
    /// The words sit in the grip's row where the window has one, else in a row of their own that exists only while it scrolls.
    /// They follow the layout: each scroll area in the window says when it has laid out its content or been scrolled, which happens
    /// before the frame that shows it is drawn, so nothing is asked on a timer.</summary>
    private void AddScrollHint(ScrollContainer scroll)
    {
        _hintScroll = scroll;
        _hint = new Label { Name = "scroll_hint", AccessibilityName = _strings.Get("floater.scroll.below"), MouseFilter = MouseFilterEnum.Ignore, ThemeTypeVariation = UiTheme.CaptionLabel, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        // the same left margin as the window's content
        var pad = new MarginContainer { Name = "scroll_hint_pad", Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        pad.AddThemeConstantOverride("margin_left", (int)PanelPadding.Inner);
        pad.AddChild(_hint);
        _hintPad = pad;
        if (_foot is not null)
        {
            _foot.AddChild(pad);
            _foot.MoveChild(pad, 0);
        }
        else
        {
            var row = new HBoxContainer { Name = "scroll_hint_row", Visible = false, MouseFilter = MouseFilterEnum.Ignore };
            row.AddChild(pad);
            Body.AddChild(row);
            _hintRow = row;
        }
        VisibilityChanged += WatchWhileShown;
        WatchWhileShown();
    }

    /// <summary>While the window shows, every scroll area in it is watched, also one added later.</summary>
    private void WatchWhileShown()
    {
        if (!IsInsideTree() || !IsVisibleInTree())
        {
            StopWatching();
            return;
        }
        if (!_watching)
        {
            _watching = true;
            GetTree().NodeAdded += OnNodeAdded;
        }
        // nothing is measured here: the areas have not laid out yet, and each says when it has
        foreach (var area in FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>())
            Watch(area);
    }

    private void StopWatching()
    {
        if (!_watching)
            return;
        _watching = false;
        GetTree().NodeAdded -= OnNodeAdded;
    }

    private void OnNodeAdded(Node node)
    {
        if (node is ScrollContainer area && IsAncestorOf(area))
            Watch(area);
    }

    private const string WatchedForScrollWords = "watched_for_scroll_words";

    private void Watch(ScrollContainer area)
    {
        if (area.HasMeta(WatchedForScrollWords))
            return;
        area.SetMeta(WatchedForScrollWords, true);
        area.SortChildren += UpdateScrollHint;
        area.VisibilityChanged += () => { if (!area.IsVisibleInTree()) UpdateScrollHint(); };   // one that appears lays out, and says so then
        area.TreeExited += UpdateScrollHint;
        area.GetVScrollBar().ValueChanged += _ => UpdateScrollHint();
        area.GetHScrollBar().ValueChanged += _ => UpdateScrollHint();
    }

    /// <summary>The words for how the window's content scrolls now: "" when no scroll area in it has more than it shows.</summary>
    internal string ScrollHintText()
    {
        if (_hintScroll is null || !IsInsideTree() || !IsVisibleInTree() || Minimized)
            return "";
        bool down = false, notAtEnd = false, sideways = false;
        foreach (var s in FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>().Where(s => s.IsVisibleInTree()))
        {
            // what the area's content holds beyond what the area shows: the same measure whether or not a scroll bar has been drawn yet
            float moreX = 0, moreY = 0;
            foreach (var c in s.GetChildren().OfType<Control>().Where(c => c.Visible && c is not ScrollBar))
            {
                var held = c.GetCombinedMinimumSize().Max(c.Size);
                moreX = Math.Max(moreX, held.X - s.Size.X);
                moreY = Math.Max(moreY, held.Y - s.Size.Y);
            }
            if (s.VerticalScrollMode != ScrollContainer.ScrollMode.Disabled && moreY > 1)
            {
                down = true;
                var v = s.GetVScrollBar();
                notAtEnd |= v.Value < v.MaxValue - v.Page - 1;
            }
            sideways |= s.HorizontalScrollMode != ScrollContainer.ScrollMode.Disabled && moreX > 1;
        }
        if (down)
            return _strings.Get(notAtEnd ? "floater.scroll.below" : "floater.scroll.above");
        return sideways ? _strings.Get("floater.scroll.sideways") : "";
    }

    /// <summary>The words the window is showing now: "" while it shows none.</summary>
    internal string ShownScrollHint() => _hint is not null && _hint.IsVisibleInTree() ? _hint.Text : "";

    private void UpdateScrollHint()
    {
        if (_hint is null || _hintPad is null || !IsInsideTree() || !IsVisibleInTree())
            return;
        string text = ScrollHintText();
        _hint.Text = text;
        _hint.AccessibilityName = text.Length > 0 ? text : _strings.Get("floater.scroll.below");
        _hintPad.Visible = text.Length > 0;
        if (_hintRow is not null)
            _hintRow.Visible = text.Length > 0;
    }

    /// <summary>A row under the content that does not scroll with it (a dialog's OK and Cancel): it stays in view however small the
    /// window is, as the official floaters keep their buttons on the floater itself, outside any scroll list (floater_color_picker.xml).</summary>
    public void SetFooter(Control footer)
    {
        _footer = new MarginContainer { Name = "footer_pad", SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        foreach (var side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
            _footer.AddThemeConstantOverride(side, (int)PanelPadding.Inner);
        _footer.AddChild(footer);
        Body.AddChild(_footer);
        if (_foot is not null)
            Body.MoveChild(_foot, -1);   // the grip stays the last row
    }

    private MarginContainer? _footer;

    /// <summary>Folds the window up to its title bar, or opens it again.</summary>
    public void ToggleMinimized() => SetMinimized(!Minimized);

    private void SetMinimized(bool on)
    {
        _floaters.SetMinimized(_id, on);
        if (!on)
            _floaters.Focus(_id);
    }

    /// <summary>Draws the window as the manager has it, whole or as its title bar; the shell calls it as it puts the window in place.</summary>
    public void ShowMinimized()
    {
        bool on = Minimized;
        if (on == _shownMinimized)
            return;
        _shownMinimized = on;
        FaceMinimizeButton(on);
        foreach (var child in Body.GetChildren())
            if (child is Control c && c != TitleBar)
                c.Visible = !on;
        CustomMinimumSize = on ? new Vector2(CustomMinimumSize.X, TitleBarHeight) : _restoreMinimum;
        if (_hintRow is not null)
            _hintRow.Visible = false;   // set above with the rest of the body
        UpdateScrollHint();
    }

    /// <summary>The button beside close shows what a press does now: minimize, or restore on a minimized window.</summary>
    private void FaceMinimizeButton(bool minimized)
    {
        var face = FloaterButtons.Minimize(minimized);
        MinimizeButton.Icon = IconCache.Get(face.Icon, 14);
        MinimizeButton.TooltipText = _strings.Get(face.TipKey);
        MinimizeButton.AccessibilityName = _strings.Get(face.NameKey, _title);
    }

    private Vector2 _restoreMinimum;
    private MarginContainer? _pad;

    /// <summary>The size the window needs to show its content without scrolling (title bar, content, grip, frame). Content inside a
    /// scroll area counts at its full size: a scroll area asks for almost nothing itself, so a window of settings in one would
    /// otherwise open needing to scroll.</summary>
    public Vector2 NeededSize()
    {
        var chrome = GetThemeStylebox("panel").GetMinimumSize();
        float h = TitleBar.GetCombinedMinimumSize().Y + (_foot?.GetCombinedMinimumSize().Y ?? 0) + (_footer?.GetCombinedMinimumSize().Y ?? 0);
        // content marked as scrolling is left out of the measure (and put back before anything is drawn), so it never makes the window larger
        var left = new List<Control>();
        foreach (var node in FindChildren("*", "Control", true, false))
            if (node is Control { Visible: true } c && c.HasMeta(ScrollsInsteadOfSizing))
            {
                c.Visible = false;
                left.Add(c);
            }
        Vector2 pad;
        try
        {
            pad = _pad?.GetCombinedMinimumSize() ?? Vector2.Zero;
            if (_pad is not null)
                pad += ScrolledAway(_pad);
            // pages that take turns in one place (Preferences): the window is sized for the largest, not for the one showing now
            foreach (var node in FindChildren("*", "Control", true, false))
            {
                if (node is not Control holder || !holder.HasMeta(SizedForLargestPage))
                    continue;
                var pages = holder.GetChildren().OfType<Control>().Where(p => p.HasMeta(PageAlternative)).ToList();
                var shown = pages.Select(p => p.Visible).ToList();
                // hiding a page takes the keyboard from a control on it (a setting the command list just opened): given back below
                var focused = GetViewport()?.GuiGetFocusOwner();
                try
                {
                    foreach (var page in pages)
                    {
                        foreach (var other in pages)
                            other.Visible = other == page;
                        pad = pad.Max(MeasurePad());
                    }
                }
                finally
                {
                    for (int i = 0; i < pages.Count; i++)
                        pages[i].Visible = shown[i];
                    if (focused is not null && IsInstanceValid(focused) && focused.IsVisibleInTree() && GetViewport()?.GuiGetFocusOwner() != focused)
                        focused.GrabFocus();
                }
            }
        }
        finally
        {
            foreach (var c in left)
                c.Visible = true;
        }
        return new Vector2(pad.X + chrome.X, h + pad.Y + chrome.Y);
    }

    private Vector2 MeasurePad() => _pad is null ? Vector2.Zero : _pad.GetCombinedMinimumSize() + ScrolledAway(_pad);

    /// <summary>Node meta on a container whose children marked <see cref="PageAlternative"/> take turns being shown: the window is sized
    /// for the largest of them.</summary>
    public const string SizedForLargestPage = "sized_for_largest_page";

    /// <summary>Node meta on one of the pages that take turns in a container marked <see cref="SizedForLargestPage"/>.</summary>
    public const string PageAlternative = "page_alternative";

    /// <summary>The name of the node meta that marks content the window does not grow for: it is shown in full by scrolling inside the window.
    /// A window opens at the size the rest of its content needs.</summary>
    public const string ScrollsInsteadOfSizing = "scrolls_instead_of_sizing";

    /// <summary>How much more room the content inside the scroll areas under a node needs than those areas ask for.</summary>
    private static Vector2 ScrolledAway(Node node)
    {
        var extra = Vector2.Zero;
        foreach (var child in node.GetChildren())
        {
            if (child is not Control { Visible: true } c)
                continue;
            Vector2 more = Vector2.Zero;
            if (c is ScrollContainer scroll)
            {
                foreach (var inner in scroll.GetChildren())
                    if (inner is Control { Visible: true } content)
                        more = (content.GetCombinedMinimumSize() - scroll.GetCombinedMinimumSize()).Max(Vector2.Zero);
            }
            else
                more = ScrolledAway(c);
            // children side by side share the height (their widths add); children one under another share the width (their heights add)
            extra = node is HBoxContainer
                ? new Vector2(extra.X + more.X, Math.Max(extra.Y, more.Y))
                : new Vector2(Math.Max(extra.X, more.X), extra.Y + more.Y);
        }
        return extra;
    }

    public override void _EnterTree() => _restoreMinimum = _restoreMinimum == default ? CustomMinimumSize : _restoreMinimum;

    public override void _ExitTree() => StopWatching();

    private void OnBarInput(InputEvent e) => OnDragInput(e, ResizeEdges.None);

    private void OnGripInput(InputEvent e) => OnDragInput(e, ResizeEdges.Right | ResizeEdges.Bottom);

    // the strips along the four edges and the four corners that resize the window, drawn by nothing and laid over the frame's border
    private const float EdgeThickness = 4, CornerSize = 8;
    private Control? _handles;

    private void AddResizeHandles()
    {
        _handles = new Control { Name = "resize_handles", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_handles);
        (string Name, ResizeEdges Edges, CursorShape Cursor)[] spec =
        [
            ("left", ResizeEdges.Left, CursorShape.Hsize), ("right", ResizeEdges.Right, CursorShape.Hsize),
            ("top", ResizeEdges.Top, CursorShape.Vsize), ("bottom", ResizeEdges.Bottom, CursorShape.Vsize),
            ("top_left", ResizeEdges.Left | ResizeEdges.Top, CursorShape.Fdiagsize), ("bottom_right", ResizeEdges.Right | ResizeEdges.Bottom, CursorShape.Fdiagsize),
            ("top_right", ResizeEdges.Right | ResizeEdges.Top, CursorShape.Bdiagsize), ("bottom_left", ResizeEdges.Left | ResizeEdges.Bottom, CursorShape.Bdiagsize),
        ];
        foreach (var (name, edges, cursor) in spec)
        {
            // the title-bar buttons keep their whole area: a strip never takes a click meant for close or minimize
            var h = new FloaterResizeHandle(edges, EdgeThickness, p => MinimizeButton.GetGlobalRect().HasPoint(p) || CloseButton.GetGlobalRect().HasPoint(p))
            {
                Name = "resize_" + name, MouseDefaultCursorShape = cursor,
            };
            var captured = edges;
            h.GuiInput += e => OnDragInput(e, captured);
            _handles.AddChild(h);
        }
        _handles.Resized += PlaceResizeHandles;
    }

    private void PlaceResizeHandles()
    {
        if (_handles is null) return;
        Vector2 s = _handles.Size;
        foreach (var child in _handles.GetChildren())
        {
            if (child is not Control h) continue;
            bool left = h.Name.ToString().Contains("left"), right = h.Name.ToString().Contains("right");
            bool top = h.Name.ToString().Contains("top"), bottom = h.Name.ToString().Contains("bottom");
            bool corner = (left || right) && (top || bottom);
            float cw = corner ? CornerSize : EdgeThickness;
            float x = left ? 0 : right ? s.X - cw : CornerSize;
            float y = top ? 0 : bottom ? s.Y - (corner ? CornerSize : EdgeThickness) : CornerSize;
            float w = corner ? CornerSize : (left || right) ? EdgeThickness : Math.Max(0, s.X - 2 * CornerSize);
            float hgt = corner ? CornerSize : (top || bottom) ? EdgeThickness : Math.Max(0, s.Y - 2 * CornerSize);
            h.Position = new Vector2(x, y);
            h.Size = new Vector2(w, hgt);
        }
    }

    /// <summary>A drag on the title bar (edges None: a move), an edge, a corner or the grip: the window follows the pointer's travel since the press,
    /// for as long as the left button stays held (a step without it ends the drag, whether or not the release reached this window).</summary>
    private void OnDragInput(InputEvent e, ResizeEdges edges)
    {
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } b:
                if (b.Pressed)
                {
                    _floaters.Focus(_id);
                    _drag.Begin(_floaters, _id, edges, b.GlobalPosition.X, b.GlobalPosition.Y);
                }
                else if (_drag.End() && Minimized)
                    SetMinimized(false);   // one click on a minimized window's bar restores it
                break;
            case InputEventMouseMotion m when _drag.Active:
                _drag.Track(_floaters, _id, m.GlobalPosition.X, m.GlobalPosition.Y, (m.ButtonMask & MouseButtonMask.Left) != 0);
                break;
        }
    }
}
