// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

/// <summary>
/// The window frame, built in code from a <see cref="ShellController"/>, top to bottom: the top bar (the app menu and the official
/// top-level menus, Back, Home and the location field in the world, and the status area), the main view, the chat bar when a session
/// is in the world, and the dock floating 14 above the bottom row over the world. The floaters sit above everything. The main view and
/// the floater layer let the pointer through to the world wherever nothing is drawn, so the camera keeps its mouse. Every text comes
/// from the string table and every control has an accessible name. Where things go is decided by the controller (tested without the
/// engine); this draws it. No layout file of any viewer is used.
/// </summary>
public partial class ShellRoot : Control
{
    private readonly StringTable _strings;
    private readonly Control _floaterLayer;
    private readonly Dictionary<string, FloaterFrame> _frames = new();
    private PopupMenu? _dockMenu;
    private bool _connected;

    /// <summary>The id of the top menu open now, or null.</summary>
    public string? OpenMenu => TopBar.Menus.OpenMenu is { } i && i < TopBar.Menus.Menus.Count ? TopBar.Menus.Menus[i].Id : null;

    /// <summary>The ids of the top menus whose dropdown is on screen (for the automation's check).</summary>
    public string[] VisibleMenus() => TopBar.Menus.Popups.Where(p => p.Visible).Select(p => p.Name.ToString()).ToArray();

    public ShellController Shell { get; }

    /// <summary>Where the interface scale goes when it changes: null means the window's content scale factor (the running viewer);
    /// a render case that draws the shell in a sub-viewport sets its own, so the main window is left alone.</summary>
    public Action<float>? ScaleSink { get; set; }

    /// <summary>How many rows the dock takes at the current width (it wraps before any button is hidden).</summary>
    public int DockRows { get; private set; } = 1;

    /// <summary>The region between the bars: the login screen and, later, the world's own overlays go here.</summary>
    public Control MainView { get; }

    /// <summary>Over the windows and placed as the main view is: the right-click menu. A press is picked by tree order, not by what is
    /// drawn on top, so a menu below the window layer could not be pressed where it lies over a window.</summary>
    public Control MenuLayer { get; }

    public TopBar TopBar { get; }

    /// <summary>The top bar's menu bar.</summary>
    public RvMenuBar Menu => TopBar.Menus;

    public DockModel DockModel { get; }
    public Dock Dock { get; }

    /// <summary>The row at the dock's end where an add-on's older quick controls go.</summary>
    public HBoxContainer ToolbarRow => Dock.QuickRow;
    public ChatBar Chat { get; }

    /// <summary>An add-on's dock button was clicked, or an entry of its menu chosen (the entry's index; -1 for the click).</summary>
    public event Action<DockItem, int>? AddonDockUsed;

    public IReadOnlyDictionary<string, FloaterFrame> Frames => _frames;

    /// <summary>The layer for the modal alert, over the whole window. It is kept the shell's last child (the alert moves it to the front when it
    /// opens): the engine hands a click to the last control in the tree under the pointer, whatever the drawing order, so the alert's dim and
    /// buttons take the clicks before the dock, the bars and any window. Its draw order also puts it over the right-click menu.</summary>
    public Control ModalLayer { get; }

    /// <summary>The part of the window the alert is placed in: the world view between the bars, and the dock's rectangle while it shows.</summary>
    public (UiRect Main, UiRect? Dock) ModalSpace() =>
        (new UiRect(MainArea.Position.X, MainArea.Position.Y, MainArea.Size.X, MainArea.Size.Y),
         _inWorld ? new UiRect(Dock.Position.X, Dock.Position.Y, Dock.Size.X, Dock.Size.Y) : null);

    private bool _inWorld, _dockHiddenForAlert;

    /// <summary>Hides the dock while an alert that has no room above it shows (the dim covers the dock then, and it takes no clicks), and
    /// shows it again after.</summary>
    public void HideDockForAlert(bool hidden)
    {
        _dockHiddenForAlert = hidden;
        Dock.Visible = _inWorld && !hidden;
    }

    /// <summary>The part of the window the bars leave (interface units, as laid out last): what a picture of the world shows between the menu rows and the chat row and toolbar.</summary>
    public Rect2 MainArea { get; private set; }

