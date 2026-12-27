// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using Viewer.Core.Inventory;
using Viewer.Shell;
using Viewer.Shell.Inventory;
using Viewer.Shell.Travel;

namespace Viewer.Godot;

/// <summary>The Places window: the landmarks and the teleport history.</summary>
public static class PlacesFeature
{
    public const string FloaterId = "places";

    /// <summary>Adds the window, its two World menu entries and their commands.</summary>
    public static PlacesPanel Install(ShellRoot shell)
    {
        var s = shell.Shell;
        var panel = new PlacesPanel(s.Strings);
        shell.AddFloater(new FloaterSpec(FloaterId, "places.title", new UiSize(380, 520), new UiSize(340, 340)), panel);
        s.Commands.Register("floater.places", () => s.Floaters.Toggle(FloaterId));
        s.Commands.Register("places.history", () => { panel.Tabs.CurrentTab = PlacesPanel.HistoryTab; s.Floaters.Open(FloaterId); });
        s.Menus.AddEntry("world", new MenuEntry("world.history", "menu.world.history", "places.history"));
        s.Menus.AddEntry("world", new MenuEntry("world.places", "menu.world.places", "floater.places"));
        return panel;
    }
}

/// <summary>What the Places window shows and what its buttons do, for one session.</summary>
public sealed class PlacesSource
{
    public required InventoryModel Model { get; init; }
    public required InventoryActions Actions { get; init; }
    public required PlaceHistory History { get; init; }
    public Func<string> Grid = () => "";
    public Func<DateTimeOffset> Clock = () => DateTimeOffset.Now;
    public Action<InventoryItemData> Teleport = _ => { };
    public Action<InventoryItemData> ShowOnMap = _ => { };
    public Action<PlaceEntry> TeleportTo = _ => { };
    public Action<PlaceEntry> ShowEntryOnMap = _ => { };
}

/// <summary>
/// Two tabs over <see cref="PlaceLists"/>. Landmarks: a filter, the Landmarks folder as a tree, Teleport, Show on map, Rename and
/// Move to Trash. History: a filter, the arrivals by day, Teleport, Show on map and Clear history. It reads only while on show.
/// </summary>
public partial class PlacesPanel : VBoxContainer
{
    public const int LandmarksTab = 0, HistoryTab = 1;

    private readonly StringTable _strings;
    private static ThemeSpec _theme => UiTheme.Spec;
    private PlacesSource? _source;
    private bool _dirty = true;
    private int _revision = -1;
    private bool _filling;             // the tree reports a selection made while it is filled, as it does a person's
    private string? _landmarksDrawn;   // what each list holds: it is filled again only when this changes, so its scroll place stays
    private string? _historyDrawn;
    private readonly HashSet<Guid> _closed = new();   // folders the person has shut

    private readonly List<PlaceRow> _rows = new();
    private readonly List<PlaceEntry> _entries = new();
    private Guid _selected;            // the landmark or folder chosen
    private PlaceEntry? _entry;        // the arrival chosen
    private Guid _pendingTrash;
    private Guid _renaming;

    public TabContainer Tabs { get; }
    public LineEdit LandmarkFilter { get; }
    public LineEdit HistoryFilter { get; }
    public Label LandmarkStatus { get; }
    public Label HistoryStatus { get; }
    public Tree LandmarkTree { get; }
    public Tree HistoryTree { get; }
    public Button TeleportButton { get; }
    public Button MapButton { get; }
    public Button RenameButton { get; }
    public Button TrashButton { get; }
    public Button RetryButton { get; }
    public Button HistoryTeleportButton { get; }
    public Button HistoryMapButton { get; }
    public Button ClearButton { get; }
    /// <summary>The right-click menu of the row chosen, in either list.</summary>
    public PopupMenu RowMenu { get; }
    private IReadOnlyList<Viewer.Shell.ContextEntry> _menu = [];
    private readonly Control _trashBar, _clearBar, _renameBar;
    private readonly Label _trashText;
    private readonly LineEdit _renameText;

