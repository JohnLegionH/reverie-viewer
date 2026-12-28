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
        VisibilityChanged += WatchWhileShown;
        Resized += LookLater;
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
        // the content scrolls when the window is smaller than it needs (a small screen, or a size the person dragged), instead of
        // making the window bigger than the screen: the scroll bar shows for as long as that is so
        var scroll = new ScrollContainer { Name = "content_scroll", SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(_pad);
        Body.AddChild(scroll);
        if (_foot is not null)
            Body.MoveChild(_foot, -1);   // the grip stays the last row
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
    public Vector2 NeededSize(bool shortLists = false)
    {
        // long lists count at their full height (or at their shortest), whatever they have given up just now
        var lists = Areas().Where(a => a.HasMeta(ListFull)).Select(a => (Area: a, High: a.CustomMinimumSize.Y)).ToList();
        foreach (var (area, _) in lists)
            SetListHeight(area, area.GetMeta(shortLists ? ListShort : ListFull).AsSingle());
        var chrome = GetThemeStylebox("panel").GetMinimumSize();
        float h = TitleBar.GetCombinedMinimumSize().Y + (_foot?.GetCombinedMinimumSize().Y ?? 0) + (_footer?.GetCombinedMinimumSize().Y ?? 0);
        Vector2 pad;
        var held = new List<TabContainer>();
        // laying the window out at other list heights can pull a scrolled area back: where the person had each is put back after
        var scrolled = Areas().Select(a => (Area: a, a.ScrollHorizontal, a.ScrollVertical)).ToList();
        try
        {
            foreach (var tabs in FindChildren("*", "TabContainer", true, false).OfType<TabContainer>().Where(t => !t.UseHiddenTabsForMinSize))
            {
                tabs.UseHiddenTabsForMinSize = true;   // its own smallest size then holds its largest page
                held.Add(tabs);
            }
            // wrapped text keeps the height it had at its old width (its narrowest, before the first layout) until it is laid out
            // again. The window is laid out from its frame down, which has its size from the moment it shows, so that no figure
            // depends on how many frames have passed: without this a window is made for lines it does not have
            LayOut(this);
            // the tab pages not showing count towards the size too, and have had no width yet
            foreach (var tabs in held)
            {
                var shown = tabs.GetCurrentTabControl();
                if (shown is null || shown.Size.X <= 0)
                    continue;
                foreach (var page in tabs.GetChildren().OfType<Control>().Where(p => !p.Visible))
                {
                    page.Size = shown.Size;
                    LayOut(page);
                }
            }
            LayOut(this);   // again: a width given in the first pass can depend on a height that pass corrected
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
                var showing = pages.Where((_, i) => shown[i]).Select(p => p.Size).FirstOrDefault();
                // hiding a page takes the keyboard from a control on it (a setting the command list just opened): given back below
                var focused = GetViewport()?.GuiGetFocusOwner();
                try
                {
                    foreach (var page in pages)
                    {
                        foreach (var other in pages)
                            other.Visible = other == page;
                        // a page not shown yet has no width, and wrapped text on it would ask for a line a word
                        if (showing.X > 0)
                        {
                            page.Size = showing;
                            LayOut(page);
                        }
                        pad = pad.Max(PageNeeds(page, showing));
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
            foreach (var tabs in held)
                tabs.UseHiddenTabsForMinSize = false;
            if (!shortLists)
            {
                _measured.Clear();
                foreach (var (id, size) in ContentSizes())
                    _measured[id] = size;
            }
            foreach (var (area, high) in lists)
                SetListHeight(area, high);
            if (lists.Count > 0)
                LayOut(this);   // the lists have their own heights again, now and not a frame on
            foreach (var (area, across, down) in scrolled)
                (area.ScrollHorizontal, area.ScrollVertical) = (across, down);
        }
        return new Vector2(pad.X + chrome.X, h + pad.Y + chrome.Y);
    }

    // the containers under a node place their children now, not at the end of the frame, so wrapped text has its width
    private static void LayOut(Node node)
    {
        if (node is Container container)
            container.Notification((int)Container.NotificationSortChildren);
        else if (node is Label { AutowrapMode: not TextServer.AutowrapMode.Off } label)
            label.UpdateMinimumSize();   // it keeps the height it had at its old width until told
        foreach (var child in node.GetChildren())
            if (child is Control { Visible: true })
                LayOut(child);
    }

    private Vector2 MeasurePad() => _pad is null ? Vector2.Zero : _pad.GetCombinedMinimumSize() + ScrolledAway(_pad);

    // A page that fills what is left beside other things and scrolls sideways asks for no width of its own, so the width of its content
    // goes beside those things, not on top of the width its column asks for.
    private Vector2 PageNeeds(Control page, Vector2 showing)
    {
        var need = MeasurePad();
        if (_pad is null || !page.HasMeta(FillsItsColumn) || page is not ScrollContainer area)
            return need;
        // before the first layout the room beside the page is not known: only what the column itself asks for counts
        if (showing.X <= 0)
            return need;
        foreach (var content in area.GetChildren().OfType<Control>().Where(c => c.Visible && c is not ScrollBar))
            need.X = Math.Max(need.X, _pad.Size.X - showing.X + content.GetCombinedMinimumSize().X + ScrolledAway(content).X);
        return need;
    }

    /// <summary>Node meta on a container whose children marked <see cref="PageAlternative"/> take turns being shown: the window is sized
    /// for the largest of them.</summary>
    public const string SizedForLargestPage = "sized_for_largest_page";

    /// <summary>Node meta on one of the pages that take turns in a container marked <see cref="SizedForLargestPage"/>.</summary>
    public const string PageAlternative = "page_alternative";

    /// <summary>Node meta on such a page when it takes all the width left beside the window's other parts and scrolls sideways.</summary>
    public const string FillsItsColumn = "fills_its_column";


    /// <summary>Node meta on a scroll area that is a long list: it scrolls inside itself, shows at least
    /// <see cref="ListRows"/> rows, and the window does not grow for the rest.</summary>
    public const string ScrollingList = "scrolling_list";

    /// <summary>The fewest rows a long list shows.</summary>
    public const int ListRows = 6;

    /// <summary>The fewest rows a long list is shortened to where the view is too short for all of the window.</summary>
    public const int ShortListRows = 2;

    private const string ListFull = "scrolling_list_full", ListShort = "scrolling_list_short";

    /// <summary>Makes a scroll area a long list of the rows in <paramref name="body"/>: it keeps the height of
    /// <see cref="ListRows"/> rows, loaded or not, and gives rows up, down to <see cref="ShortListRows"/>, only where its window
    /// cannot be made tall enough for everything.</summary>
    public static void MakeLongList(ScrollContainer area, Container body)
    {
        area.SetMeta(ScrollingList, true);
        void Hold()
        {
            var rows = body.GetChildren().OfType<Control>().Where(c => c.Visible && !c.IsQueuedForDeletion()).Take(ListRows).Select(r => r.GetCombinedMinimumSize().Y).ToArray();
            // rows not there yet are taken to be as tall as those that are, or as one button
            float row = rows.Length > 0 ? rows.Max()
                : area.GetThemeStylebox("normal", "Button").GetMinimumSize().Y + area.GetThemeFont("font", "Button").GetHeight(area.GetThemeFontSize("font_size", "Button"));
            float gap = body.GetThemeConstant("separation");
            float High(int count) => rows.Take(count).Sum() + row * Math.Max(0, count - rows.Length) + gap * (count - 1);
            float full = High(ListRows);
            float was = area.HasMeta(ListFull) ? area.GetMeta(ListFull).AsSingle() : -1;
            area.SetMeta(ListFull, full);
            area.SetMeta(ListShort, High(ShortListRows));
            if (Math.Abs(was - full) > 0.5f)
                SetListHeight(area, full);
        }
        body.MinimumSizeChanged += Hold;
        area.ThemeChanged += Hold;
        Hold();
    }

    private static void SetListHeight(ScrollContainer area, float high)
    {
        if (Math.Abs(area.CustomMinimumSize.Y - high) > 0.5f)
            area.CustomMinimumSize = new Vector2(area.CustomMinimumSize.X, high);
    }

    private IEnumerable<ScrollContainer> Areas() => FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>();

    private static Control? ContentOf(ScrollContainer area) => area.GetChildren().OfType<Control>().FirstOrDefault(c => c.Visible && c is not ScrollBar);

    /// <summary>Where the window is too short for everything, its long lists give up rows before any page scrolls: each is as
    /// tall as the scroll areas around it leave room for, between its short and its full height. Buttons and settings keep theirs.</summary>
    private void ShortenLists()
    {
        foreach (var list in Areas().Where(a => a.HasMeta(ListFull) && a.IsVisibleInTree()))
        {
            float over = 0;
            float? spare = null;
            for (Node? up = list.GetParent(); up is not null && up != this; up = up.GetParent())
            {
                if (up is not ScrollContainer area || ContentOf(area) is not { } content)
                    continue;
                float room = area.Size.Y - content.GetCombinedMinimumSize().Y;
                over += Math.Max(0, -room);
                spare ??= Math.Max(0, room);
            }
            float high = list.CustomMinimumSize.Y + (over > 0.5f ? -over : spare ?? 0);
            SetListHeight(list, Math.Clamp(high, list.GetMeta(ListShort).AsSingle(), list.GetMeta(ListFull).AsSingle()));
        }
    }

    // what each scroll area's content measured when the window was last sized for it, lists at their full height
    private readonly Dictionary<ulong, Vector2> _measured = new();

    /// <summary>Raised when something in the window has come to need more room than when it was last measured: rows that
    /// arrived, a line that wrapped onto another.</summary>
    public event Action? ContentGrew;

    private static ScrollContainer? AreaOf(Node node)
    {
        for (var up = node.GetParent(); up is not null; up = up.GetParent())
            if (up is ScrollContainer area)
                return area;
        return null;
    }

    /// <summary>Raised when the person lets go of an edge or corner they were dragging.</summary>
    public event Action? EdgeDragEnded;

    private Dictionary<ulong, Vector2> ContentSizes()
    {
        var sizes = new Dictionary<ulong, Vector2>();
        foreach (var area in Areas())
        {
            if (area.HasMeta(ScrollingList) || ContentOf(area) is not { } content)
                continue;
            // only the lists whose height this content's own size holds: one inside a further scroll area (a tab's page) is that
            // area's, and adding it here too would read as growth every time, and the window would be measured again without end
            float given = content.FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>()
                .Where(a => a.HasMeta(ListFull) && AreaOf(a) == area)
                .Sum(a => Math.Max(0, a.GetMeta(ListFull).AsSingle() - a.CustomMinimumSize.Y));
            sizes[area.GetInstanceId()] = content.GetCombinedMinimumSize() + new Vector2(0, given);
        }
        return sizes;
    }

    private bool _watching, _lookDue;

    /// <summary>While the window shows, every scroll area in it is watched, also one added later: each says when it has laid
    /// its content out again.</summary>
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
        foreach (var area in Areas())
            Watch(area);
        LookLater();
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

    private const string Watched = "watched_for_content";

    private void Watch(ScrollContainer area)
    {
        if (area.HasMeta(Watched))
            return;
        area.SetMeta(Watched, true);
        area.SortChildren += LookLater;
    }

    // a mouse button is down: nothing in the window moves, grows or is measured until it comes up, so what was pressed is still
    // where it was (measuring shows each page of a tabbed window in turn, which would take the press from a control on one)
    private bool _held, _lookWaiting;

    /// <summary>True while a mouse button is down.</summary>
    public bool Held => _held;

    public override void _Input(InputEvent e)
    {
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right or MouseButton.Middle } button)
            _held = button.Pressed || button.ButtonMask != 0;   // one button up while another is still down
        else if (e is InputEventMouseMotion { ButtonMask: 0 })
            _held = false;   // a release that went elsewhere (to a list that opened under the pointer)
        else
            return;
        _floaters.Held = _held;
        if (_held || !_lookWaiting)
            return;
        _lookWaiting = false;
        LookLater();
    }

    // once per frame however many areas laid out
    private void LookLater()
    {
        if (_lookDue)
            return;
        _lookDue = true;
        EngineCalls.Post(Look);
    }

    private void Look()
    {
        _lookDue = false;
        if (!IsInstanceValid(this) || !IsInsideTree() || !IsVisibleInTree() || Minimized)
            return;
        if (_held)
        {
            if (_drag.Active)
                ShortenLists();   // this window's own edge is being dragged: its lists follow it
            _lookWaiting = true;   // looked at again as the button comes up
            return;
        }
        ShortenLists();
        if (_measured.Count > 0 && ContentSizes().Any(s => !_measured.TryGetValue(s.Key, out var was) || s.Value.X > was.X + 0.5f || s.Value.Y > was.Y + 0.5f))
            ContentGrew?.Invoke();
    }

    public override void _ExitTree() => StopWatching();

    /// <summary>How much more room the content inside the scroll areas under a node needs than those areas ask for.</summary>
    private static Vector2 ScrolledAway(Node node)
    {
        var extra = Vector2.Zero;
        foreach (var child in node.GetChildren())
        {
            // a tab container's pages take turns in one place, so those not showing count too
            if (child is not Control c || (!c.Visible && node is not TabContainer))
                continue;
            Vector2 more = Vector2.Zero;
            if (c is ScrollContainer scroll)
            {
                // the area's content with whatever the areas inside it hold; a long list asks for its rows and no more
                if (!scroll.HasMeta(ScrollingList))
                    foreach (var inner in scroll.GetChildren())
                        if (inner is Control { Visible: true } content && content is not ScrollBar)
                            more = (content.GetCombinedMinimumSize() + ScrolledAway(content) - scroll.GetCombinedMinimumSize()).Max(Vector2.Zero);
            }
            else
                more = ScrolledAway(c);
            if (c.HasMeta(FillsItsColumn))
                more.X = 0;   // the width of such a page is worked out beside its column (PageNeeds)
            if (node is TabContainer)
            {
                extra = extra.Max(more);
                continue;
            }
            // children side by side share the height (their widths add); children one under another share the width (their heights add)
            extra = node is HBoxContainer
                ? new Vector2(extra.X + more.X, Math.Max(extra.Y, more.Y))
                : new Vector2(Math.Max(extra.X, more.X), extra.Y + more.Y);
        }
        return extra;
    }

    public override void _EnterTree() => _restoreMinimum = _restoreMinimum == default ? CustomMinimumSize : _restoreMinimum;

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
                else
                {
                    if (_drag.End() && Minimized)
                        SetMinimized(false);   // one click on a minimized window's bar restores it
                    else if (edges != ResizeEdges.None)
                        EdgeDragEnded?.Invoke();   // measured again at the width it has now
                }
                break;
            case InputEventMouseMotion m when _drag.Active:
                _drag.Track(_floaters, _id, m.GlobalPosition.X, m.GlobalPosition.Y, (m.ButtonMask & MouseButtonMask.Left) != 0);
                break;
        }
    }
}