    public ShellRoot(ShellController shell)
    {
        Shell = shell;
        _strings = shell.Strings;
        Name = "shell";
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;

        MainView = new Control { Name = "main_view", MouseFilter = MouseFilterEnum.Ignore };
        MainView.AccessibilityName = _strings.Get("shell.main");
        AddChild(MainView);

        Chat = new ChatBar(_strings) { Visible = false };
        AddChild(Chat);

        // the dock floats over the world, centred, 14 above the bottom row
        DockModel = DockModel.Standard();
        // the dock shows in the world only: before a login its buttons have nothing to open, and floating over the login screen it
        // would cover the login form
        Dock = new Dock(DockModel, _strings) { IsOpen = DockItemOpen, Visible = false };
        Dock.Clicked += OnDockClicked;
        Dock.MenuRequested += OpenDockMenu;
        DockModel.Changed += () => { if (IsInsideTree()) ApplyLayout(); };
        AddChild(Dock);

        _menuRefresh = new MenuRefreshGate(() => TopBar.MenuOpen, DrawMenus);
        TopBar = new TopBar(_strings, TopMenus());
        TopBar.ShowPlace(false);
        TopBar.Rearranged += () => { if (IsInsideTree()) ApplyLayout(); };
        TopBar.MenusClosed += () => Callable.From(_menuRefresh.MenuClosed).CallDeferred();   // not inside the closing menu's own signal
        AddChild(TopBar);
        // feature code adds its menus and entries when it is ready, after the frame is drawn: draw them again then
        shell.Menus.Changed += RebuildMenus;
        Theme = ShellTheme.Build(UiTheme.Tokens);
        UiTheme.Changed += OnThemeChanged;
        Restyle();
        SetConnected(false);

        _floaterLayer = new Control { Name = "floaters", MouseFilter = MouseFilterEnum.Ignore };
        _floaterLayer.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_floaterLayer);
        MenuLayer = new Control { Name = "menu_layer", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(MenuLayer);
        foreach (var spec in shell.Floaters.Specs)
            AddFrame(spec);
        shell.Floaters.Changed += SyncFloaters;
        // a window is made large enough for its content each time it opens, so a closed one is measured again at its next opening
        shell.Floaters.Closed += id => { _fitted.Remove(id); _fits.Cancel(id); _resizeEnded.Remove(id); _waiting.Remove(id); };

        ModalLayer = new Control { Name = "modal_layer", MouseFilter = MouseFilterEnum.Ignore, ZIndex = 200 };
        ModalLayer.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(ModalLayer);

        // the chat bar grows upward over the view, so it draws over the windows there and takes the pointer first
        MoveChild(Chat, _floaterLayer.GetIndex());
        Chat.HeightChanged += () => { if (IsInsideTree()) ApplyLayout(); };

        shell.Focus.TextReleaseRequested += () => GetViewport()?.GuiReleaseFocus();
    }

    /// <summary>The grid's name in the status area (null: none yet).</summary>
    public void SetBrand(string? gridName) => TopBar.SetGrid(gridName);

    /// <summary>The location field's text (null: no region yet).</summary>
    public void SetLocation(LocationParts? parts) => TopBar.Location.Show(parts);

    /// <summary>Shows the world's parts of the frame (Back, Home, the location field and the chat bar) while a session is in the world.</summary>
    public void ShowWorldRows(bool inWorld)
    {
        if (_inWorld && !inWorld)
        {
            // as the official viewer goes back to its login screen (llstartup.cpp, reset_login): the in-world menus and every window go
            CloseEngineWindows();
            _menuHold = _worldExit.Leave(Shell.Floaters);
            _menuRefresh.Force();
        }
        if (inWorld && _menuHold is not null)
        {
            _menuHold = null;
            _menuRefresh.Force();
        }
        _inWorld = inWorld;
        Chat.Visible = inWorld;
        Dock.Visible = inWorld && !_dockHiddenForAlert;
        TopBar.ShowPlace(inWorld);
        Shell.Chrome = new ChromeRows(Toolbar: false, NavBar: false, ChatBar: inWorld);
        if (IsInsideTree())
            ApplyLayout();
    }

    private PanelContainer? _caption;
    private SceneTreeTimer? _captionTimer;

    /// <summary>A short caption near the top centre for four seconds (spec 8's visual cue), such as what Check for updates found.</summary>
    public void ShowNotice(string text)
    {
        if (_caption is null)
        {
            _caption = new PanelContainer { Name = "caption", ThemeTypeVariation = ReverieStyle.Pill, MouseFilter = MouseFilterEnum.Ignore };
            _caption.AddChild(new Label { Name = "text", ThemeTypeVariation = ReverieStyle.Status, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore });
            AddChild(_caption);
        }
        var label = _caption.GetNode<Label>("text");
        label.Text = text;
        label.AccessibilityName = text;
        _caption.Visible = true;
        _caption.ResetSize();
        var size = _caption.GetCombinedMinimumSize();
        _caption.Size = size;
        _caption.Position = new Vector2(MathF.Round((GetViewportRect().Size.X - size.X) / 2), MainArea.Position.Y + 12);
        var timer = _captionTimer = GetTree().CreateTimer(4);
        timer.Timeout += () => { if (_captionTimer == timer && _caption is not null) _caption.Visible = false; };
    }

    /// <summary>The connection state in the status area.</summary>
    public void SetConnected(bool connected)
    {
        _connected = connected;
        TopBar.SetConnection(_strings.Get(connected ? "status.connected" : "status.disconnected"), connected);
    }

    /// <summary>Unread notices: the Notices button shows attention and the count (0: none).</summary>
    public void SetUnread(int count)
    {
        if (DockModel.Item("notices") is { } notices)
            DockModel.SetAttention(notices, count > 0, count > 0 ? count : null);
    }

    /// <summary>Unread conversations: the Convos button shows attention until it is opened (0: none).</summary>
    public void SetUnreadConversations(int count)
    {
        if (DockModel.Item("convos") is { } convos)
            DockModel.SetAttention(convos, count > 0, count > 0 ? count : null);
    }

    /// <summary>Builds the engine theme again from the current tokens, applies the UI scale and redraws what draws itself.</summary>
    private void OnThemeChanged()
    {
        Theme = ShellTheme.Build(UiTheme.Tokens);
        Restyle();
        if (IsInsideTree())
        {
            ApplyScale();
            ApplyLayout();
        }
        Redraw(this);
    }