    public PlacesPanel(StringTable strings)
    {
        _strings = strings;
        Name = "places";
        Tabs = new TabContainer { Name = "places_tabs", SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        AddChild(Tabs);

        var marks = Page("landmarks");
        LandmarkFilter = Filter(marks, "places.filter.landmarks");
        LandmarkStatus = Status(marks, "landmark_status");
        LandmarkTree = List(marks, "landmark_tree", "places.landmarks.list");
        (_trashBar, _trashText) = Bar(marks, "trash_confirm", "inventory.confirm.bar", "inventory.confirm.yes", ConfirmTrash, () => _trashBar!.Visible = false);
        var rename = new HBoxContainer { Name = "rename_bar", Visible = false };
        _renameText = new LineEdit { Name = "rename_text", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _renameText.AccessibilityName = strings.Get("places.rename.name");
        _renameText.TextSubmitted += _ => ConfirmRename();
        rename.AddChild(_renameText);
        rename.AddChild(Button("rename_save", "inventory.button.rename", ConfirmRename));
        rename.AddChild(Button("rename_cancel", "inventory.confirm.no", () => _renameBar!.Visible = false));
        marks.AddChild(rename);
        _renameBar = rename;
        var buttons = Row(marks, "landmark_buttons");
        TeleportButton = Add(buttons, "teleport", "places.button.teleport", () => { if (Chosen is { } i) _source!.Teleport(i); });
        MapButton = Add(buttons, "show_on_map", "places.button.map", () => { if (Chosen is { } i) _source!.ShowOnMap(i); });
        RenameButton = Add(buttons, "rename", "inventory.button.rename", AskRename);
        TrashButton = Add(buttons, "trash", "inventory.button.trash", AskTrash);
        RetryButton = Add(buttons, "retry", "inventory.button.retry", () => { if (_source is { } s) PlaceLists.Retry(s.Model); _dirty = true; });

        var history = Page("history");
        HistoryFilter = Filter(history, "places.filter.history");
        HistoryStatus = Status(history, "history_status");
        HistoryTree = List(history, "history_tree", "places.history.list");
        (_clearBar, var clearText) = Bar(history, "clear_confirm", "places.clear.bar", "places.button.clear", ConfirmClear, () => _clearBar!.Visible = false);
        clearText.Text = strings.Get("places.clear.question");
        var historyButtons = Row(history, "history_buttons");
        HistoryTeleportButton = Add(historyButtons, "history_teleport", "places.button.teleport", () => { if (_entry is { } e) _source?.TeleportTo(e); });
        HistoryMapButton = Add(historyButtons, "history_show_on_map", "places.button.map", () => { if (_entry is { } e) _source?.ShowEntryOnMap(e); });
        ClearButton = Add(historyButtons, "clear_history", "places.button.clear", () => _clearBar.Visible = true);

        RowMenu = new PopupMenu { Name = "row_menu" };
        RowMenu.IdPressed += id => RunRowCommand(_menu[(int)id].Id);
        AddChild(RowMenu);
        LandmarkTree.AllowRmbSelect = HistoryTree.AllowRmbSelect = true;   // a right-click selects its row first, so the menu acts on it
        LandmarkTree.ItemMouseSelected += (_, button) => { if (button == (long)MouseButton.Right) OpenRowMenu(); };
        HistoryTree.ItemMouseSelected += (_, button) => { if (button == (long)MouseButton.Right) OpenRowMenu(); };
        LandmarkTree.GuiInput += OnLandmarkKey;

        Tabs.SetTabTitle(LandmarksTab, strings.Get("places.tab.landmarks"));
        Tabs.SetTabTitle(HistoryTab, strings.Get("places.tab.history"));
        LandmarkFilter.TextChanged += _ => _dirty = true;
        HistoryFilter.TextChanged += _ => _dirty = true;
        LandmarkTree.ItemCollapsed += item =>
        {
            if (_filling || item.GetMetadata(0).VariantType != Variant.Type.Int || item.GetMetadata(0).AsInt32() is var i && i >= _rows.Count)
                return;
            if (item.Collapsed)
                _closed.Add(_rows[item.GetMetadata(0).AsInt32()].Id);
            else
                _closed.Remove(_rows[item.GetMetadata(0).AsInt32()].Id);
        };
        LandmarkTree.ItemSelected += () => { if (_filling) return; _selected = SelectedRow()?.Id ?? Guid.Empty; _trashBar.Visible = _renameBar.Visible = false; Buttons(); };
        LandmarkTree.ItemActivated += () => { if (Chosen is { } i) _source!.Teleport(i); };
        HistoryTree.ItemSelected += () => { if (_filling) return; _entry = SelectedEntry(); Buttons(); };
        HistoryTree.ItemActivated += () => { if (_entry is { } e) _source?.TeleportTo(e); };
        Buttons();
    }

    public void Bind(PlacesSource? source)
    {
        if (_source is { } old)
            old.History.Changed -= Mark;
        _source = source;
        LandmarkFilter.Clear();
        HistoryFilter.Clear();
        if (source is not null)
            source.History.Changed += Mark;
        _selected = Guid.Empty;
        _entry = null;
        _landmarksDrawn = _historyDrawn = null;
        _closed.Clear();
        _trashBar.Visible = _renameBar.Visible = _clearBar.Visible = false;
        Mark();
    }

    private void Mark() => _dirty = true;

    public override void _Process(double delta)
    {
        if (IsVisibleInTree())
            Refresh();
    }

    /// <summary>Draws the lists again when anything behind them changed.</summary>
    public void Refresh()
    {
        int revision = _source?.Model.Revision ?? -1;
        if (!_dirty && revision == _revision)
            return;
        _dirty = false;
        _revision = revision;
        _filling = true;
        FillLandmarks();
        FillHistory();
        _filling = false;
        Buttons();
    }

    /// <summary>Selects the first landmark and the newest arrival (pictures and checks).</summary>
    public void SelectFirst()
    {
        Refresh();
        _selected = _rows.Find(r => r.Kind == PlaceRowKind.Landmark)?.Id ?? Guid.Empty;
        _entry = _entries.Count > 0 ? _entries[0] : null;
        _landmarksDrawn = _historyDrawn = null;
        _dirty = true;
        Refresh();
    }

    // ---------------- the row menu and keys ----------------

    /// <summary>Opens the menu of the row chosen in the list on show, at the pointer.</summary>
    internal void OpenRowMenu()
    {
        if (!PrepareRowMenu())
            return;
        RowMenu.Position = GetViewport().GuiEmbedSubwindows ? (Vector2I)GetGlobalMousePosition() : DisplayServer.MouseGetPosition();
        RowMenu.Popup();
    }

    /// <summary>Fills the menu for the row chosen; false when that row has none.</summary>
    internal bool PrepareRowMenu()
    {
        if (_source is not { } source)
            return false;
        _menu = Tabs.CurrentTab == HistoryTab
            ? _entry is { } e ? PlaceLists.HistoryMenu(e.Grid.Length == 0 || e.Grid == source.Grid()) : []
            : SelectedRow() is { } row ? PlaceLists.LandmarkMenu(row.Kind, source.Actions.WhyNotRename(row.Id) is null, source.Actions.WhyNotTrash(row.Id) is null) : [];
        RowMenu.Clear();
        RowMenu.ResetSize();
        for (int i = 0; i < _menu.Count; i++)
        {
            RowMenu.AddItem(_strings.Get(_menu[i].LabelKey), i);
            RowMenu.SetItemDisabled(i, !_menu[i].Enabled);
        }
        return _menu.Count > 0;
    }

    private void RunRowCommand(string command)
    {
        bool history = Tabs.CurrentTab == HistoryTab;
        switch (command)
        {
            case "teleport" when history: if (_entry is { } e) _source?.TeleportTo(e); break;
            case "map" when history: if (_entry is { } m) _source?.ShowEntryOnMap(m); break;
            case "teleport": if (Chosen is { } i) _source!.Teleport(i); break;
            case "map": if (Chosen is { } j) _source!.ShowOnMap(j); break;
            case "rename": AskRename(); break;
            case "trash": AskTrash(); break;
        }
    }

    private void OnLandmarkKey(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false } key)
            return;
        if (PlaceLists.KeyCommand(SelectedRow()?.Kind, key.Keycode == Key.Delete, key.Keycode == Key.F2) is { } command)
        {
            LandmarkTree.AcceptEvent();
            RunRowCommand(command);
        }
    }

