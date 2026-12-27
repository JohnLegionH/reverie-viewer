// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

/// <summary>
/// The Preferences window: a list of categories down the left and, for the one chosen, its tabs (<see cref="PreferenceTabs"/>). The
/// window is at most 700 units wide, and each tab fits it with no scrolling at 560 units tall; in a smaller view the tab's page scrolls
/// while the categories and the bottom buttons stay. The window keeps its place, size, category and tab. The Interface page is drawn from an <see cref="InterfacePreferences"/> (tested without the engine); every change the
/// person makes goes to it and the whole interface restyles at once through <see cref="UiTheme"/>. The other pages are drawn from the
/// settings the <see cref="PreferenceCatalog"/> lists and edit through a <see cref="PreferencesModel"/>. On every page Save stores
/// what the page changed, Cancel (and closing the window) puts back what was saved, and Reset puts the page's defaults in
/// place (for the Interface page, the preset's own colours). The Sound page also lists every interface sound with a Play button. Categories
/// for features the viewer does not have yet (voice) are not shown.
/// </summary>
public static class PreferencesFeature
{
    public const string FloaterId = "preferences";

    /// <summary>Adds the window, the Me menu entry and its command to a shell that is already drawn.</summary>
    public static PreferencesPanel Install(ShellRoot shell, SettingsService settings, Func<int>? clearCache = null, Func<bool>? clearNames = null)
    {
        var s = shell.Shell;
        var panel = new PreferencesPanel(s.Strings, settings, clearCache, clearNames);
        panel.CloseRequested = () => s.Floaters.Close(FloaterId);
        shell.AddFloater(new FloaterSpec(FloaterId, "prefs.title", new UiSize(700, 560), new UiSize(520, 360), Layout: 2), panel);
        s.Commands.Register("floater.preferences", () => s.Floaters.Toggle(FloaterId));
        s.Menus.AddEntry("me", new MenuEntry("me.preferences", "menu.me.preferences", "floater.preferences", Order: 10));
        // closing the window with edits not saved puts the saved look back
        bool wasOpen = false;
        s.Floaters.Changed += () =>
        {
            if (s.Floaters.RectOf(FloaterId) is { } rect)
                panel.WindowWidth = rect.W;
            bool open = System.Linq.Enumerable.Any(s.Floaters.OpenFloaters, f => f.Id == FloaterId);
            if (wasOpen && !open)
            {
                panel.CancelEdits();
                panel.SaveView();
            }
            wasOpen = open;
        };
        return panel;
    }
}

public sealed partial class PreferencesPanel : VBoxContainer
{
    private readonly StringTable _strings;
    private readonly SettingsService _settings;
    private InterfacePreferences _page;
    private string _account = "";
    private bool _syncing;
    private PreferencesModel _model;
    private readonly Dictionary<string, Button> _nav = new();
    private readonly Dictionary<(PrefPage Page, string Tab), PrefPageView> _views = new();
    private readonly Dictionary<string, ScrollContainer> _interfaceScrolls = new();
    private readonly Dictionary<string, string> _tabOf = new();
    private readonly TabBar _tabs;
    private readonly ScrollContainer _navScroll;
    private readonly VBoxContainer _navList;
    private readonly HBoxContainer _body;
    private readonly OptionButton _navDropdown;
    private bool _dropdownMode;
    private bool _compactPages;
    private VBoxContainer _content = null!;
    private HBoxContainer _footer = null!;
    private readonly Label _status;
    private string _current = "general";

    /// <summary>The view width, in interface units, from which the category list stands beside the page with the window frame and padding
    /// around them; below it the list is a drop-down and the pages ask only for what they need.</summary>
    private const float WideWindow = 720;

    /// <summary>The settings that keep the category last shown, and the tab last shown of each category ("category=tab", comma separated).</summary>
    /// <summary>The narrowest the window can be with its pages still at their usual width.</summary>
    private const float UsualWindowWidth = 660;

    private float _windowWidth;

    /// <summary>How wide the window holding this panel is: said by whoever places it, before and after a resize.</summary>
    public float WindowWidth
    {
        set
        {
            _windowWidth = value;
            UpdateCompact();
        }
    }

    public const string CategoryKey = "prefs_category", TabsKey = "prefs_tabs";

    /// <summary>The categories in the order shown: the official viewer's order, with the Interface page where its Colors tab is.</summary>
    public static readonly string[] Categories = [.. PreferenceTabs.Categories];

    /// <summary>The category now shown.</summary>
    public string CurrentCategory => _current;

    /// <summary>The tab now shown.</summary>
    public string CurrentTab => TabOf(_current);

    private string TabOf(string category) => _tabOf.GetValueOrDefault(category) ?? PreferenceTabs.Of(category)[0];

    /// <summary>The interface sounds, for the Sound page's Play buttons and the grid's answers (null: none yet).</summary>
    public Viewer.Shell.Sound.UiSounds? Sounds { get; set; }

    /// <summary>What the Sound page's video pack row asks of the viewer (null: no row).</summary>
    public VideoPackPrefs? VideoPack { get; set; }