    /// <summary>The pieces that take their picture from the tokens directly.</summary>
    private void Restyle()
    {
        SetConnected(_connected);
        Dock.Rebuild();
    }

    private static void Redraw(Node node)
    {
        if (node is CanvasItem item)
            item.QueueRedraw();
        foreach (var child in node.GetChildren())
            Redraw(child);
    }

    public override void _ExitTree() => UiTheme.Changed -= OnThemeChanged;

    public override void _Ready()
    {
        Shell.Focus.SetWindowFocused(GetWindow().HasFocus());
        DropdownPlacer.Watch(GetTree());   // every menu button's and select's menu opens below it, or above when it does not fit
        ApplyScale();
        GetViewport().SizeChanged += ApplyLayout;
        ApplyLayout();
        SyncFloaters();
    }

    private void ApplyScale()
    {
        float factor = UiTheme.ScalePercent / 100f;
        if (ScaleSink is { } sink)
            sink(factor);
        else
            GetWindow().ContentScaleFactor = factor;
    }

    private double _clockAge = 1;

    /// <summary>A text the clock shows instead of the time of day (test pictures set one so pictures taken hours apart match).</summary>
    public string? FixedClockText
    {
        get => _fixedClock;
        set
        {
            _fixedClock = value;
            TopBar.SetTime(ClockText.For(DateTime.Now, value, System.Globalization.CultureInfo.CurrentCulture));
        }
    }

    private string? _fixedClock;

    /// <summary>Whether a text field has the keyboard is read once a frame: the engine says nothing when a field loses focus.</summary>
    public override void _Process(double delta)
    {
        FitOpenedWindows();
        NoteOpenPopups();
        var owner = GetViewport().GuiGetFocusOwner();
        Shell.Focus.SetTextEntryActive(owner is LineEdit { Editable: true } or TextEdit { Editable: true });
        if ((_clockAge += delta) >= 1)
        {
            _clockAge = 0;
            TopBar.SetTime(ClockText.For(DateTime.Now, FixedClockText, System.Globalization.CultureInfo.CurrentCulture));
        }
    }

    /// <summary>Set on a text field that answers Escape itself (a name prompt cancels on it), so the shell's Escape leaves it alone.</summary>
    public const string TakesEscapeMeta = "takes_escape";

    /// <summary>Set on a text field that keeps what was typed when the pointer is pressed anywhere else, as the official line editor does
    /// (commit on focus lost): a press outside it lets go of the keyboard, so the field's own focus-lost handler runs. The engine keeps a
    /// text field's focus when the press lands on something that takes no focus, an empty part of a window.</summary>
    public const string CommitsOnPressOutsideMeta = "commits_on_press_outside";

    /// <summary>The right-click menu, once the interaction feature is installed: Esc closes it before anything else sees the key.</summary>
    public ContextMenuPanel? ContextMenu { get; set; }

    /// <summary>The engine's popup menus that were open at the end of the last frame, with their rectangles: a click outside one closes it
    /// and the engine may have hidden it already by the time the click reaches this node.</summary>
    private readonly List<(PopupMenu Menu, Rect2 Rect)> _openPopups = new();
    /// <summary>The mouse button whose press closed a menu: its release is kept from everything else as well.</summary>
    private MouseButton? _swallowRelease;

    /// <summary>The menu holder (the official viewer's LLMenuHolderGL, llmenugl.cpp): a mouse press outside an open menu closes it. A right
    /// press goes on, as the official holder passes it on so a new right-click menu opens where it was made; any other press closes the menu
    /// and does nothing else, in the world or on another window (the official holder passes that click on too; this viewer keeps it, so a click
    /// meant to close a menu never selects, touches or presses what lies under it). True when the event was kept.</summary>
    private bool MenuHolder(InputEventMouseButton b)
    {
        if (b.ButtonIndex is not (MouseButton.Left or MouseButton.Right or MouseButton.Middle))
            return false;   // the wheel scrolls; it closes nothing
        if (!b.Pressed)
        {
            if (_swallowRelease != b.ButtonIndex)
                return false;
            _swallowRelease = null;
            return true;
        }
        bool closed = false;
        if (ContextMenu is { IsOpen: true } menu && !menu.GetGlobalRect().HasPoint(b.Position))
        {
            menu.Dismiss();
            closed = true;
        }
        foreach (var (popup, rect) in _openPopups)
        {
            if (!GodotObject.IsInstanceValid(popup) || rect.HasPoint(b.Position))
                continue;
            if (popup.Visible)
                popup.Hide();
            closed = true;
        }
        _openPopups.Clear();
        // a press on the top bar goes on, so moving from one top menu's title to another's opens that menu as the menu bar does
        if (!closed || b.ButtonIndex == MouseButton.Right || TopBar.GetGlobalRect().HasPoint(b.Position))
            return false;
        _swallowRelease = b.ButtonIndex;
        return true;
    }

    /// <summary>Notes the engine's popup menus open now (embedded windows of this viewport), for <see cref="MenuHolder"/>.</summary>
    private void NoteOpenPopups()
    {
        _openPopups.Clear();
        foreach (var w in GetViewport().GetEmbeddedSubwindows())
            if (w is PopupMenu { Visible: true } p)
                _openPopups.Add((p, new Rect2(p.Position, p.Size)));
    }