    // ---------------- landmarks ----------------

    private InventoryItemData? Chosen => _source is { } s && _selected != Guid.Empty ? s.Model.Item(_selected) : null;

    private void FillLandmarks()
    {
        var list = _source is { } s ? PlaceLists.Landmarks(s.Model, LandmarkFilter.Text) : new LandmarkList([], false, false);
        // what has gone (moved to the Trash, or from another session) is no longer chosen
        if (_selected != Guid.Empty && !list.Rows.Any(r => r.Id == _selected))
        {
            _selected = Guid.Empty;
            _trashBar.Visible = _renameBar.Visible = false;
        }
        LandmarkStatus.Text = !list.Complete ? _strings.Get(list.Failed ? "places.status.incomplete" : "places.status.loading")
            : list.Rows.Count > 0 ? "" : _strings.Get(LandmarkFilter.Text.Trim().Length > 0 ? "places.status.no_match" : "places.status.no_landmarks");
        LandmarkStatus.Visible = LandmarkStatus.Text.Length > 0;
        RetryButton.Visible = list.Failed;
        string drawn = string.Join('\n', list.Rows) + "|" + _source?.Grid();
        if (drawn == _landmarksDrawn)
            return;
        _landmarksDrawn = drawn;
        _rows.Clear();
        _rows.AddRange(list.Rows);
        LandmarkTree.Clear();
        var root = LandmarkTree.CreateItem();
        var parents = new List<TreeItem> { root };
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            while (parents.Count > row.Depth + 1)
                parents.RemoveAt(parents.Count - 1);
            var item = LandmarkTree.CreateItem(parents[^1]);
            item.SetText(0, row.Kind switch
            {
                PlaceRowKind.Loading => _strings.Get("places.folder.loading"),
                PlaceRowKind.Failed => _strings.Get("places.folder.failed"),
                _ => row.Grid is null || row.Grid == _source?.Grid() ? row.Name : _strings.Get("places.on_grid", row.Name, row.Grid),
            });
            item.SetTooltipText(0, item.GetText(0));
            item.SetMetadata(0, i);
            item.SetSelectable(0, row.Kind is PlaceRowKind.Folder or PlaceRowKind.Landmark);
            if (row.Kind == PlaceRowKind.Folder)
            {
                parents.Add(item);
                item.Collapsed = _closed.Contains(row.Id) && LandmarkFilter.Text.Trim().Length == 0;
            }
            if (row.Id != Guid.Empty && row.Id == _selected)
                item.Select(0);
        }
    }

    private PlaceRow? SelectedRow() => LandmarkTree.GetSelected() is { } item && item.GetMetadata(0).AsInt32() is var i && i < _rows.Count ? _rows[i] : null;

    private void AskTrash()
    {
        if (_source is null)
            return;
        if (_source.Actions.WhyNotTrash(_selected) is { } why)
        {
            Refuse(why);
            return;
        }
        _pendingTrash = _selected;
        _trashText.Text = _strings.Get("inventory.confirm.question", _source.Model.Folder(_selected)?.Name ?? _source.Model.Item(_selected)?.Name ?? "");
        _renameBar.Visible = false;
        _trashBar.Visible = true;
    }

    private void ConfirmTrash()
    {
        _trashBar.Visible = false;
        if (_source?.Actions.Trash(_pendingTrash, confirmed: true) is { Submitted: false, Code: { } why })
            Refuse(why);
        _dirty = true;
    }

    private void AskRename()
    {
        if (_source is null)
            return;
        if (_source.Actions.WhyNotRename(_selected) is { } why)
        {
            Refuse(why);
            return;
        }
        _renaming = _selected;
        _renameText.Text = _source.Model.Folder(_selected)?.Name ?? _source.Model.Item(_selected)?.Name ?? "";
        _trashBar.Visible = false;
        _renameBar.Visible = true;
        _renameText.GrabFocus();
        _renameText.SelectAll();
    }

    private void ConfirmRename()
    {
        _renameBar.Visible = false;
        if (_source?.Actions.Rename(_renaming, _renameText.Text) is { Submitted: false, Code: { } why })
            Refuse(why);
        _dirty = true;
    }

    private void Refuse(string code)
    {
        LandmarkStatus.Text = _strings.Get(_strings.Has(code) ? code : "status.invalid");
        LandmarkStatus.Visible = true;
    }

    // ---------------- history ----------------

    private void FillHistory()
    {
        var now = _source?.Clock() ?? DateTimeOffset.Now;
        var days = _source is { } s ? PlaceLists.Days(s.History.Entries, HistoryFilter.Text, now) : [];
        var shown = days.SelectMany(d => d.Entries).ToList();
        if (_entry is not null && !shown.Contains(_entry))
            _entry = null;
        HistoryStatus.Text = shown.Count > 0 ? "" : _strings.Get(HistoryFilter.Text.Trim().Length > 0 ? "places.status.no_match" : "places.status.no_history");
        HistoryStatus.Visible = HistoryStatus.Text.Length > 0;
        string drawn = string.Join('\n', days.Select(d => d.Kind + " " + d.Date.Ticks + " " + string.Join(';', d.Entries))) + "|" + _source?.Grid();
        if (drawn == _historyDrawn)
            return;
        _historyDrawn = drawn;
        _entries.Clear();
        HistoryTree.Clear();
        var root = HistoryTree.CreateItem();
        foreach (var day in days)
        {
            var head = HistoryTree.CreateItem(root);
            head.SetText(0, day.Kind == PlaceDayKind.Today ? _strings.Get("places.day.today") : day.Kind == PlaceDayKind.Yesterday ? _strings.Get("places.day.yesterday") : day.Date.ToString("d MMMM yyyy", CultureInfo.CurrentCulture));
            head.SetSelectable(0, false);
            foreach (var e in day.Entries)
            {
                var item = HistoryTree.CreateItem(head);
                string place = _strings.Get("places.history.row", e.At.ToOffset(now.Offset).ToString("HH:mm", CultureInfo.InvariantCulture), e.Region,
                    (int)MathF.Round(e.Position.X), (int)MathF.Round(e.Position.Y), (int)MathF.Round(e.Position.Z));
                item.SetText(0, e.Grid.Length == 0 || e.Grid == _source!.Grid() ? place : _strings.Get("places.on_grid", place, e.Grid));
                item.SetTooltipText(0, item.GetText(0));
                item.SetMetadata(0, _entries.Count);
                _entries.Add(e);
                if (e == _entry)
                    item.Select(0);
            }
        }
    }

    private PlaceEntry? SelectedEntry() => HistoryTree.GetSelected() is { } item && item.GetMetadata(0).VariantType == Variant.Type.Int && item.GetMetadata(0).AsInt32() is var i && i < _entries.Count ? _entries[i] : null;

    private void ConfirmClear()
    {
        _clearBar.Visible = false;
        _source?.History.Clear();
    }

    // ---------------- the buttons ----------------

    private void Buttons()
    {
        var item = Chosen;
        bool row = _source is not null && _selected != Guid.Empty;
        Enable(TeleportButton, item is not null, "places.need_landmark");
        Enable(MapButton, item is not null, "places.need_landmark");
        Enable(RenameButton, row && _source!.Actions.WhyNotRename(_selected) is null, "places.need_selection");
        Enable(TrashButton, row && _source!.Actions.WhyNotTrash(_selected) is null, "places.need_selection");
        Enable(HistoryTeleportButton, _entry is not null, "places.need_entry");
        bool here = _entry is not null && (_entry.Grid.Length == 0 || _entry.Grid == _source?.Grid());
        Enable(HistoryMapButton, here, _entry is null ? "places.need_entry" : "places.other_grid");
        Enable(ClearButton, _source is { History.Entries.Count: > 0 }, "places.status.no_history");
    }

    private void Enable(Button button, bool on, string whyNot)
    {
        button.Disabled = !on;
        button.TooltipText = on ? "" : _strings.Get(whyNot);
    }

    // ---------------- making ----------------

    private VBoxContainer Page(string name)
    {
        var page = new VBoxContainer { Name = name };
        Tabs.AddChild(page);
        return page;
    }

    private LineEdit Filter(Control page, string key)
    {
        var edit = new LineEdit { Name = "filter", PlaceholderText = _strings.Get(key), ClearButtonEnabled = true };
        edit.AccessibilityName = _strings.Get(key);
        page.AddChild(edit);
        return edit;
    }

    private Label Status(Control page, string name)
    {
        var label = ChatFeature.Note(name, _strings.Get("places.status.name"), _theme);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        page.AddChild(label);
        return label;
    }

    private Tree List(Control page, string name, string key)
    {
        var tree = new Tree { Name = name, HideRoot = true, EnableDragUnfolding = false, SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 120) };
        tree.AccessibilityName = _strings.Get(key);
        page.AddChild(tree);
        return tree;
    }

    private (Control, Label) Bar(Control page, string name, string barKey, string yesKey, Action yes, Action no)
    {
        var bar = new VBoxContainer { Name = name, Visible = false };
        bar.AccessibilityName = _strings.Get(barKey);
        var text = new Label { Name = "text", AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(160, 0) };
        text.AccessibilityName = _strings.Get(barKey);
        bar.AddChild(text);
        var row = new HBoxContainer { Name = "row" };
        row.AddChild(Button("yes", yesKey, yes));
        row.AddChild(Button("no", "inventory.confirm.no", no));
        bar.AddChild(row);
        page.AddChild(bar);
        return (bar, text);
    }

    private static HFlowContainer Row(Control page, string name)
    {
        var row = new HFlowContainer { Name = name };
        page.AddChild(row);
        return row;
    }

    private Button Button(string name, string key, Action pressed) => TravelText.Button(name, _strings.Get(key), pressed);

    private Button Add(Control row, string name, string key, Action pressed)
    {
        var button = Button(name, key, pressed);
        row.AddChild(button);
        return button;
    }
}