    /// <summary>The page logic for the ordinary pages.</summary>
    public PreferencesModel Model => _model;

    /// <summary>The control of a setting on its page (for checks).</summary>
    public Control? ControlFor(string key) => _views.Values.Select(v => v.ControlFor(key)).FirstOrDefault(c => c is not null);

    private readonly Dictionary<string, Button> _cards = new();
    private readonly Dictionary<string, ColourButton> _pickers = new();
    private readonly List<(Label Name, Label Ratio, Label Verdict)> _rows = new();
    private readonly Label _message;
    private readonly OptionButton _scale;
    private readonly FloaterOpacityPrefs _opacity;
    private readonly (HSlider Slider, Label Value) _activeOpacity, _inactiveOpacity;

    /// <summary>The slider for the opacity of the window that has the focus (for checks).</summary>
    public HSlider ActiveOpacitySlider => _activeOpacity.Slider;

    /// <summary>The slider for the opacity of the other windows (for checks).</summary>
    public HSlider InactiveOpacitySlider => _inactiveOpacity.Slider;

    /// <summary>The window opacity edits (for checks).</summary>
    public FloaterOpacityPrefs Opacity => _opacity;
    private readonly CheckBox _gridAccent;
    private readonly Label _gridNote;
    private readonly ColourButton _customAccent;
    private readonly HBoxContainer _confirm;
    private readonly FileDialog _import;
    private readonly FileDialog _export;

    public Button SaveButton { get; }
    public Button CancelButton { get; }

    /// <summary>Asked to close the window: Cancel and OK both end with it.</summary>
    public Action? CloseRequested { get; set; }
    public Button ResetButton { get; }
    public Button ImportButton { get; }
    public Button ExportButton { get; }

    /// <summary>The page being edited (rebuilt when the account or the grid's accent changes).</summary>
    public InterfacePreferences Page => _page;