    /// <summary>Hides the popup menus and dialogs drawn over the shell. Hiding answers no question: its owner takes it back itself.</summary>
    private void CloseEngineWindows()
    {
        if (!IsInsideTree())
            return;
        foreach (var window in GetViewport().GetEmbeddedSubwindows())
            window.Hide();
        _openPopups.Clear();
    }

    public override void _Input(InputEvent e)
    {
        if (e is InputEventMouseButton { Pressed: true } press && GetViewport().GuiGetFocusOwner() is { } holder && holder.HasMeta(CommitsOnPressOutsideMeta)
            && !holder.GetGlobalRect().HasPoint(press.Position))
            holder.ReleaseFocus();   // the press itself goes on to whatever lies under it
        if (e is InputEventMouseButton mb && MenuHolder(mb))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        // an open right-click menu takes Esc first and closes with no choice, as the official viewer's menu holder does before anything
        // else sees the key (llviewerwindow.cpp handleKey); the camera's Esc never runs
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } && ContextMenu is { IsOpen: true } menu)
        {
            menu.Dismiss();
            GetViewport().SetInputAsHandled();
            return;
        }
        // Esc closes the chat bar's gesture offers first, and the typing goes on
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } && Chat.CompletionOpen && GetViewport().GuiGetFocusOwner() == Chat.Input)
        {
            Chat.CloseCompletion();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }
            && Shell.Focus.OnEscape(GetViewport().GuiGetFocusOwner()?.HasMeta(TakesEscapeMeta) == true) != EscapeResult.None)
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        // Ctrl+W closes the focused window, while typing too; with no window open the key goes on
        if (e is InputEventKey { Pressed: true, Echo: false } cw && ChordOf(cw) is { } closing
            && Shell.Focus.OnWindowShortcut(closing, ModalUp?.Invoke() == true))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        // the command list's key (Ctrl+Shift+K) works while typing too, like the menus' shortcuts
        // not on the login screen: nothing is there to search before a login
        if (e is InputEventKey { Pressed: true, Echo: false } ck && !LoginShowing && CommandList is { } list && ChordOf(ck) is { } chord
            && chord == KeyChord.Parse(ViewerShortcuts.CommandList))
        {
            list.Toggle();
            if (list.IsOpen)
                PlaceCommandList();
            GetViewport().SetInputAsHandled();
            return;
        }
        // a menu shortcut with Ctrl or Alt reaches the menus before the control that holds the keyboard, so it works while typing
        if (e is InputEventKey { Pressed: true, Echo: false } k && (k.CtrlPressed || k.AltPressed) && ModalUp?.Invoke() != true && RunShortcut(k))
            GetViewport().SetInputAsHandled();
    }

    /// <summary>True while a modal alert is up: the menus' shortcuts wait until it is answered.</summary>
    public Func<bool>? ModalUp { get; set; }

    /// <summary>The command list (Ctrl+Shift+K), once installed.</summary>
    public CommandListWindow? CommandList { get; set; }

    private readonly HashSet<Control> _loginsShown = new();

    /// <summary>True while a login screen shows. The official login screen has no search and there is nothing to search before a login,
    /// so the top bar's search icon is hidden and Ctrl+Shift+K does nothing then; both come back once the login screen goes.</summary>
    public bool LoginShowing => _loginsShown.Count > 0;

    /// <summary>A login screen in this shell showed or hid (it says so itself, as it enters, leaves or changes visibility).</summary>
    public void SetLoginShowing(Control screen, bool showing)
    {
        if (!(showing ? _loginsShown.Add(screen) : _loginsShown.Remove(screen)))
            return;
        TopBar.ShowSearch(!LoginShowing);
        if (LoginShowing)
            CommandList?.Close();
    }

    /// <summary>The command list sits centred under the top bar, over everything else.</summary>
    public void PlaceCommandList()
    {
        if (CommandList is not { } list)
            return;
        var size = GetViewportRect().Size;
        float width = Math.Min(CommandListWindow.Width, size.X - 32);
        list.Size = new Vector2(width, 0);
        list.Size = new Vector2(width, list.GetCombinedMinimumSize().Y);
        list.Position = new Vector2(MathF.Round((size.X - width) / 2), TopBar.Size.Y + 12);
        MoveChild(list, GetChildCount() - 1);
    }

    /// <summary>Opens the top bar's menu along a path of ids (the menu, then each entry down to the one wanted) and highlights the entry:
    /// where a command-list result lives.</summary>
    public bool OpenMenuAt(IReadOnlyList<string> path)
    {
        var bar = TopBar.Menus;
        int menu = bar.Menus.Select((m, i) => (m, i)).FirstOrDefault(x => x.m.Id == path[0], (null!, -1)).Item2;
        if (menu < 0)
            return false;
        if (bar.OpenMenu != menu)
            bar.ClickTitle(menu);
        // down the path: each submenu on the way opens beside its row, and the last entry is highlighted
        PopupMenu popup = bar.Popups[menu];
        IReadOnlyList<RvMenuEntry> entries = bar.Menus[menu].Entries();
        for (int step = 1; step < path.Count; step++)
        {
            int item = Index(entries, path[step]);
            if (item < 0)
                return false;
            popup.SetFocusedItem(item);
            if (step == path.Count - 1 || entries[item].Children is not { } kids
                || popup.GetNodeOrNull<PopupMenu>(path[step].Replace('.', '_')) is not { } sub)
                break;
            sub.Popup(new Rect2I(popup.Position + new Vector2I(popup.Size.X, 0), Vector2I.Zero));
            popup = sub;
            entries = kids;
        }
        return true;

        static int Index(IReadOnlyList<RvMenuEntry> entries, string? id)
        {
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].Id == id)
                    return i;
            return -1;
        }
    }

    /// <summary>A menu shortcut without Ctrl or Alt (G, Shift+X) reaches the menus only when the control holding the keyboard did not take
    /// it: a text field types it instead.</summary>
    public override void _UnhandledKeyInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false } k && !k.CtrlPressed && !k.AltPressed && RunShortcut(k))
            GetViewport().SetInputAsHandled();
    }

    /// <summary>Runs the menu entry whose shortcut was pressed, read from the menus now (no menu needs to have been opened). True when one ran.</summary>
    private bool RunShortcut(InputEventKey k)
    {
        if (ChordOf(k) is not { } chord)
            return false;
        // typing is a box being edited: a line box keeps the keyboard after Enter without being edited any more
        bool typing = GetViewport().GuiGetFocusOwner() switch
        {
            LineEdit line => line.Editable && line.IsEditing(),
            TextEdit text => text.Editable && !NothingToUndo(text, chord),
            _ => false,
        };
        if (MenuShortcuts.Route(MenuViews(), chord, typing) is not { CommandId: { } command })
            return false;
        return Shell.Commands.Execute(command);
    }

    /// <summary>Ctrl+Z or Ctrl+Y over an empty field with nothing typed to take back or bring back (the chat bar an Enter opened): the
    /// field has no use for the key, so it goes to the menus' Undo and Redo.</summary>
    private static bool NothingToUndo(TextEdit text, KeyChord chord) =>
        chord is { Control: true, Alt: false, Key: "Z" or "Y" } && text.Text.Length == 0 && !text.HasUndo() && !text.HasRedo();

    /// <summary>A key event as a menu shortcut's chord: a letter, a digit, a full stop or a comma with its modifier keys; null for any other key.</summary>
    public static KeyChord? ChordOf(InputEventKey k)
    {
        var code = k.Keycode != Key.None ? k.Keycode : k.PhysicalKeycode;
        return code is >= Key.A and <= Key.Z or >= Key.Key0 and <= Key.Key9 or Key.Period or Key.Comma
            ? new KeyChord(((char)(long)code).ToString(), k.CtrlPressed, k.ShiftPressed, k.AltPressed)
            : null;
    }

    /// <summary>A pointer press the interface did not take is a press on the world.</summary>
    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouseButton { Pressed: true })
            Shell.Focus.OnWorldPointerDown();
    }

    /// <summary>Adds a panel's content to its floater; the floater itself is registered with the controller's floaters first.</summary>
    public void SetFloaterContent(string floaterId, Control content) => _frames[floaterId].SetContent(content);

    /// <summary>The window a built-in dock button opens: the one the feature's toolbar entry names for the same command, else the
    /// window of the command's own name.</summary>
    private string? FloaterOf(DockItem item)
    {
        if (item.Owner is not null || item.CommandId is not { } command)
            return null;
        if (Shell.Toolbar.Buttons.FirstOrDefault(b => b.CommandId == command)?.FloaterId is { } named)
            return named;
        return command.StartsWith("floater.", StringComparison.Ordinal) && Shell.Floaters.Specs.Any(f => f.Id == command["floater.".Length..]) ? command["floater.".Length..] : null;
    }

    /// <summary>A built-in button shows as on while its window is open.</summary>
    private bool DockItemOpen(DockItem item) => FloaterOf(item) is { } floater && Shell.Floaters.IsOpen(floater);

    /// <summary>A click on a dock button: an open window that is behind comes to the front; anything else runs the button's command
    /// (a built-in button) or tells its add-on.</summary>
    private void OnDockClicked(DockItem item)
    {
        if (item.Owner is not null)
        {
            AddonDockUsed?.Invoke(item, -1);
            return;
        }
        if (item.Attention && item.Id == "convos")
            DockModel.SetAttention(item, false);   // the ring stays until the conversations are opened
        if (FloaterOf(item) is { } floater && Shell.Floaters.IsOpen(floater) && Shell.Floaters.FocusedId != floater)
            Shell.Floaters.Focus(floater);
        else if (item.CommandId is { } command)
            Shell.Commands.Execute(command);
    }

    /// <summary>An entry of an add-on dock button's menu chosen (the automation's check chooses one as the pointer does).</summary>
    public void DockMenuChoose(DockItem item, int index) => AddonDockUsed?.Invoke(item, index);

    /// <summary>A dock button's menu (its arrow or a right-click), above the button.</summary>
    private void OpenDockMenu(DockItem item, Vector2 at)
    {
        if (item.Menu.Count == 0)
            return;
        if (_dockMenu is null)
        {
            _dockMenu = new PopupMenu { Name = "dock_menu", ThemeTypeVariation = ReverieStyle.Popup };
            AddChild(_dockMenu);
        }
        var menu = _dockMenu;
        menu.Clear();
        foreach (var signal in menu.GetSignalConnectionList(PopupMenu.SignalName.IdPressed))
            menu.Disconnect(PopupMenu.SignalName.IdPressed, signal["callable"].AsCallable());
        for (int i = 0; i < item.Menu.Count; i++)
        {
            var e = item.Menu[i];
            if (e.Separator)
            {
                menu.AddSeparator("", i);
                continue;
            }
            if (e.Checked is { } on)
            {
                menu.AddCheckItem(e.Label, i);
                menu.SetItemChecked(menu.ItemCount - 1, on);
            }
            else
                menu.AddItem(e.Label, i);
        }
        menu.IdPressed += id => AddonDockUsed?.Invoke(item, (int)id);
        menu.ResetSize();
        var size = menu.GetContentsMinimumSize();
        menu.Popup(new Rect2I((Vector2I)(at - new Vector2(0, size.Y + 6)).Round(), Vector2I.Zero));
    }

    /// <summary>A menu entry's shortcut as the engine's key code ("control|U" is Ctrl+U), or none: the menu shows it beside the entry and the
    /// menu bar runs the entry when it is pressed.</summary>
    public static Key Accelerator(string? shortcut)
    {
        if (string.IsNullOrEmpty(shortcut))
            return Key.None;
        Key key = Key.None;
        foreach (var part in shortcut.Split('|'))
        {
            switch (part.ToLowerInvariant())
            {
                case "control": key |= (Key)KeyModifierMask.MaskCtrl; break;
                case "shift": key |= (Key)KeyModifierMask.MaskShift; break;
                case "alt": key |= (Key)KeyModifierMask.MaskAlt; break;
                case { Length: 1 } c when char.IsLetterOrDigit(c[0]): key |= (Key)char.ToUpperInvariant(c[0]); break;
                default: return Key.None;
            }
        }
        return key;
    }

    private MenuHold? _menuHold;
    private readonly MenuRefreshGate _menuRefresh;
    private readonly WorldExit _worldExit = new();

    private IReadOnlyList<TopMenuView> MenuViews()
    {
        var views = TopBarMenuMap.Build(Shell.Menus, Shell.Commands);
        return _menuHold?.Apply(views) ?? views;
    }

    /// <summary>The menu bar and its shortcuts keep their present entries, whatever is added, until the world's rows show.</summary>
    public void HoldMenus() => _menuHold ??= _worldExit.LoginMenus(MenuViews());

    /// <summary>Draws the menu bar again from its model (after feature code added a menu or an entry). While a menu is open the redraw waits
    /// until it has closed: a redraw replaces the bar and frees the open dropdown (a periodic add-on update did that to the app menu).</summary>
    public void RebuildMenus() => _menuRefresh.Request();

    private void DrawMenus() => TopBar.SetMenus(TopMenus(), _strings.Get("shell.menubar"));

    /// <summary>The top bar's menus from the model: the app menu, then the official menus; entries are read each time a menu opens.</summary>
    private IReadOnlyList<RvMenu> TopMenus()
    {
        var views = MenuViews();
        return views.Select(v => new RvMenu(_strings.Get(v.TitleKey), () => Entries(v.Id), v.IsApp, v.Id)).ToArray();
    }

    private IReadOnlyList<RvMenuEntry> Entries(string menuId)
    {
        var view = MenuViews().FirstOrDefault(m => m.Id == menuId);
        return view is null ? [] : view.Entries.Select(ToEntry).ToArray();
    }

    private RvMenuEntry ToEntry(TopMenuEntryView e) =>
        new(e.LabelArg is null ? _strings.Get(e.LabelKey) : _strings.Get(e.LabelKey, e.LabelArg), e.Icon, ShortcutText(e.Shortcut), e.CommandId is { } c ? () => Shell.Commands.Execute(c) : null, e.Enabled, e.Checked,
            e.Children?.Select(ToEntry).ToArray(), false, e.Id);

    /// <summary>A shortcut as the official menus write it ("control|U") in the engine's key text ("Ctrl+U"), or none.</summary>
    private static string? ShortcutText(string? shortcut) =>
        Accelerator(shortcut) is var key && key != Key.None ? OS.GetKeycodeString(key) : null;

    /// <summary>Registers a floater after the frame is built (a feature that becomes ready later) and gives it its content.</summary>
    public void AddFloater(FloaterSpec spec, Control content, Control? footer = null)
    {
        Shell.Floaters.Register(spec);
        AddFrame(spec);
        _frames[spec.Id].SetContent(content);
        if (content is IArrivingContent arriving)
            _arrivingContent[spec.Id] = arriving;
        ReverieRestyle.ApplyIfListed(spec.Id, content);   // the windows already in the Reverie look (UI spec section 4)
        if (footer is not null)
        {
            _frames[spec.Id].SetFooter(footer);   // stays in view below the scrolled content (a dialog's OK and Cancel)
            ReverieRestyle.ApplyIfListed(spec.Id, footer);
        }
        SyncFloaters();
    }

    /// <summary>Sets a floater's title to a text of its own (a window whose title is what it shows, such as a notecard's name).</summary>
    public void SetFloaterTitle(string id, string title)
    {
        if (!_frames.TryGetValue(id, out var frame))
            return;
        frame.Title.Text = title;
        frame.Title.AccessibilityName = title;
    }

    private void AddFrame(FloaterSpec spec)
    {
        var frame = new FloaterFrame(Shell.Floaters, spec, _strings);
        if (spec.Id == ShellController.AboutFloaterId)
        {
            // a wrapping label needs a width to wrap to, else its height is that of a one-letter-wide column
            float width = spec.MinSize.W - 24;
            var box = new VBoxContainer { Name = "about_content" };
            var paragraphs = Viewer.Shell.AboutText.Paragraphs(_strings, ShownIdentity.Current);
            var release = new Label { Name = "release", Text = paragraphs[0], ThemeTypeVariation = UiTheme.TitleLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(width, 0) };
            release.AccessibilityName = release.Text;
            var about = new Label { Name = "body", Text = string.Join("\n\n", paragraphs.Skip(1).Take(paragraphs.Count - 2)), AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(width, 0) };
            about.AccessibilityName = _strings.Get("about.title");
            var disclaimer = new Label { Name = "disclaimer", Text = paragraphs[^1], AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(width, 0) };
            disclaimer.AccessibilityName = disclaimer.Text;
            var licences = new Button { Name = "licences", Text = _strings.Get("about.licences"), SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
            licences.AccessibilityName = licences.Text;
            licences.Pressed += () => Shell.Commands.Execute("floater.licences");
            // the privacy policy the Third-Party Viewer Policy asks to be linked (1.c, 4.b), opened in the system browser
            // a link is as low as its text: centred, it stands level with the button's words
            var privacy = new LinkButton { Name = "privacy", Text = _strings.Get("about.privacy"), TooltipText = Disclosures.PrivacyPolicyAddress, SizeFlagsVertical = SizeFlags.ShrinkCenter };
            privacy.AccessibilityName = privacy.Text;
            privacy.Pressed += () => OS.ShellOpen(Disclosures.PrivacyPolicyAddress);
            var buttons = new HBoxContainer { Name = "about_buttons" };
            buttons.AddThemeConstantOverride("separation", 16);
            buttons.AddChild(licences);
            buttons.AddChild(privacy);
            box.AddChild(release);
            box.AddChild(about);
            box.AddChild(disclaimer);
            box.AddChild(buttons);
            ReverieRestyle.Apply(box);   // built here, not by AddFloater: it takes the Reverie look itself
            frame.SetContent(box);
        }
        else if (spec.Id == ShellController.LicencesFloaterId)
        {
            // the viewer's licence and the third-party notices travel inside the shell assembly; the engine's own text and the
            // notices of what it bundles are read from the running engine
            var docs = AboutText.Licences(_strings, Engine.GetLicenseText(), EngineNotices());
            var box = new VBoxContainer { Name = "licences_content" };
            var pick = new OptionButton { Name = "document" };
            pick.AccessibilityName = _strings.Get("about.licences.title");
            foreach (var d in docs)
                pick.AddItem(d.Title);
            var text = new TextEdit { Name = "text", Editable = false, WrapMode = TextEdit.LineWrappingMode.Boundary, SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(spec.MinSize.W - 24, spec.MinSize.H - 90) };
            text.AccessibilityName = docs[0].Title;
            text.Text = docs[0].Text;
            pick.ItemSelected += i => { text.Text = docs[(int)i].Text; text.AccessibilityName = docs[(int)i].Title; };
            box.AddChild(pick);
            box.AddChild(text);
            ReverieRestyle.Apply(box);   // built here, not by AddFloater: it takes the Reverie look itself
            frame.SetContent(box);
        }
        _frames[spec.Id] = frame;
        // contents that arrive after a window was sized for them size it again, a few frames on
        frame.ContentGrew += () => { if (Shell.Floaters.IsOpen(spec.Id)) _fits.ScheduleUnlessWaiting(spec.Id, Engine.GetProcessFrames()); };
        frame.EdgeDragEnded += () =>
        {
            if (!Shell.Floaters.IsOpen(spec.Id))
                return;
            _resizeEnded.Add(spec.Id);
            _fits.Schedule(spec.Id, Engine.GetProcessFrames());
        };
        _floaterLayer.AddChild(frame);
    }

    /// <summary>The engine's notices for the components it bundles, as the running engine lists them: each component with its
    /// copyright lines and licence, then each licence's text.</summary>
    private static string EngineNotices()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var component in Engine.GetCopyrightInfo())
        {
            sb.Append(component["name"].AsString()).Append('\n');
            foreach (var part in component["parts"].AsGodotArray<global::Godot.Collections.Dictionary>())
            {
                foreach (var line in part["copyright"].AsStringArray())
                    sb.Append("    Copyright ").Append(line).Append('\n');
                sb.Append("    License: ").Append(part["license"].AsString()).Append('\n');
            }
            sb.Append('\n');
        }
        foreach (var (name, text) in Engine.GetLicenseInfo())
            sb.Append("License ").Append(name.AsString()).Append(":\n\n").Append(text.AsString()).Append("\n\n");
        return sb.ToString();
    }

    private void ApplyLayout()
    {
        // the window's size in interface units (the engine has already divided the pixels by the scale), and the height each bar's
        // content needs: a bar taller than its design height would draw over its neighbour or past the window's edge
        var size = GetViewportRect().Size;
        TopBar.FitTo(size.X);   // the narrow-window rule works on the window's width in interface units
        // the old toolbar and navigation rows are gone: the dock floats, so no row is kept for them whatever the controller says
        Shell.Chrome = Shell.Chrome with { Toolbar = false, NavBar = false };
        // the rows are laid out for the chat bar at one line; the lines it has grown by lie over the view, so no window is moved or resized
        Chat.RowFloor = Shell.Metrics.ChatBarHeight;
        float grown = Chat.ExtraHeight;
        var needs = new BarHeights(TopBar.GetCombinedMinimumSize().Y, 0, Chat.GetCombinedMinimumSize().Y - grown, 0);
        var regions = Shell.Layout(new UiSize(size.X, size.Y), needs);
        MainArea = new Rect2(regions.Main.X, regions.Main.Y, regions.Main.W, regions.Main.H);
        Place(TopBar, regions.MenuBar);
        Place(MainView, regions.Main);
        Place(MenuLayer, regions.Main);
        Place(Chat, regions.ChatBar with { Y = regions.ChatBar.Y - grown, H = regions.ChatBar.H + grown });
        Chat.Visible = regions.ChatBar.H > 0;
        // the dock: centred, 14 above the bottom row (the chat bar in the world, the window's edge before), wrapping within the width
        Dock.QuickRow.Visible = Dock.QuickRow.GetChildCount() > 0;
        Dock.MaxWidth = Math.Max(ReverieTheme.DockButtonWidth + 2 * (ReverieTheme.DockPadding + 1), size.X - 2 * ReverieTheme.DockEdge);
        var dock = Dock.Fit();
        DockRows = Dock.Rows(dock.X - 2 * (ReverieTheme.DockPadding + 1));
        float bottom = regions.ChatBar.H > 0 ? regions.ChatBar.Y - grown : size.Y;
        Dock.Position = new Vector2(MathF.Round((size.X - dock.X) / 2), bottom - ReverieTheme.DockEdge - dock.Y);
        Dock.Size = dock;
        Shell.Floaters.DockLift = grown;
        Shell.Floaters.SetDockTop(_inWorld ? Dock.Position.Y : null);
        if (CommandList is { IsOpen: true })
            PlaceCommandList();
    }

    /// <summary>Lays the dock out again (after something in its quick row, such as an add-on's quick control, came or went).</summary>
    public void RefitToolbar()
    {
        if (IsInsideTree())
            ApplyLayout();
    }

    private static void Place(Control c, UiRect r)
    {
        c.Position = new Vector2(r.X, r.Y);
        c.Size = new Vector2(r.W, r.H);
    }

    private readonly HashSet<string> _fitted = new();

    // windows opened this run that are measured for their content a few frames after they first show: on the first frame wrapped
    // text has no width yet and asks for far more height than it will take
    private readonly WindowFitQueue _fits = new();
    // of those, the ones whose edge the person has just let go of
    private readonly HashSet<string> _resizeEnded = new();

    // windows whose details can come after they open, and of those the ones measured while some were still on the way
    private readonly Dictionary<string, IArrivingContent> _arrivingContent = new();
    private readonly HashSet<string> _waiting = new();

    private void FitOpenedWindows()
    {
        // what was on the way has come: measured again, whether or not it made the content higher
        if (_waiting.Count > 0)
            foreach (var id in _waiting.Where(id => !_arrivingContent[id].Arriving).ToArray())
            {
                _waiting.Remove(id);
                _fits.Schedule(id, Engine.GetProcessFrames());
            }
        // measuring shows each page of a tabbed window in turn: not while a button is down on one
        foreach (var id in _fits.Take(Engine.GetProcessFrames(), id => _frames.TryGetValue(id, out var pressed) && pressed.Held, Shell.Floaters.IsMinimized))
        {
            if (Shell.Floaters.IsOpen(id) && _frames.TryGetValue(id, out var frame))
            {
                float least = frame.NeededSize(shortLists: true).Y;
                var need = frame.NeededSize();
                if (_resizeEnded.Remove(id))
                    Shell.Floaters.MeasuredAfterResize(id, need.X, need.Y, least);
                bool arriving = _arrivingContent.TryGetValue(id, out var content) && content.Arriving;
                if (arriving)
                    _waiting.Add(id);
                Shell.Floaters.FitToContent(id, need.X, need.Y, least, arriving);
            }
        }
    }

    /// <summary>Puts every frame where the manager says it is, shows the open ones, and stacks them in its order. The manager's
    /// rectangle is the one truth for a window's place and size, so what is drawn is what a drag changed.</summary>
    private void SyncFloaters()
    {
        var open = Shell.Floaters.OpenFloaters;
        // each frame is shown or hidden once, by whether it is open: hiding an open window, even for the moment before it is shown again, makes the
        // engine drop the pointer it holds, which ends a drag after its first step
        var openIds = new HashSet<string>(open.Select(o => o.Id));
        foreach (var (id, frame) in _frames)
            frame.Visible = openIds.Contains(id);
        for (int i = 0; i < open.Count; i++)
        {
            var f = _frames[open[i].Id];
            f.ThemeTypeVariation = open[i].Focused ? UiTheme.WindowPanelActive : UiTheme.WindowPanel;   // the focused window has its own opacity
            // a window opens big enough for its content when the main view has room (every time it opens, measured once it has laid out);
            // where it has not, or after a drag made it smaller, the content scrolls and the window says so
            if (_fitted.Add(open[i].Id))
                _fits.Schedule(open[i].Id, Engine.GetProcessFrames());
            f.ShowMinimized();
            f.Position = new Vector2(open[i].Rect.X, open[i].Rect.Y);
            f.Size = new Vector2(open[i].Rect.W, f.Minimized ? FloaterFrame.TitleBarHeight : open[i].Rect.H);
            _floaterLayer.MoveChild(f, i);   // the nearer, the later
        }
    }
}