    public PreferencesPanel(StringTable strings, SettingsService settings, Func<int>? clearCache = null, Func<bool>? clearNames = null)
    {
        _strings = strings;
        _settings = settings;
        _model = new PreferencesModel(settings, null);
        var firstChoice = ThemeStore.Load(settings, null);
        _page = new InterfacePreferences(firstChoice, null, ThemeStore.ScaleOwn(settings, null, firstChoice), DisplayScaleProbe.Reading());
        _opacity = new FloaterOpacityPrefs(settings);
        Name = "preferences";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        var body = new HBoxContainer { Name = "body", SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        AddChild(body);
        // the list of pages scrolls when the window is too short for it (a large interface size), so the window can shrink
        // to the main view and keep the buttons below in sight
        var navScroll = new ScrollContainer { Name = "categories_scroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(130, 0) };
        body.AddChild(navScroll);
        _body = body;
        _navScroll = navScroll;
        var nav = new VBoxContainer { Name = "categories", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        // when the list is taller than its place (a theme with deeper buttons put the last one behind a scroll bar at the window's usual
        // size), the buttons close up with no gap between them; the list only scrolls when even that does not fit (a large interface size)
        navScroll.Resized += () => FitCategories(navScroll, nav);
        nav.AccessibilityName = strings.Get("prefs.categories");
        navScroll.AddChild(nav);
        _navList = nav;
        foreach (var id in Categories)
        {
            var go = new Button { Name = "category_" + id, Text = strings.Get("prefs.category." + id), ToggleMode = true, Alignment = HorizontalAlignment.Left };
            go.AccessibilityName = go.Text;
            string target = id;
            go.Pressed += () => ShowCategory(target);
            nav.AddChild(go);
            _nav[id] = go;
        }
        var content = new VBoxContainer { Name = "content", SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        // the window frame pads the outside; the gap between the category list and every page is the shared inner padding too
        body.AddThemeConstantOverride("separation", (int)PanelPadding.Inner);
        body.AddChild(content);
        // in a window too narrow for the list beside a page, the list is this drop-down, in the footer beside the page's own Reset button
        // (UpdateNavigation): it takes no height from the page, which has little in a small window at a large interface size
        _content = content;
        _navDropdown = new OptionButton { Name = "categories_dropdown", Visible = false, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        _navDropdown.AccessibilityName = strings.Get("prefs.categories");
        foreach (var id in Categories)
            _navDropdown.AddItem(strings.Get("prefs.category." + id));
        _navDropdown.ItemSelected += index => ShowCategory(Categories[(int)index]);
        content.AddChild(_navDropdown);
        // the tabs of the category shown; a category with one page has one tab, with its name, so every page starts at the same height
        var track = new PanelContainer { Name = "tabs_track", ThemeTypeVariation = ReverieStyle.Track };
        _tabs = new TabBar { Name = "tabs", ClipTabs = true, ThemeTypeVariation = ReverieStyle.TabBar, FocusMode = FocusModeEnum.All };
        _tabs.AccessibilityName = strings.Get("prefs.tabs");
        _tabs.TabChanged += index => { if (!_syncing) ShowCategory(_current, PreferenceTabs.Of(_current)[(int)index]); };
        track.AddChild(_tabs);
        content.AddChild(track);
        body.Resized += UpdateNavigation;

        foreach (var pageId in Enum.GetValues<PrefPage>())
            foreach (var tab in PreferenceTabs.Of(pageId.ToString().ToLowerInvariant()))
            {
                var view = new PrefPageView(strings, pageId, tab, () => _model, Say, clearCache, clearNames, () => Sounds, () => VideoPack) { Visible = false };
                content.AddChild(view);
                _views[(pageId, tab)] = view;
            }
        // the tabs take turns in this place: the window is sized for the largest of them, not for the one showing when it opens
        content.SetMeta(FloaterFrame.SizedForLargestPage, true);
        foreach (var view in _views.Values)
            view.SetMeta(FloaterFrame.PageAlternative, true);
        foreach (var view in _views.Values)
            view.SetMeta(FloaterFrame.FillsItsColumn, true);
        var boxes = new Dictionary<string, VBoxContainer>();
        foreach (var tab in PreferenceTabs.Of("interface"))
        {
            // as every other page: wider than its place, it scrolls sideways inside the window's margin
            var scroll = new ScrollContainer { Name = "scroll_" + tab, SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Auto, Visible = false };
            content.AddChild(scroll);
            scroll.SetMeta(FloaterFrame.PageAlternative, true);
            scroll.SetMeta(FloaterFrame.FillsItsColumn, true);
            var holder = new VBoxContainer { Name = "page", SizeFlagsHorizontal = SizeFlags.ExpandFill };
            scroll.AddChild(holder);
            _interfaceScrolls[tab] = scroll;
            boxes[tab] = holder;
        }
        var box = boxes["theme"];

        // theme cards
        box.AddChild(Heading(strings.Get("prefs.preset.heading")));
        // a fixed grid of three cards by two rows: the cards never reflow, so none wraps at any theme or interface size (a flow
        // container wrapped the sixth card onto a row of its own), and the window keeps the width it had
        var cards = new GridContainer { Name = "presets", Columns = 3 };
        cards.AddThemeConstantOverride("h_separation", 4);
        cards.AddThemeConstantOverride("v_separation", 8);
        foreach (var id in ThemePresets.CardIds)
        {
            var card = new VBoxContainer { Name = "card_" + id, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            card.AddThemeConstantOverride("separation", 6);   // clear space between the swatch strip and the name button
            var swatches = new HBoxContainer { Name = "swatches", Alignment = BoxContainer.AlignmentMode.Center };
            swatches.AddThemeConstantOverride("separation", 2);
            var look = ThemePresets.Get(id);
            foreach (var colour in new[] { look.Panel.Opaque(), look.Bar, look.Accent })
                swatches.AddChild(new ColorRect { CustomMinimumSize = new Vector2(16, 10), Color = ShellTheme.C(colour), MouseFilter = MouseFilterEnum.Ignore });
            card.AddChild(swatches);
            var button = new Button { Name = "preset_" + id, Text = ThemePresets.NameOf(id), ToggleMode = true, ThemeTypeVariation = ReverieStyle.Segment };
            button.AccessibilityName = ThemePresets.NameOf(id);
            string preset = id;
            button.Pressed += () => { if (!_syncing) _page.SelectPreset(preset); else button.SetPressedNoSignal(true); };
            card.AddChild(button);
            _cards[id] = button;
            cards.AddChild(card);
        }
        // picking one preset is the segmented control: the presets are its segments on one track (the swatches above each); the track
        // spans the page, as People's does
        var presetsTrack = new PanelContainer { Name = "presets_track", ThemeTypeVariation = ReverieStyle.Track, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        // room between the track's frame and the swatch strips
        var presetsPad = new MarginContainer { Name = "presets_pad" };
        presetsPad.AddThemeConstantOverride("margin_top", 6);
        presetsPad.AddThemeConstantOverride("margin_bottom", 2);
        presetsPad.AddChild(cards);
        presetsTrack.AddChild(presetsPad);
        box.AddChild(presetsTrack);

        // accent
        box.AddChild(Heading(strings.Get("prefs.accent.heading")));
        var accents = new HBoxContainer { Name = "accents" };
        foreach (var (key, colour) in ThemeSwatches.Accents)
        {
            var swatch = new Button { Name = "accent_" + key, CustomMinimumSize = new Vector2(28, 28), TooltipText = strings.Get("prefs.accent." + key) };
            swatch.AccessibilityName = strings.Get("prefs.accent." + key);
            foreach (var state in new[] { "normal", "hover", "pressed", "focus" })
                swatch.AddThemeStyleboxOverride(state, ShellTheme.Box(UiTheme.Tokens, colour, state == "normal" ? UiTheme.Tokens.Border : UiTheme.Tokens.Text, 0));
            var chosen = colour;
            swatch.Pressed += () => _page.SetAccent(chosen);
            accents.AddChild(swatch);
        }
        _customAccent = new ColourButton { Name = "accent_custom", CustomMinimumSize = new Vector2(48, 28) };
        _customAccent.AccessibilityName = strings.Get("prefs.accent.custom");
        _customAccent.ColorChanged += c => { if (!_syncing) _page.SetAccent(Pick(c)); };
        accents.AddChild(_customAccent);
        box.AddChild(accents);

        _gridAccent = new CheckBox { Name = "grid_accent", Text = strings.Get("prefs.grid.accent") };
        _gridAccent.AccessibilityName = strings.Get("prefs.grid.accent");
        _gridAccent.Toggled += on => { if (!_syncing) _page.SetUseGridAccent(on); };
        box.AddChild(_gridAccent);
        _gridNote = new Label { Name = "grid_note", Text = strings.Get("prefs.grid.none"), ThemeTypeVariation = UiTheme.CaptionLabel };
        _gridNote.AccessibilityName = strings.Get("prefs.grid.none");
        box.AddChild(_gridNote);

        // colours
        box = boxes["colors"];
        box.AddChild(Heading(strings.Get("prefs.colours.heading")));
        var grid = new GridContainer { Name = "colours", Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 10);
        Row(grid, "panel", "prefs.colour.panel", c => _page.SetPanel(c));
        Row(grid, "bar", "prefs.colour.bar", c => _page.SetBar(c));
        Row(grid, "text", "prefs.colour.text", c => _page.SetText(c));
        Row(grid, "text2", "prefs.colour.text2", c => _page.SetTextSecondary(c));
        box.AddChild(grid);

        // window opacity: the focused window and the others, as in the official viewer's colours page
        box = boxes["size"];
        box.AddChild(Heading(strings.Get("prefs.opacity.heading")));
        _activeOpacity = OpacityRow(box, "active", _opacity.SetActive);
        _inactiveOpacity = OpacityRow(box, "inactive", _opacity.SetInactive);

        // scale
        box.AddChild(Heading(strings.Get("prefs.scale.heading")));
        var scaleRow = new HBoxContainer { Name = "scale_row" };
        _scale = new OptionButton { Name = "scale_dropdown", SizeFlagsHorizontal = SizeFlags.ShrinkBegin, CustomMinimumSize = new Vector2(120, 24) };
        _scale.AccessibilityName = strings.Get("prefs.scale.named");
        // a choice applies once, when it is made: the list rescales nothing while it is open (a slider applied every step of a drag, and the
        // control moved under the pointer as the interface grew)
        _scale.ItemSelected += async index =>
        {
            if (_syncing)
                return;
            _page.SetScale(_scale.GetItemId((int)index));
            // the page keeps its scroll position while its content grows or shrinks with the new size: bring the control back into view
            // once the new size has been laid out, so the person can always go back
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (IsInstanceValid(_scale) && _scale.IsVisibleInTree())
                _interfaceScrolls["size"].EnsureControlVisible(_scale);
        };
        scaleRow.AddChild(_scale);
        box.AddChild(scaleRow);

        // import and export
        box = boxes["theme"];
        var files = new HBoxContainer { Name = "files" };
        ImportButton = Button(strings.Get("prefs.import"), "import");
        ExportButton = Button(strings.Get("prefs.export"), "export");
        files.AddChild(ImportButton);
        files.AddChild(ExportButton);
        box.AddChild(files);

        // readability
        box = boxes["colors"];
        box.AddChild(Heading(strings.Get("prefs.readability.heading")));
        var read = new GridContainer { Name = "readability", Columns = 3 };
        foreach (var key in new[] { "text-on-panel", "secondary-on-panel", "accent-on-bar", "button-text" })
        {
            var name = new Label { Name = "read_" + key, Text = strings.Get("prefs.read." + key), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            name.AccessibilityName = name.Text;
            var ratio = new Label { Name = "ratio_" + key };
            var verdict = new Label { Name = "verdict_" + key };
            read.AddChild(name);
            read.AddChild(ratio);
            read.AddChild(verdict);
            _rows.Add((name, ratio, verdict));
        }
        box.AddChild(read);

        _message = new Label { Name = "message", AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(300, 0), Visible = false };
        AddChild(_message);

        // the question that follows Save when a row is too low
        _confirm = new HBoxContainer { Name = "confirm", Visible = false };
        var ask = new Label { Name = "confirm_text", Text = strings.Get("prefs.confirm.low"), AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(260, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        ask.AccessibilityName = ask.Text;
        _confirm.AddChild(ask);
        var anyway = Button(strings.Get("prefs.confirm.save"), "confirm_save");
        anyway.ThemeTypeVariation = UiTheme.DangerButton;
        anyway.Pressed += () => Ok(confirmed: true);
        var keep = Button(strings.Get("prefs.confirm.keep"), "confirm_keep");
        keep.Pressed += () => _confirm.Visible = false;
        _confirm.AddChild(anyway);
        _confirm.AddChild(keep);
        AddChild(_confirm);

        _status = new Label { Name = "status", AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(300, 0), ThemeTypeVariation = UiTheme.MutedLabel, Visible = false };
        AddChild(_status);

        // footer
        var footer = new HBoxContainer { Name = "footer" };
        ResetButton = Button(strings.Get("prefs.reset"), "reset");
        ResetButton.Pressed += ResetCurrent;
        footer.AddChild(ResetButton);
        _footer = footer;
        footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        CancelButton = Button(strings.Get("prefs.cancel"), "cancel");
        CancelButton.Pressed += CancelAndClose;
        SaveButton = Button(strings.Get("prefs.ok"), "save");
        SaveButton.ThemeTypeVariation = UiTheme.PrimaryButton;
        SaveButton.Pressed += () => Ok(confirmed: false);
        footer.AddChild(CancelButton);
        footer.AddChild(SaveButton);
        AddChild(footer);

        _import = new FileDialog { Name = "import_dialog", FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem, UseNativeDialog = true, Title = strings.Get("prefs.dialog.import") };
        _import.AddFilter("*.json");
        _import.FileSelected += path => ImportFrom(path);
        AddChild(_import);
        _export = new FileDialog { Name = "export_dialog", FileMode = FileDialog.FileModeEnum.SaveFile, Access = FileDialog.AccessEnum.Filesystem, UseNativeDialog = true, Title = strings.Get("prefs.dialog.export") };
        _export.AddFilter("*.json");
        _export.FileSelected += path => ExportTo(path);
        AddChild(_export);
        ImportButton.Pressed += () => _import.PopupCentered(new Vector2I(640, 440));
        ExportButton.Pressed += () => _export.PopupCentered(new Vector2I(640, 440));

        Attach(_page);
        UiTheme.ApplyOpacity(_opacity.Active, _opacity.Inactive);
        settings.Changed += key =>
        {
            if (key == Settings.ActiveFloaterTransparency.Key || key == Settings.InactiveFloaterTransparency.Key)
            {
                UiTheme.ApplyOpacity(_opacity.Active, _opacity.Inactive);
                SyncOpacity();
            }
            SyncViews();
        };
        SyncOpacity();
        foreach (var pair in (settings.GetText(TabsKey) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (pair.Split('=') is [var category, var tab] && PreferenceTabs.Of(category).Contains(tab))
                _tabOf[category] = tab;
        string? last = settings.GetText(CategoryKey);
        ShowCategory(last is not null && Categories.Contains(last) ? last : _current);
    }

    /// <summary>Keeps the category and tabs shown for the next time the window is made (when it closes, and when the viewer does).</summary>
    public void SaveView()
    {
        _settings.SetText(CategoryKey, _current);
        _settings.SetText(TabsKey, string.Join(",", _tabOf.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));
    }

    private (HSlider Slider, Label Value) OpacityRow(Control box, string which, Func<float, bool> set)
    {
        var row = new HBoxContainer { Name = "opacity_" + which + "_row" };
        var name = new Label { Name = "opacity_" + which + "_label", Text = _strings.Get("prefs.opacity." + which), CustomMinimumSize = new Vector2(120, 0) };
        name.AccessibilityName = name.Text;
        row.AddChild(name);
        var slider = new HSlider { Name = "opacity_" + which, MinValue = 0, MaxValue = 100, Step = 1, CustomMinimumSize = new Vector2(220, 24), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        slider.AccessibilityName = _strings.Get("prefs.opacity." + which + ".named");
        slider.ValueChanged += v => { if (!_syncing) set((float)(v / 100.0)); };
        row.AddChild(slider);
        var value = new Label { Name = "opacity_" + which + "_value" };
        value.AccessibilityName = slider.AccessibilityName;
        row.AddChild(value);
        box.AddChild(row);
        return (slider, value);
    }

    /// <summary>The sliders show the opacities now in force (a preview counts).</summary>
    private void SyncOpacity()
    {
        bool was = _syncing;
        _syncing = true;
        foreach (var (row, v) in new[] { (_activeOpacity, _opacity.Active), (_inactiveOpacity, _opacity.Inactive) })
        {
            int percent = (int)Math.Round(v * 100f);
            row.Slider.Value = percent;
            row.Value.Text = _strings.Get("prefs.opacity.value", percent);
        }
        _syncing = was;
    }

    /// <summary>The page view of a settings page (null for the interface page, which is drawn apart).</summary>
    public PrefPageView? PageView(PrefPage page, string? tab = null) => _views.GetValueOrDefault((page, tab ?? TabOf(page.ToString().ToLowerInvariant())));

    /// <summary>The category list keeps the theme's gap between its buttons when they fit its place, and closes the gaps when they do not.</summary>
    private static void FitCategories(ScrollContainer scroll, VBoxContainer nav)
    {
        nav.RemoveThemeConstantOverride("separation");
        int gap = nav.GetThemeConstant("separation");
        int buttons = nav.GetChildCount();
        float height = 0;
        foreach (var c in nav.GetChildren())
            if (c is Control ctl && ctl.Visible)
                height += ctl.GetCombinedMinimumSize().Y;
        if (height + gap * Math.Max(0, buttons - 1) > scroll.Size.Y)
            nav.AddThemeConstantOverride("separation", 0);
    }

    /// <summary>
    /// The category list stands beside the page while the window has room for both (the list's width, the gap, and the widest page's
    /// content), and the buttons are all in view; otherwise a drop-down above the page stands in for it, so no sideways scroll bar
    /// appears and no category is cut off or behind a scroll bar.
    /// </summary>
    public override void _EnterTree()
    {
        // the layout is also chosen when the usable width changes without this panel's own size changing: the interface size (the
        // window's content scale) changes the width in interface units, and the window may be moved or resized around the panel
        UiTheme.Changed += UpdateNavigationLater;
        GetViewport().SizeChanged += UpdateNavigationLater;
        UpdateNavigationLater();
    }

    public override void _ExitTree()
    {
        SaveView();   // also from a minimized window, which was never closed
        UiTheme.Changed -= UpdateNavigationLater;
        if (GetViewport() is { } viewport)
            viewport.SizeChanged -= UpdateNavigationLater;
    }

    /// <summary>Chooses the layout after the frame's other size changes (the window's content scale follows the theme change).</summary>
    private void UpdateNavigationLater() => CallDeferred(MethodName.UpdateNavigation);

    /// <summary>The pages stop asking for their usual width when the view or the window itself cannot give it (they would scroll
    /// sideways).</summary>
    private void UpdateCompact()
    {
        float view = GetViewport()?.GetVisibleRect().Size.X ?? 0;
        bool compact = (view > 0 && view + 0.5f < WideWindow) || (_windowWidth > 0 && _windowWidth < UsualWindowWidth);
        if (compact == _compactPages)
            return;
        _compactPages = compact;
        foreach (var page in _views.Values)
            page.Compact = compact;
    }

    private void UpdateNavigation()
    {
        UpdateCompact();
        float buttonsHeight = 0;
        foreach (var c in _navList.GetChildren())
            if (c is Control { Visible: true } button)
                buttonsHeight += button.GetCombinedMinimumSize().Y;
        // judged from the window, not from this panel's own size: the pages' minimum width sizes the window when it has room, so the panel's
        // size would answer with whatever it was last given
        float window = GetViewport()?.GetVisibleRect().Size.X ?? 0;
        bool narrow = window > 0 && window + 0.5f < WideWindow;
        bool tall = buttonsHeight > _body.Size.Y + 0.5f;
        bool dropdown = narrow || tall;
        if (dropdown == _dropdownMode)
            return;
        // a control that is hidden or taken out of the tree loses the keyboard focus: the one now showing takes it, so a person using the
        // keyboard stays on the category control. Focus on the category controls or on the size drop-down counts (a person who has just chosen a size
        // is on it); a text field or slider keeps the keyboard.
        var focusOwner = GetViewport()?.GuiGetFocusOwner();
        bool hadFocus = focusOwner is not null && (focusOwner == _navDropdown || focusOwner == _scale || (focusOwner is Button navButton && _nav.ContainsValue(navButton)));
        _dropdownMode = dropdown;
        _navScroll.Visible = !dropdown;
        _navDropdown.Reparent(dropdown ? _footer : _content, false);
        if (dropdown)
            _footer.MoveChild(_navDropdown, 0);
        _navDropdown.Visible = dropdown;
        _navDropdown.Select(Array.IndexOf(Categories, _current));
        if (hadFocus)
            (dropdown ? (Control)_navDropdown : _nav.TryGetValue(_current, out var back) ? back : null)?.CallDeferred(Control.MethodName.GrabFocus);
    }

    /// <summary>Shows one category's page (a name from <see cref="Categories"/>), on the given tab or the one last shown there.</summary>
    public void ShowCategory(string id, string? tab = null)
    {
        if (Array.IndexOf(Categories, id) < 0)
            return;
        _current = id;
        var tabs = PreferenceTabs.Of(id);
        if (tab is not null && tabs.Contains(tab))
            _tabOf[id] = tab;
        string shown = TabOf(id);
        foreach (var (key, button) in _nav)
            button.SetPressedNoSignal(key == id);
        _navDropdown.Select(Array.IndexOf(Categories, id));
        bool was = _syncing;
        _syncing = true;
        _tabs.ClearTabs();
        foreach (var t in tabs)
            _tabs.AddTab(_strings.Get(PreferenceTabs.TitleKey(id, t)));
        _tabs.CurrentTab = tabs.ToList().IndexOf(shown);
        _syncing = was;
        foreach (var (name, scroll) in _interfaceScrolls)
            scroll.Visible = id == "interface" && name == shown;
        foreach (var ((page, t), view) in _views)
            view.Visible = id == page.ToString().ToLowerInvariant() && t == shown;
        ResetButton.Text = _strings.Get(id == "interface" ? "prefs.reset" : "prefs.reset.page");
        ResetButton.AccessibilityName = ResetButton.Text;
        SayNothing();
        SyncViews();
    }

    private void SayNothing()
    {
        foreach (var label in new[] { _status, _message })
        {
            label.Text = string.Empty;
            label.Visible = false;
        }
    }

    /// <summary>Shows the page and tab a setting is on, scrolled to its row, with the keyboard on its control so the row is highlighted (the
    /// command list's settings results open here). False when no page shows that setting.</summary>
    public bool ShowSetting(string key)
    {
        if (PreferenceTabs.Find(key) is not { } at)
            return false;
        ShowCategory(at.Category, at.Tab);
        if (ControlFor(key) is not { } control)
            return false;
        // once the row shows (the window may open in the same frame, and takes the keyboard as it opens), for at most ten frames
        var tree = GetTree();
        int frames = 0;
        void Step()
        {
            tree.ProcessFrame -= Step;
            frames++;
            if (!control.IsVisibleInTree() || frames < 2)
            {
                if (frames < 10)
                    tree.ProcessFrame += Step;
                return;
            }
            for (Node? n = control.GetParent(); n is not null; n = n.GetParent())
                if (n is ScrollContainer scroll)
                {
                    scroll.EnsureControlVisible(control);
                    break;
                }
            // the row's control, or the part of it that takes the keyboard (a number box's text field)
            if (Focusable(control) is { } target)
                target.GrabFocus();
        }
        static Control? Focusable(Control c)
        {
            if (c.FocusMode != FocusModeEnum.None && c.Visible)
                return c;
            foreach (var child in c.GetChildren(includeInternal: true))
                if (child is Control k && Focusable(k) is { } found)
                    return found;
            return null;
        }
        if (tree is not null)
            tree.ProcessFrame += Step;
        return true;
    }

    private PrefPage? CurrentPage => Enum.TryParse<PrefPage>(_current, ignoreCase: true, out var page) ? page : null;

    private void SyncViews()
    {
        foreach (var view in _views.Values)
            view.Sync();
    }

    private void ResetCurrent()
    {
        if (CurrentPage is { } page)
            _model.Reset(page);
        else
        {
            _page.ResetToPreset();
            _opacity.Reset();
        }
    }

    /// <summary>Cancel: every change made since the window opened is put back, on every page, and the window closes.</summary>
    public void CancelAndClose()
    {
        CancelEdits();
        Say(string.Empty, error: false);
        CloseRequested?.Invoke();
    }

    /// <summary>OK: every page is kept and the window closes. A readability row that is too low asks first and the window stays open;
    /// so does a settings file that cannot be written.</summary>
    public bool Ok(bool confirmed)
    {
        if (Save(confirmed) != SaveOutcome.Saved)
            return false;
        if (!_model.SaveAll())
        {
            Say(_strings.Get("prefs.save.failed.page"), error: true);
            return false;
        }
        Say(string.Empty, error: false);
        CloseRequested?.Invoke();
        return true;
    }

    /// <summary>Starts the page from this account's saved theme and the grid's accent (null: the grid has none). Edits not saved are dropped.</summary>
    public void Bind(string accountKey, UiColour? gridAccent)
    {
        _account = accountKey;
        _model = new PreferencesModel(_settings, accountKey);
        var choice = ThemeStore.Load(_settings, accountKey);
        Attach(new InterfacePreferences(choice, gridAccent, ThemeStore.ScaleOwn(_settings, accountKey, choice), DisplayScaleProbe.Reading()));
        Apply();
        SyncViews();
    }

    /// <summary>The grid published an accent (null: it has none, or the typed grid changed). The page is made again from the saved theme with it.</summary>
    public void SetGridAccent(UiColour? accent)
    {
        if (accent == _page.GridAccent)
            return;
        Attach(_page.WithGridAccent(accent));
        Apply();
    }

    /// <summary>Puts back the saved look (the Cancel button, and closing the window with edits not saved).</summary>
    public void CancelEdits()
    {
        _confirm.Visible = false;
        _page.Cancel();
        _opacity.Cancel();
        foreach (var page in Enum.GetValues<PrefPage>())
            _model.Cancel(page);
        Apply();
        Refresh();
    }

    /// <summary>Reads a theme file the person chose. A broken file is refused with a message and nothing changes.</summary>
    public bool ImportFrom(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say(_strings.Get("prefs.import.failed", e.GetType().Name), error: true);
            return false;
        }
        if (!_page.Import(text, out var error))
        {
            Say(_strings.Get("prefs.import.failed", error ?? ""), error: true);
            return false;
        }
        Say(_strings.Get("prefs.import.done"), error: false);
        return true;
    }

    /// <summary>Writes the look on screen as a theme file.</summary>
    public bool ExportTo(string path)
    {
        try { File.WriteAllText(path, _page.Export(Path.GetFileNameWithoutExtension(path))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say(_strings.Get("prefs.export.failed"), error: true);
            return false;
        }
        Say(_strings.Get("prefs.export.done"), error: false);
        return true;
    }

    /// <summary>Saves for the account. A readability row that is too low asks first (the question appears; Save anyway stores it).</summary>
    public SaveOutcome Save(bool confirmed)
    {
        var outcome = _page.Save(_settings, _account, confirmed);
        if (outcome == SaveOutcome.Saved && !_opacity.Save())
            outcome = SaveOutcome.Failed;
        _confirm.Visible = outcome == SaveOutcome.NeedsConfirmation;
        if (outcome == SaveOutcome.Saved)
            Say(_strings.Get("prefs.saved"), error: false);
        else if (outcome == SaveOutcome.Failed)
            Say(_strings.Get("prefs.save.failed"), error: true);
        return outcome;
    }

    private void Attach(InterfacePreferences page)
    {
        _page = page;
        _page.Changed += () => { Apply(); Refresh(); };
        Refresh();
    }

    /// <summary>The whole interface takes the working look.</summary>
    private void Apply() => UiTheme.Apply(_page.Tokens, _page.EffectiveScale);

    /// <summary>The sizes the Interface size drop-down offers.</summary>
    public static readonly int[] ScaleChoices = [100, 125, 150, 175, 200];

    /// <summary>
    /// Shows the size in force in the drop-down. A size that is not one of <see cref="ScaleChoices"/> (one saved by an earlier version, or by
    /// the grid's display scale) is kept as an entry of its own, in its place in the list, until another size is chosen.
    /// </summary>
    private void SyncScale(int percent)
    {
        var sizes = ScaleChoices.Contains(percent) ? ScaleChoices : ScaleChoices.Append(percent).Order().ToArray();
        bool same = _scale.ItemCount == sizes.Length;
        for (int i = 0; same && i < sizes.Length; i++)
            same = _scale.GetItemId(i) == sizes[i];
        if (!same)
        {
            _scale.Clear();
            foreach (var size in sizes)
                _scale.AddItem(_strings.Get("prefs.scale.value", size), size);
        }
        _scale.Select(Array.IndexOf(sizes, percent));
    }

    private void Refresh()
    {
        _syncing = true;
        var t = _page.Tokens;
        foreach (var (id, button) in _cards)
        {
            button.SetPressedNoSignal(_page.Working.Preset == id);
            button.ThemeTypeVariation = _page.Working.Preset == id ? ReverieStyle.SegmentSelected : ReverieStyle.Segment;
        }
        SyncScale(_page.EffectiveScale);
        _gridAccent.ButtonPressed = _page.Working.UseGridAccent;
        _gridAccent.Disabled = _page.GridAccent is null;
        _gridNote.Visible = _page.GridAccent is null;
        _customAccent.Color = ShellTheme.C(t.Accent);
        _pickers["panel"].Color = ShellTheme.C(t.Panel.Opaque());
        _pickers["bar"].Color = ShellTheme.C(t.Bar);
        _pickers["text"].Color = ShellTheme.C(t.Text);
        _pickers["text2"].Color = ShellTheme.C(t.TextSecondary);
        var rows = _page.Readability;
        for (int i = 0; i < _rows.Count && i < rows.Count; i++)
        {
            _rows[i].Ratio.Text = _strings.Get("prefs.read.ratio", rows[i].Ratio.ToString("0.0", CultureInfo.InvariantCulture));
            _rows[i].Verdict.Text = _strings.Get(rows[i].Readable ? "prefs.read.ok" : "prefs.read.low");
            _rows[i].Verdict.ThemeTypeVariation = rows[i].Readable ? UiTheme.AccentLabel : UiTheme.ErrorLabel;
            _rows[i].Ratio.AccessibilityName = _rows[i].Ratio.Text;
            _rows[i].Verdict.AccessibilityName = _rows[i].Verdict.Text;
            _rows[i].Name.AccessibilityName = _strings.Get("prefs.read.named", _rows[i].Name.Text, _rows[i].Ratio.Text, _rows[i].Verdict.Text);
        }
        _confirm.Visible = _confirm.Visible && System.Linq.Enumerable.Any(rows, r => !r.Readable);
        _syncing = false;
    }

    private void Say(string text, bool error)
    {
        var label = _current == "interface" ? _message : _status;
        label.Text = text;
        label.Visible = text.Length > 0;
        label.AccessibilityName = text;
        // the window is restyled: a muted line set again keeps the Reverie component the restyle gave it
        ReverieRestyle.SetVariation(label, error ? UiTheme.ErrorLabel : UiTheme.MutedLabel);
    }

    private static UiColour Pick(Color c) => new(c.R, c.G, c.B);

    private Label Heading(string text)
    {
        var l = new Label { Text = text, ThemeTypeVariation = UiTheme.TitleLabel };
        l.AccessibilityName = text;
        return l;
    }

    private static Button Button(string text, string name)
    {
        var b = new Button { Name = name, Text = text };
        b.AccessibilityName = text;
        return b;
    }

    private void Row(GridContainer grid, string key, string labelKey, Action<UiColour?> set)
    {
        string text = _strings.Get(labelKey);
        var label = new Label { Name = "label_" + key, Text = text, CustomMinimumSize = new Vector2(150, 0) };   // a label column with the swatch right beside it
        label.AccessibilityName = text;
        var picker = new ColourButton { Name = "pick_" + key, CustomMinimumSize = new Vector2(96, 28) };
        picker.AccessibilityName = text;
        picker.ColorChanged += c => { if (!_syncing) set(Pick(c)); };
        _pickers[key] = picker;
        grid.AddChild(label);
        grid.AddChild(picker);
    }
}
