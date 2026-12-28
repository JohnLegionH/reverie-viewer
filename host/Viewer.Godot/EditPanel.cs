// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using Viewer.Core.Building;
using Viewer.Core.Meshing;
using Viewer.Shell;
using Viewer.Shell.Build;

namespace Viewer.Godot;

/// <summary>
/// The Build window, laid out as the official build floater (floater_tools.xml, read as behaviour): a settings search; the tool area
/// (Focus, Grab, Edit, Create with Undo and Redo; Move, Rotate, Stretch, Select Face; Stretch Both Sides, Stretch Textures, Snap;
/// Edit linked, Link, Unlink; the Create shapes while Create is the tool); a hint line; one line naming the selection; and the tabs
/// General, Object, Features, Texture, Content and our Arrange, the last one shown remembered. Each tab scrolls on its own in a view
/// too small for the window. What the layout decides (which tab holds what, the hint, the search) is in <see cref="BuildLayout"/>,
/// tested without the engine. It only shows what <see cref="EditController"/> holds and hands every change to it. Main thread only.
/// </summary>
public partial class EditPanel : VBoxContainer
{
    public const string FloaterId = "build";

    /// <summary>Whether the Land tool exists. It is not built, so the window has no segment for it (UI-STANDARD U9: an unbuilt feature is
    /// absent, not shown greyed). Set when the land tools are built.</summary>
    private static bool LandToolBuilt => EditController.LandToolBuilt;

    /// <summary>The width of the label column: every label of a one-column tab stands in a column this wide with its control beside it
    /// (UI-STANDARD U1).</summary>
    internal const float LabelColumn = 112;

    /// <summary>The narrower label columns of the two-column tabs (Object and Features).</summary>
    internal const float ShapeLabelColumn = 72, PairLabelColumn = 74;

    private static Label LabelCell(string name, string text) => new() { Name = name, Text = text, CustomMinimumSize = new Vector2(LabelColumn, 0), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A label in the label column with its control beside it; the line is named "&lt;row&gt;_line" so a search hides it with the row.</summary>
    private HBoxContainer Line(string name, string key, Control control)
    {
        var line = new HBoxContainer { Name = name + "_line" };
        line.AddChild(LabelCell(name + "_label", _s.Get(key)));
        control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(control);
        return line;
    }

    private sealed record TabParts(Button Button, ScrollContainer Page, VBoxContainer Body);

    private readonly StringTable _s;
    private readonly Func<EditController?> _edit;
    private readonly Dictionary<BuildTool, Button> _tools = new();
    private readonly Dictionary<ManipMode, Button> _manips = new();
    private readonly PanelContainer _manipTrack;
    private readonly HBoxContainer _card, _linkRow;
    private readonly GridContainer _editOptions;
    private readonly Button _faceMode, _undo, _redo;
    private readonly CheckBox _linked, _snap, _snapObjects, _both, _stretchTex, _ownedOnly;
    private readonly Label _counts;
    private readonly Label _status, _hint, _cardName, _cardPicked, _cardOwner, _searchStatus;
    private readonly LineEdit _search;
    private readonly Dictionary<BuildTab, TabParts> _tabs = new();
    private readonly BuildTabMemory _memory;
    private readonly HashSet<Control> _hiddenBySearch = new();
    private bool _ctrlHeld, _shiftHeld;
    public Button Link { get; }
    public Button Unlink { get; }

    // Object (the official General tab)
    private readonly LineEdit _name, _desc;
    private readonly Label _creator, _owner;
    private readonly CheckBox _shareGroup, _anyMove, _anyCopy, _nextModify, _nextCopy, _nextTransfer;
    // Placement and Shape (the official Object tab)
    private readonly SpinBox[] _pos = new SpinBox[3], _size = new SpinBox[3], _rot = new SpinBox[3], _pivotOffset = new SpinBox[3];

    /// <summary>The Position, Size, Rotation and pivot boxes, for checks.</summary>
    public IEnumerable<SpinBox> CoordinateBoxes => _pos.Concat(_size).Concat(_rot).Concat(_pivotOffset);

    /// <summary>Another account is here: the coordinates of what the last one had selected go (with nothing selected the boxes are
    /// not filled again).</summary>
    public void ForgetAccount()
    {
        foreach (var box in CoordinateBoxes)
        {
            // SetValueNoSignal leaves the old text drawn until something redraws it. Setting the value rewrites the text, and with
            // signals held nothing is sent for it; away from 0 first, so that a box already at 0 with other text typed is rewritten
            box.SetBlockSignals(true);
            box.Value = box.MaxValue;
            box.Value = 0;
            box.SetBlockSignals(false);
        }
    }
    private readonly OptionButton _pivotMode, _pivotUnit;
    private readonly OptionButton _alignAxis, _alignTarget;
    private readonly Button[] _alignEdge = new Button[3];
    private readonly OptionButton _distributeAxis;
    private readonly Button[] _distributeMode = new Button[2];
    private readonly OptionButton _mirrorAxis, _mirrorPlane;
    private readonly Button _mirror, _mirrorCopy, _mirrorNoticeOk;
    private readonly VBoxContainer _mirrorNotice;
    private readonly Label _mirrorNoticeText;
    private readonly CheckBox _locked, _physical, _temporary, _phantom;
    private readonly OptionButton _type, _hole;
    private readonly Dictionary<string, (Control Row, SpinBox A, SpinBox? B)> _shape = new();

    private bool _filling;
    public string? LastRefusal { get; private set; }

    private readonly EditTextureTab _textureTab;
    private readonly Container _createRow;
    private readonly CheckBox _keepTool, _copySelection, _copyCenters, _copyRotates;
    private readonly Dictionary<Viewer.Core.Building.CreateShape, Button> _shapeButtons = new();
    // For sale, when left-clicked and the land impact (the official General tab and status line)
    private readonly CheckBox _forSale;
    private readonly SpinBox _price;
    private readonly Label _priceLabel;
    private readonly OptionButton _saleType, _clickAction;
    private readonly Label _impact;
    /// <summary>Raised when Keep Tool selected is ticked or cleared (the viewer remembers it).</summary>
    public event Action<bool>? KeepToolChanged;
    private readonly Dictionary<ObjectClip, Button> _pasteButtons = new();

    public EditTextureTab TextureTab => _textureTab;
    private readonly EditFeaturesTab _featuresTab;
    private readonly EditContentTab _contentTab;
    private readonly Func<Guid, string?>? _names;
    public EditFeaturesTab FeaturesTab => _featuresTab;
    public EditContentTab ContentTab => _contentTab;

    public EditPanel(StringTable strings, Func<EditController?> edit, Func<Viewer.Core.Inventory.InventoryModel?>? inventory = null, SettingsService? settings = null,
        Func<Guid>? agent = null, Func<Guid, string?>? names = null)
    {
        _s = strings;
        _edit = edit;
        _names = names;
        _memory = new BuildTabMemory(settings ?? new SettingsService(null));
        Name = "edit_panel";
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 2);
        // the window is as narrow as the official one, so its controls are drawn with the caption size
        Theme = new Theme { DefaultFontSize = UiTheme.Tokens.FontCaption };

        // ---------------- the settings search ----------------
        _search = new LineEdit
        {
            Name = "build_search", PlaceholderText = strings.Get("edit.search"), TooltipText = strings.Get("edit.search.tip"), ClearButtonEnabled = true,
            RightIcon = ReverieIcons.Get(LucideIcons.Search),
        };
        _search.AccessibilityName = strings.Get("edit.search");
        _search.TextChanged += ApplySearch;
        // how many linksets and parts are selected stands beside the search box: above the scrolled sections, so it shows with every tool,
        // whatever is open or closed, and it takes no height from them
        _search.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _counts = new Label { Name = "selection_counts", ThemeTypeVariation = ReverieStyle.Caption, VerticalAlignment = VerticalAlignment.Center };
        var searchRow = new HBoxContainer { Name = "search_row" };
        searchRow.AddThemeConstantOverride("separation", 8);
        searchRow.AddChild(_search);
        searchRow.AddChild(_counts);
        AddChild(searchRow);
        _searchStatus = new Label { Name = "search_status", AutowrapMode = TextServer.AutowrapMode.WordSmart, ThemeTypeVariation = ReverieStyle.Caption };
        AddChild(_searchStatus);

        // ---------------- the tools: one segmented row, with Undo and Redo beside it ----------------
        var toolRow = new HBoxContainer { Name = "tool_row" };
        var toolTrack = new PanelContainer { Name = "tools_track", ThemeTypeVariation = ReverieStyle.Track, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var tools = new HBoxContainer { Name = "tools" };
        tools.AddThemeConstantOverride("separation", 2);
        foreach (var (tool, key) in new[] { (BuildTool.Focus, "edit.tool.focus"), (BuildTool.Move, "edit.tool.move"), (BuildTool.Edit, "edit.tool.edit"),
                     (BuildTool.Create, "edit.tool.create"), (BuildTool.Land, "edit.tool.land") }.Where(t => t.Item1 != BuildTool.Land || LandToolBuilt))
        {
            // each tool's tooltip names it with its shortcut (the Build menu's Ctrl+1 to Ctrl+5)
            var b = new Button
            {
                Name = "tool_" + tool.ToString().ToLowerInvariant(), Text = strings.Get(key), ToggleMode = true, TooltipText = strings.Get(key + ".tip"),
                SizeFlagsHorizontal = SizeFlags.ExpandFill, ThemeTypeVariation = ReverieStyle.Segment,
            };
            b.AccessibilityName = b.Text;
            b.Pressed += () => ToolChosen?.Invoke(tool);
            tools.AddChild(b);
            _tools[tool] = b;
        }
        toolTrack.AddChild(tools);
        toolRow.AddChild(toolTrack);
        _undo = new Button { Name = "undo", Text = strings.Get("edit.undo"), TooltipText = strings.Get("edit.undo.tip") };
        _undo.AccessibilityName = strings.Get("edit.undo.tip");
        _undo.Pressed += () => { _edit()?.Undo(); Refresh(); };
        _redo = new Button { Name = "redo", Text = strings.Get("edit.redo"), TooltipText = strings.Get("edit.redo.tip") };
        _redo.AccessibilityName = strings.Get("edit.redo.tip");
        _redo.Pressed += () => { _edit()?.Redo(); Refresh(); };
        toolRow.AddChild(_undo);
        toolRow.AddChild(_redo);
        AddChild(toolRow);

        // ---------------- the Edit modes ----------------
        // Move, Rotate, Stretch or Face: which handles the Edit and Grab tools show (floater_tools.xml's radio group; Ctrl and Ctrl+Shift
        // switch while held); Face is the official Select Face
        _manipTrack = new PanelContainer { Name = "manip_track", ThemeTypeVariation = ReverieStyle.Track };
        _manipTrack.AccessibilityName = strings.Get("edit.modes");
        var manips = new HBoxContainer { Name = "manip" };
        manips.AddThemeConstantOverride("separation", 2);
        foreach (var (mode, key) in new[] { (ManipMode.Move, "edit.manip.move"), (ManipMode.Rotate, "edit.manip.rotate"), (ManipMode.Scale, "edit.manip.scale") })
        {
            var b = Segment("manip_" + mode.ToString().ToLowerInvariant(), key);
            b.Pressed += () => { if (_edit() is { } e) { e.SelectFaces = false; e.Manip = mode; } Refresh(); };
            manips.AddChild(b);
            _manips[mode] = b;
        }
        _faceMode = Segment("manip_face", "edit.manip.face");
        _faceMode.Pressed += () => { if (_edit() is { } e) e.SelectFaces = true; Refresh(); };
        manips.AddChild(_faceMode);
        _manipTrack.AddChild(manips);
        AddChild(_manipTrack);

        // ---------------- stretching and snapping, then linking ----------------
        _editOptions = new GridContainer { Name = "edit_options", Columns = 2 };
        _editOptions.AddThemeConstantOverride("v_separation", 0);
        _both = Tick(_editOptions, "stretch_both", "edit.stretch_both", on => { if (_edit() is { } e) e.StretchBothSides = on; });
        _stretchTex = Tick(_editOptions, "stretch_textures", "edit.stretch_textures", on => { if (_edit() is { } e) e.StretchTextures = on; });
        _snap = Tick(_editOptions, "snap", "edit.snap", on => { if (_edit() is { } e) e.SnapEnabled = on; });
        _snapObjects = Tick(_editOptions, "snap_objects", "edit.snap_objects", on => { if (_edit() is { } e) e.SnapToObjects = on; });
        _snapObjects.TooltipText = _s.Get("edit.snap_objects.tip");
        foreach (var c in _editOptions.GetChildren().OfType<Control>())
            c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        AddChild(_editOptions);
        _linkRow = new HBoxContainer { Name = "link_row" };
        _linked = Tick(_linkRow, "linked", "edit.linked", on => { if (_edit() is { } e) e.EditLinked = on; });
        _linked.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Link = new Button { Name = "link", Text = strings.Get("edit.link") };
        Link.AccessibilityName = Link.Text;
        Link.Pressed += () => DoLink();
        Unlink = new Button { Name = "unlink", Text = strings.Get("edit.unlink") };
        Unlink.AccessibilityName = Unlink.Text;
        Unlink.Pressed += () => _edit()?.Unlink();
        _linkRow.AddChild(Link);
        _linkRow.AddChild(Unlink);
        AddChild(_linkRow);

        // the Create tool's option: after a placement the tool stays Create instead of handing back to Edit (floater_tools.xml "checkbox sticky",
        // CreateToolKeepSelected); shown only while Create is the tool, as the official window shows it
        _createRow = new VBoxContainer { Name = "create_options" };
        _createRow.AddThemeConstantOverride("separation", 1);
        // the fifteen shape buttons in the official order (floater_tools.xml ToolCube to ToolGrass); pressing one also turns Copy selection off
        // four equal columns, so the rows line up (the names are up to twelve letters)
        var shapeRow = new GridContainer { Name = "create_shapes", Columns = 4 };
        shapeRow.AddThemeConstantOverride("v_separation", 1);
        shapeRow.AddThemeConstantOverride("h_separation", 2);
        foreach (var kind in Viewer.Core.Building.CreateShapes.All)
        {
            string key = "edit.shape." + kind.ToString().ToLowerInvariant();
            var b = new Button { Name = "shape_" + kind.ToString().ToLowerInvariant(), Text = strings.Get(key), TooltipText = strings.Get(key), ToggleMode = true, ThemeTypeVariation = ReverieStyle.NarrowSegment,
                SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(82, 0) };
            b.AccessibilityName = strings.Get(key);
            var chosen = kind;
            b.Pressed += () => { _edit()?.ChooseShape(chosen); Refresh(); };
            shapeRow.AddChild(b);
            _shapeButtons[kind] = b;
        }
        _createRow.AddChild(shapeRow);
        var createChecks = new GridContainer { Name = "create_checks", Columns = 2 };
        createChecks.AddThemeConstantOverride("v_separation", 0);
        _keepTool = Tick(createChecks, "keep_tool", "edit.keep_tool", on => { if (_edit() is { } e) e.KeepToolSelected = on; KeepToolChanged?.Invoke(on); });
        _copySelection = Tick(createChecks, "copy_selection", "edit.copy_selection", on => { if (_edit() is { } e) e.CopySelection = on; Refresh(); });
        _copyCenters = Tick(createChecks, "copy_centers", "edit.copy_centers", on => { if (_edit() is { } e) e.CopyCenters = on; });
        _copyRotates = Tick(createChecks, "copy_rotates", "edit.copy_rotates", on => { if (_edit() is { } e) e.CopyRotates = on; });
        _createRow.AddChild(createChecks);
        AddChild(_createRow);

        // ---------------- the hint line: what the tool does, and its keys ----------------
        _hint = new Label
        {
            Name = "hint", ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ThemeTypeVariation = ReverieStyle.Caption, MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(_hint);

        // ---------------- the selection line ----------------
        // the object's name, what is picked and the land impact, on one line (not shown for Create); the owner is in its tooltip
        _card = new HBoxContainer { Name = "selection_card", MouseFilter = MouseFilterEnum.Stop };
        _card.AddThemeConstantOverride("separation", 8);
        _cardName = Trimmed("card_name", ReverieStyle.CardHeading);
        _cardPicked = new Label { Name = "card_picked", ThemeTypeVariation = ReverieStyle.Caption };
        _cardOwner = new Label { Name = "card_owner", Visible = false };
        _impact = Trimmed("land_impact", ReverieStyle.Caption);
        _impact.AccessibilityName = strings.Get("edit.card.land_impact");
        _impact.SizeFlagsStretchRatio = 1.6f;
        _card.AddChild(_cardName);
        _card.AddChild(_cardPicked);
        _card.AddChild(_impact);
        _card.AddChild(_cardOwner);
        AddChild(_card);
        _status = new Label { Name = "status", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _status.AccessibilityName = strings.Get("edit.title");
        AddChild(_status);

        // ---------------- the tabs, each scrolling on its own ----------------
        SetMeta(FloaterFrame.SizedForLargestPage, true);
        var tabTrack = new PanelContainer { Name = "tabs_track", ThemeTypeVariation = ReverieStyle.Track };
        var tabRow = new HBoxContainer { Name = "tabs" };
        tabRow.AddThemeConstantOverride("separation", 0);
        tabTrack.AddChild(tabRow);
        AddChild(tabTrack);
        foreach (var tab in Enum.GetValues<BuildTab>())
        {
            string name = BuildLayout.NameOf(tab);
            var button = Segment("tab_" + name, BuildLayout.TitleKey(tab), tip: false);
            var chosen = tab;
            button.Pressed += () => ShowTab(chosen);
            tabRow.AddChild(button);
            var page = new ScrollContainer { Name = "tabpage_" + name, SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, Visible = false,
                // never squeezed to nothing: in a view too small even for the tool area the whole window scrolls and the tab keeps this much
                CustomMinimumSize = new Vector2(0, 120) };
            var body = new VBoxContainer { Name = name + "_page", SizeFlagsHorizontal = SizeFlags.ExpandFill };
            body.AddThemeConstantOverride("separation", 1);
            page.AddChild(body);
            page.SetMeta(FloaterFrame.PageAlternative, true);
            AddChild(page);
            _tabs[tab] = new TabParts(button, page, body);
        }

        // ---------------- Object: the flags and the place, size and rotation on the left; the building block on the right ----------------
        // 8 units under the window's width, so the tab's scroll bar in a small view never widens the window
        var objectPage = Body(BuildTab.Object);
        var columns = new HBoxContainer { Name = "object_columns" };
        columns.AddThemeConstantOverride("separation", 4);
        var left = new VBoxContainer { Name = "object_left", CustomMinimumSize = new Vector2(136, 0) };
        var shape = new VBoxContainer { Name = "object_right", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 1);
        shape.AddThemeConstantOverride("separation", 1);
        columns.AddChild(left);
        columns.AddChild(shape);
        objectPage.AddChild(columns);
        // the four flags in one row across both columns: their names do not fit beside each other in the left one
        var flags = new HFlowContainer { Name = "flags" };
        _locked = Tick(flags, "locked", "edit.locked", on => _edit()?.SetLocked(on));
        _physical = Tick(flags, "physical", "edit.physical", _ => SendFlags());
        _temporary = Tick(flags, "temporary", "edit.temporary", _ => SendFlags());
        _phantom = Tick(flags, "phantom", "edit.phantom", _ => SendFlags());
        objectPage.AddChild(flags);
        objectPage.MoveChild(flags, 0);
        Column(left, "position", "edit.position", _pos, -256, 8192, 0.001, ObjectClip.Position, v => _edit()?.SetPosition(v));
        Column(left, "size", "edit.size", _size, 0.001, 256, 0.001, ObjectClip.Size, v => _edit()?.SetSize(v));
        Column(left, "rotation", "edit.rotation", _rot, -9999, 9999, 0.05, ObjectClip.Rotation, v => _edit()?.SetRotation(v));
        // copy and paste all three, and the object's parameters (llpanelobject.cpp)
        var clip = new HBoxContainer { Name = "object_clipboard" };
        clip.AddChild(ClipButton("copy_all", "edit.copy_all", "edit.copy_all", ObjectClip.All, paste: false));
        clip.AddChild(ClipButton("paste_all", "edit.paste_all", "edit.paste_all", ObjectClip.All, paste: true));
        clip.AddChild(ClipButton("copy_params", "edit.short.copy_params", "edit.copy_params", ObjectClip.Parameters, paste: false));
        clip.AddChild(ClipButton("paste_params", "edit.short.paste_params", "edit.paste_params", ObjectClip.Parameters, paste: true));
        foreach (var c in clip.GetChildren().OfType<Control>())
            c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        objectPage.AddChild(clip);

        // ---------------- the building block, in the official order (floater_tools.xml) ----------------
        _type = new OptionButton { Name = "prim_type", ClipText = true, TooltipText = strings.Get("edit.prim_type") };
        _type.AccessibilityName = strings.Get("edit.prim_type");
        foreach (var k in Enum.GetValues<PrimKind>())
            _type.AddItem(strings.Get("edit.type." + k.ToString().ToLowerInvariant()), (int)k);
        _type.ItemSelected += i => { if (!_filling && (PrimKind)_type.GetItemId((int)i) is var k && k != PrimKind.Sculpt) _edit()?.SetShape(ShapeRules.OfKind(k)); };
        shape.AddChild(_type);
        ShapeRow(shape, "path_cut", "edit.path_cut", 0, 1, 0.025, true);
        ShapeRow(shape, "hollow", "edit.hollow", 0, 95, 5, false);
        ShapeRow(shape, "skew", "edit.skew", -0.95, 0.95, 0.05, false);
        _hole = new OptionButton { Name = "hollow_shape", ClipText = true };
        _hole.AccessibilityName = strings.Get("edit.hollow_shape");
        foreach (var (key, id) in new[] { ("same", 0x00), ("circle", 0x10), ("square", 0x20), ("triangle", 0x30) })
            _hole.AddItem(strings.Get("edit.hole." + key), id);
        _hole.ItemSelected += _ => SendShape();
        var holeLine = Line("hollow_shape", "edit.hollow_shape", _hole);
        if (holeLine.GetChild(0) is Label holeLabel)
            holeLabel.CustomMinimumSize = new Vector2(ShapeLabelColumn, 0);
        shape.AddChild(holeLine);
        ShapeRow(shape, "twist", "edit.twist", -360, 360, 1, true);
        ShapeRow(shape, "taper", "edit.taper", -1, 1, 0.01, true);
        ShapeRow(shape, "hole_size", "edit.hole_size", 0.05, 1, 0.01, true);
        ShapeRow(shape, "top_shear", "edit.top_shear", -0.5, 0.5, 0.01, true);
        ShapeRow(shape, "profile_cut", "edit.profile_cut", 0, 1, 0.02, true);
        ShapeRow(shape, "dimple", "edit.dimple", 0, 1, 0.02, true);
        ShapeRow(shape, "slice", "edit.slice", 0, 1, 0.02, true);
        ShapeRow(shape, "radius", "edit.radius", -1, 1, 0.01, false);
        ShapeRow(shape, "revolutions", "edit.revolutions", 1, 4, 0.1, false);

        // ---------------- Arrange ----------------
        // Align: pick the axis (of the grid's frame) and what to line up to, then press the edge to line up: Min, Centre or Max
        var arrange = Body(BuildTab.Arrange);
        _alignAxis = new OptionButton { Name = "align_axis", AccessibilityName = _s.Get("edit.align") };
        foreach (var (axis, key) in new[] { (ArrangeAxis.X, "edit.align.x"), (ArrangeAxis.Y, "edit.align.y"), (ArrangeAxis.Z, "edit.align.z") })
            _alignAxis.AddItem(_s.Get(key), (int)axis);
        arrange.AddChild(Line("align_axis", "edit.align", _alignAxis));
        _alignTarget = new OptionButton { Name = "align_target", AccessibilityName = _s.Get("edit.align.to") };
        _alignTarget.AddItem(_s.Get("edit.align.to.box"), (int)ArrangeTarget.SelectionBox);
        _alignTarget.AddItem(_s.Get("edit.align.to.last"), (int)ArrangeTarget.LastSelected);
        arrange.AddChild(Line("align_target", "edit.align.to", _alignTarget));
        var edges = new HBoxContainer { Name = "align_edge" };
        foreach (var (edge, key, i) in new[] { (ArrangeEdge.Min, "edit.align.min", 0), (ArrangeEdge.Centre, "edit.align.centre", 1), (ArrangeEdge.Max, "edit.align.max", 2) })
        {
            var b = new Button { Name = "align_" + edge.ToString().ToLowerInvariant(), Text = _s.Get(key), TooltipText = _s.Get("edit.align.tip"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            b.AccessibilityName = b.Text;
            b.Pressed += () => _edit()?.Align((ArrangeAxis)_alignAxis.GetItemId(_alignAxis.Selected), edge, (ArrangeTarget)_alignTarget.GetItemId(_alignTarget.Selected));
            _alignEdge[i] = b;
            edges.AddChild(b);
        }
        arrange.AddChild(Line("align_edge", "edit.align.edge", edges));
        // Distribute: the axis, then Centres (equal steps between centres) or Gaps (equal space between boxes); the outer two stay
        _distributeAxis = new OptionButton { Name = "distribute_axis", AccessibilityName = _s.Get("edit.distribute") };
        foreach (var (axis, key) in new[] { (ArrangeAxis.X, "edit.align.x"), (ArrangeAxis.Y, "edit.align.y"), (ArrangeAxis.Z, "edit.align.z") })
            _distributeAxis.AddItem(_s.Get(key), (int)axis);
        arrange.AddChild(Line("distribute_axis", "edit.distribute", _distributeAxis));
        var modes = new HBoxContainer { Name = "distribute_mode" };
        foreach (var (mode, key, i) in new[] { (DistributeMode.Centres, "edit.distribute.centres", 0), (DistributeMode.Gaps, "edit.distribute.gaps", 1) })
        {
            var b = new Button { Name = "distribute_" + mode.ToString().ToLowerInvariant(), Text = _s.Get(key), TooltipText = _s.Get("edit.distribute.tip_" + mode.ToString().ToLowerInvariant()), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            b.AccessibilityName = b.Text;
            b.Pressed += () => _edit()?.Distribute((ArrangeAxis)_distributeAxis.GetItemId(_distributeAxis.Selected), mode);
            _distributeMode[i] = b;
            modes.AddChild(b);
        }
        arrange.AddChild(Line("distribute_mode", "edit.distribute.mode", modes));
        // Mirror: the axis (of the grid's frame) the plane stands square to, where the plane passes, and the button
        _mirrorAxis = new OptionButton { Name = "mirror_axis", AccessibilityName = _s.Get("edit.mirror") };
        foreach (var (axis, key) in new[] { (ArrangeAxis.X, "edit.align.x"), (ArrangeAxis.Y, "edit.align.y"), (ArrangeAxis.Z, "edit.align.z") })
            _mirrorAxis.AddItem(_s.Get(key), (int)axis);
        arrange.AddChild(Line("mirror_axis", "edit.mirror", _mirrorAxis));
        _mirrorPlane = new OptionButton { Name = "mirror_plane", AccessibilityName = _s.Get("edit.mirror.plane") };
        _mirrorPlane.AddItem(_s.Get("edit.mirror.plane.centre"), (int)MirrorPlane.SelectionCentre);
        _mirrorPlane.AddItem(_s.Get("edit.mirror.plane.pivot"), (int)MirrorPlane.Pivot);
        arrange.AddChild(Line("mirror_plane", "edit.mirror.plane", _mirrorPlane));
        _mirror = new Button { Name = "mirror", Text = _s.Get("edit.mirror.button"), TooltipText = _s.Get("edit.mirror.tip"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _mirror.AccessibilityName = _mirror.Text;
        _mirror.Pressed += () => _edit()?.Mirror((ArrangeAxis)_mirrorAxis.GetItemId(_mirrorAxis.Selected), (MirrorPlane)_mirrorPlane.GetItemId(_mirrorPlane.Selected));
        arrange.AddChild(Line("mirror_button", "edit.mirror.apply", _mirror));
        // Mirror a copy: copy the linkset where it stands, then mirror the copy (the originals stay)
        _mirrorCopy = new Button { Name = "mirror_copy", Text = _s.Get("edit.mirror.copy"), TooltipText = _s.Get("edit.mirror.copy.tip"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _mirrorCopy.AccessibilityName = _mirrorCopy.Text;
        _mirrorCopy.Pressed += () => _edit()?.MirrorCopy((ArrangeAxis)_mirrorAxis.GetItemId(_mirrorAxis.Selected), (MirrorPlane)_mirrorPlane.GetItemId(_mirrorPlane.Selected));
        arrange.AddChild(Line("mirror_copy_button", "edit.mirror.copy.apply", _mirrorCopy));
        // the notice naming the parts Mirror could only place (a mesh keeps its own handedness); it closes with OK
        _mirrorNotice = new VBoxContainer { Name = "mirror_notice", Visible = false };
        _mirrorNoticeText = new Label { Name = "mirror_notice_text", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _mirrorNotice.AddChild(_mirrorNoticeText);
        _mirrorNoticeOk = new Button { Name = "mirror_notice_ok", Text = _s.Get("edit.mirror.notice.ok"), SizeFlagsHorizontal = SizeFlags.ShrinkEnd };
        _mirrorNoticeOk.AccessibilityName = _mirrorNoticeOk.Text;
        _mirrorNoticeOk.Pressed += () => _edit()?.CloseMirrorNotice();
        _mirrorNotice.AddChild(_mirrorNoticeOk);
        arrange.AddChild(_mirrorNotice);

        // the pivot the handles turn and stretch about (Firestorm's pivot settings: Actual Root, and an offset in percent or metres from
        // the box's minimum corner); the numbers are open to typing only while Custom is chosen
        _pivotMode = new OptionButton { Name = "pivot_mode", AccessibilityName = _s.Get("edit.pivot") };
        foreach (var (mode, key) in new[] { (PivotMode.Centre, "edit.pivot.centre"), (PivotMode.Root, "edit.pivot.root"), (PivotMode.Custom, "edit.pivot.custom") })
            _pivotMode.AddItem(_s.Get(key), (int)mode);
        _pivotMode.ItemSelected += i =>
        {
            if (_filling || _edit() is not { } e)
                return;
            var mode = (PivotMode)_pivotMode.GetItemId((int)i);
            if (mode == PivotMode.Custom)
                e.SetCustomPivot(PivotNumbers(), PivotUnitNow());
            else
                e.SetPivot(mode);
        };
        arrange.AddChild(Line("pivot", "edit.pivot", _pivotMode));
        Triple(arrange, "pivot_offset", "edit.pivot.custom", _pivotOffset, -1000, 1000, 0.1, v => _edit()?.SetCustomPivot(v, PivotUnitNow()));
        _pivotUnit = new OptionButton { Name = "pivot_unit", AccessibilityName = _s.Get("edit.pivot.unit") };
        _pivotUnit.AddItem(_s.Get("edit.pivot.percent"), (int)PivotUnit.Percent);
        _pivotUnit.AddItem(_s.Get("edit.pivot.metres"), (int)PivotUnit.Metres);
        _pivotUnit.ItemSelected += _ => { if (!_filling) _edit()?.SetCustomPivot(PivotNumbers(), PivotUnitNow()); };
        arrange.AddChild(Line("pivot_unit", "edit.pivot.unit", _pivotUnit));

        // ---------------- Look (the official Texture tab) ----------------
        _textureTab = new EditTextureTab(strings, edit, inventory ?? (() => null), Body(BuildTab.Texture), this);

        // ---------------- General ----------------
        var general = Body(BuildTab.General);
        _name = Field(general, "name", "edit.name", t => _edit()?.SetName(t));
        _name.MaxLength = Viewer.Core.Actions.EditText.MaxName;
        _desc = Field(general, "description", "edit.description", t => _edit()?.SetDescription(t));
        _desc.MaxLength = Viewer.Core.Actions.EditText.MaxDescription;
        _creator = Info(general, "creator", "edit.creator");
        _owner = Info(general, "owner", "edit.owner");
        const uint copy = 1u << 15, modify = 1u << 14, transfer = 1u << 13, move = 1u << 19;
        _shareGroup = Tick(general, "share_group", "edit.share_group", on => _edit()?.SetPermission(0x04, modify | move | copy, on));
        var clickRow = new HBoxContainer { Name = "click_row" };
        clickRow.AddChild(LabelCell("click_action_label", strings.Get("edit.click_action")));
        _clickAction = new OptionButton { Name = "click_action", TooltipText = strings.Get("edit.click_action.tip"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _clickAction.AccessibilityName = strings.Get("edit.click_action");
        foreach (var choice in Viewer.Core.Interaction.ClickChoices.All)
            _clickAction.AddItem(strings.Get("edit.click." + choice.ToString().ToLowerInvariant()), (int)choice);
        _clickAction.ItemSelected += i => ClickChosen((Viewer.Core.Interaction.ClickChoice)_clickAction.GetItemId((int)i));
        clickRow.AddChild(_clickAction);
        general.AddChild(clickRow);
        var saleRow = new HBoxContainer { Name = "sale_row" };
        saleRow.AddThemeConstantOverride("h_separation", 8);   // the price unit and the price box do not touch
        // "For sale": its label in the label column, the tick box (no text of its own) beside it, then the price; the sale type has its own
        // labelled row below, so no line of controls stands without a label
        var saleLabel = LabelCell("for_sale_label", strings.Get("edit.for_sale"));
        saleRow.AddChild(saleLabel);
        _forSale = Tick(saleRow, "for_sale", "edit.for_sale", _ => SendSale(true), showText: false);
        saleLabel.MouseFilter = MouseFilterEnum.Stop;
        saleLabel.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && !_forSale.Disabled) _forSale.ButtonPressed = !_forSale.ButtonPressed; };
        _priceLabel = new Label { Name = "sale_price_unit", Text = strings.Get("edit.sale_price") };
        saleRow.AddChild(_priceLabel);
        _price = new SpinBox { Name = "sale_price", MinValue = 0, MaxValue = 999999999, Step = 1, Rounded = true, AllowGreater = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _price.GetLineEdit().AddThemeConstantOverride("minimum_character_width", 3);
        _price.AccessibilityName = strings.Get("edit.sale_price");
        _price.ValueChanged += _ => { if (!_filling && _forSale.ButtonPressed) SendSale(false); };
        saleRow.AddChild(_price);
        _saleType = new OptionButton { Name = "sale_type" };
        _saleType.AccessibilityName = strings.Get("edit.sale_type");
        foreach (var (type, key) in new[] { (Viewer.Core.Building.SaleKind.Copy, "copy"), (Viewer.Core.Building.SaleKind.Contents, "contents"), (Viewer.Core.Building.SaleKind.Original, "original") })
            _saleType.AddItem(strings.Get("edit.sale_type." + key), (int)type);
        _saleType.ItemSelected += _ => { if (!_filling) SendSale(false); };
        general.AddChild(saleRow);
        general.AddChild(Line("sale_type", "edit.sale_type", _saleType));
        var anyRow = new HFlowContainer { Name = "anyone_row" };
        _anyMove = Tick(anyRow, "anyone_move", "edit.anyone_move", on => _edit()?.SetPermission(0x08, move, on));
        _anyCopy = Tick(anyRow, "anyone_copy", "edit.anyone_copy", on => _edit()?.SetPermission(0x08, copy, on));
        general.AddChild(anyRow);
        // the label stands in the label column like its neighbours; the three ticks wrap as whole controls
        var nextRow = new HFlowContainer { Name = "next_row" };
        nextRow.AddChild(LabelCell("next_owner", strings.Get("edit.next_owner")));
        _nextModify = Tick(nextRow, "next_modify", "edit.perm.modify", on => _edit()?.SetPermission(0x10, modify, on));
        _nextCopy = Tick(nextRow, "next_copy", "edit.perm.copy", on => _edit()?.SetPermission(0x10, copy, on));
        _nextTransfer = Tick(nextRow, "next_transfer", "edit.perm.transfer", on => _edit()?.SetPermission(0x10, transfer, on));
        general.AddChild(nextRow);
        // Select Only My Objects, the official Build > Options item (SelectOwnedOnly), as a tick here too
        _ownedOnly = Tick(general, "owned_only", "edit.owned_only", on => { if (_edit() is { } e) e.SelectOwnedOnly = on; });

        // ---------------- Features and Content ----------------
        _featuresTab = new EditFeaturesTab(strings, edit, inventory ?? (() => null), Body(BuildTab.Features), this);
        _contentTab = new EditContentTab(strings, edit, inventory ?? (() => null), Body(BuildTab.Content), agent, names);

        ShowPage(_memory.Tab);
    }

    /// <summary>A tool button was pressed.</summary>
    public event Action<BuildTool>? ToolChosen;

    private Button Segment(string name, string key, bool tip = true)
    {
        var b = new Button { Name = name, Text = _s.Get(key), TooltipText = _s.Get(tip ? key + ".tip" : key), ToggleMode = true, SizeFlagsHorizontal = SizeFlags.ExpandFill, ThemeTypeVariation = ReverieStyle.Segment };
        b.AccessibilityName = b.Text;
        return b;
    }

    private static Label Trimmed(string name, string style) => new()
    {
        Name = name, ThemeTypeVariation = style, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, SizeFlagsHorizontal = SizeFlags.ExpandFill,
    };

    private VBoxContainer Body(BuildTab t) => _tabs[t].Body;

    private void ShowPage(BuildTab tab)
    {
        ShownTab = tab;
        foreach (var (id, p) in _tabs)
        {
            p.Page.Visible = id == tab;
            p.Button.SetPressedNoSignal(id == tab);
            p.Button.ThemeTypeVariation = id == tab ? ReverieStyle.NarrowSegmentSelected : ReverieStyle.NarrowSegment;
        }
    }

    /// <summary>The tab shown.</summary>
    public BuildTab ShownTab { get; private set; }

    /// <summary>Shows a tab as its button does (the choice is kept, except while a search shows).</summary>
    public void ShowTab(BuildTab tab)
    {
        ShowPage(tab);
        if (_search.Text.Trim().Length == 0)
            _memory.Tab = tab;
        Refresh();
    }

    /// <summary>The settings search's text (for the automation and the render cases).</summary>
    public string SearchText
    {
        get => _search.Text;
        set
        {
            _search.Text = value;
            ApplySearch(value);
        }
    }

    /// <summary>Filters every tab to the rows the search finds, shows a tab (and a group of the Texture tab) that holds one (for this
    /// search only: the kept tab does not change), and lights the tools it found. An empty search shows everything again as it was.</summary>
    private void ApplySearch(string query)
    {
        foreach (var c in _hiddenBySearch)
            if (IsInstanceValid(c)) c.Visible = true;
        _hiddenBySearch.Clear();
        var toolButtons = _tools.Select(kv => (Id: "tool_" + kv.Key.ToString().ToLowerInvariant(), Button: (BaseButton)kv.Value))
            .Concat(_manips.Select(kv => (Id: "manip_" + kv.Key.ToString().ToLowerInvariant(), Button: (BaseButton)kv.Value)))
            .Concat(new (string Id, BaseButton Button)[] { ("manip_face", _faceMode), ("undo", _undo), ("redo", _redo), ("stretch_both", _both), ("stretch_textures", _stretchTex),
                ("snap", _snap), ("snap_objects", _snapObjects), ("linked", _linked), ("link_row", Link), ("link_row", Unlink) })
            .ToList();
        foreach (var b in toolButtons.Select(t => t.Button).Concat(_tabs.Values.Select(p => (BaseButton)p.Button)))
            b.Modulate = b.Modulate with { A = 1f };
        var hits = BuildLayout.Search(query, _s);
        if (query.Trim().Length == 0)
        {
            _searchStatus.Text = string.Empty;
            ShowPage(_memory.Tab);
            Refresh();
            return;
        }
        var found = hits.Select(h => h.Id).ToHashSet();
        var tabs = BuildLayout.TabsOf(hits);
        foreach (var row in BuildLayout.Rows.Where(r => r.Tab is not null && !found.Contains(r.Id)))
            foreach (var n in NodesOf(row.Id, _tabs[row.Tab!.Value].Body))
                HideIf(n, true);
        if (tabs.Count > 0)
        {
            if (!tabs.Contains(ShownTab))
                ShowPage(tabs[0]);
            foreach (var (id, p) in _tabs)
                p.Button.Modulate = p.Button.Modulate with { A = tabs.Contains(id) ? 1f : 0.45f };
            var modes = hits.Where(h => h.Tab == BuildTab.Texture).Select(h => BuildLayout.TextureModeOf(h.Id)).OfType<TextureMode>().ToList();
            if (modes.Count > 0 && !modes.Contains(_textureTab.Mode))
                _textureTab.ShowMode(modes[0]);
        }
        // the tools a search found are lit, the others dimmed while it shows
        bool toolHit = hits.Any(h => h.Tab is null);
        foreach (var (id, b) in toolButtons)
            b.Modulate = b.Modulate with { A = toolHit && !found.Contains(id) ? 0.45f : 1f };
        _searchStatus.Text = BuildLayout.SearchLine(query, hits, _s);   // what the search found, or that it found nothing
    }

    private void HideIf(Control c, bool hide)
    {
        if (!hide || !c.Visible) return;
        c.Visible = false;
        _hiddenBySearch.Add(c);
    }

    /// <summary>The controls that make up a row: the control itself (or its row holder) and its label.</summary>
    private static IEnumerable<Control> NodesOf(string id, Node body)
    {
        foreach (var name in new[] { id, id + "_label" })
            if (body.FindChild(name, true, false) is Control c)
            {
                yield return c;
                // a label and its control share a line (a holder named "<row>_line"): the line goes with them, so no empty gap stays
                if (c.GetParent() is Control { } holder && holder.Name.ToString().EndsWith("_line", StringComparison.Ordinal))
                    yield return holder;
            }
        if (id.EndsWith("_row", StringComparison.Ordinal) && body.FindChild(id[..^4] + "_label", true, false) is Control l && l.GetParent()?.Name != id)
            yield return l;
    }

    /// <summary>Whether the search's row is shown now.</summary>
    public bool SearchFinds(string id) => NodesOf(id, this).Any(c => c.IsVisibleInTree());

    /// <summary>The rows a search shows now, by control name (for the automation and the render cases).</summary>
    public IReadOnlyList<string> SearchShown() => BuildLayout.Search(_search.Text, _s).Select(r => r.Id).ToArray();

    /// <summary>A notice in the window's status line (a refusal from a menu entry, or a warning about a choice).</summary>
    public void Say(string key)
    {
        LastRefusal = key;
        _status.Text = _s.Get(key);
        _status.VisibleRatio = 1;
    }

    private void SendSale(bool fromBox)
    {
        if (_edit() is not { } e || _filling)
            return;
        var type = (Viewer.Core.Building.SaleKind)_saleType.GetItemId(Math.Max(0, _saleType.Selected));
        e.SetSale(_forSale.ButtonPressed, type, (int)_price.Value);
        Refresh();
    }

    private void ClickChosen(Viewer.Core.Interaction.ClickChoice choice)
    {
        if (_edit() is not { } e || _filling)
            return;
        var (_, notice) = e.SetClickChoice(choice);
        if (notice is not null)
            Say(notice);
        Refresh();
    }

    private void DoLink()
    {
        LastRefusal = _edit()?.Link();
        if (LastRefusal is { } why)
        {
            _status.Text = _s.Get("edit." + why);
            _status.VisibleRatio = 1;
        }
    }

    /// <summary>A tick box named by the string table; <paramref name="showText"/> false leaves the box without text of its own when a label in the
    /// label column names it (the accessible name stays).</summary>
    private CheckBox Tick(Container parent, string name, string key, Action<bool> changed, bool showText = true)
    {
        var c = new CheckBox { Name = name, Text = showText ? _s.Get(key) : string.Empty };
        c.AccessibilityName = _s.Get(key);
        c.Toggled += on => { if (!_filling) changed(on); };
        parent.AddChild(c);
        return c;
    }

    private LineEdit Field(Container parent, string name, string key, Action<string> commit)
    {
        var e = new LineEdit { Name = name };
        e.AccessibilityName = _s.Get(key);
        e.TextSubmitted += t => commit(t);
        e.FocusExited += () => { if (!_filling) commit(e.Text); };
        parent.AddChild(Line(name, key, e));
        return e;
    }

    private Label Info(Container parent, string name, string key)
    {
        var row = new HBoxContainer { Name = name + "_row" };
        row.AddChild(LabelCell(name + "_label", _s.Get(key)));
        var v = new Label { Name = name, VerticalAlignment = VerticalAlignment.Center, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        v.AccessibilityName = _s.Get(key);
        row.AddChild(v);
        parent.AddChild(row);
        return v;
    }

    private static SpinBox Spin(string name, string accessible, double min, double max, double step)
    {
        var s = new SpinBox
        {
            Name = name, MinValue = min, MaxValue = max, Step = step, AllowGreater = false, AllowLesser = false, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AccessibilityName = accessible,
        };
        s.GetLineEdit().AddThemeConstantOverride("minimum_character_width", 2);
        return s;
    }

    private void Triple(Container parent, string name, string key, SpinBox[] boxes, double min, double max, double step, Action<System.Numerics.Vector3> commit)
    {
        // a row of three values keeps its label on its own line with the three boxes on one line below it, equal in width and never wrapping
        // (the official viewer's grouping; UI-STANDARD U1, exception for X Y Z rows)
        var line = new VBoxContainer { Name = name + "_line" };
        line.AddChild(LabelCell(name + "_label", _s.Get(key)));
        var row = new HBoxContainer { Name = name, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        Axes(row, name, key, boxes, min, max, step, commit);
        line.AddChild(row);
        parent.AddChild(line);
    }

    private Button ClipButton(string name, string textKey, string nameKey, ObjectClip what, bool paste)
    {
        var b = new Button { Name = name, Text = _s.Get(textKey), TooltipText = _s.Get(nameKey), AccessibilityName = _s.Get(nameKey) };
        if (paste)
        {
            b.Pressed += () => _edit()?.Paste(what);
            _pasteButtons[what] = b;
        }
        else
            b.Pressed += () => { if (_edit()?.Copy(what) is { } text) DisplayServer.ClipboardSet(text); Refresh(); };
        return b;
    }

    /// <summary>X, Y and Z stacked under their name, with Copy and Paste beside the name (the official Object tab's left column).</summary>
    private void Column(Container parent, string name, string key, SpinBox[] boxes, double min, double max, double step, ObjectClip what, Action<System.Numerics.Vector3> commit)
    {
        var line = new VBoxContainer { Name = name + "_line" };
        line.AddThemeConstantOverride("separation", 1);
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 2);
        head.AddChild(new Label { Name = name + "_label", Text = _s.Get("edit.short." + name), ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = _s.Get(key), MouseFilter = MouseFilterEnum.Stop });
        foreach (var button in new[] { ClipButton("copy_" + name, "edit.short.copy", "edit.copy_" + name, what, paste: false), ClipButton("paste_" + name, "edit.short.paste", "edit.paste_" + name, what, paste: true) })
        {
            button.ThemeTypeVariation = ReverieStyle.NarrowButton;
            head.AddChild(button);
        }
        line.AddChild(head);
        var column = new VBoxContainer { Name = name };
        column.AddThemeConstantOverride("separation", 1);
        Axes(column, name, key, boxes, min, max, step, commit);
        line.AddChild(column);
        parent.AddChild(line);
    }

    private void Axes(Container into, string name, string key, SpinBox[] boxes, double min, double max, double step, Action<System.Numerics.Vector3> commit)
    {
        string[] axes = ["edit.x", "edit.y", "edit.z"];
        for (int i = 0; i < 3; i++)
        {
            var axis = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            axis.AddChild(new Label { Text = _s.Get(axes[i]), VerticalAlignment = VerticalAlignment.Center, CustomMinimumSize = new Vector2(12, 0) });   // one letter width, so the boxes are equal
            boxes[i] = Spin($"{name}_{"xyz"[i]}", _s.Get(key) + " " + _s.Get(axes[i]), min, max, step);
            boxes[i].ValueChanged += _ => { if (!_filling) commit(new System.Numerics.Vector3((float)boxes[0].Value, (float)boxes[1].Value, (float)boxes[2].Value)); };
            axis.AddChild(boxes[i]);
            into.AddChild(axis);
        }
    }

    private void ShapeRow(Container parent, string name, string key, double min, double max, double step, bool pair)
    {
        var holder = new HBoxContainer { Name = name };
        var label = LabelCell(name + "_label", _s.Get(key));
        label.CustomMinimumSize = new Vector2(ShapeLabelColumn, 0);
        if (label is Label text)
            text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        holder.AddChild(label);
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var a = Spin(name + "_a", _s.Get(key), min, max, step);
        a.ValueChanged += _ => SendShape();
        row.AddChild(a);
        SpinBox? b = null;
        if (pair)
        {
            b = Spin(name + "_b", _s.Get(key) + " 2", min, max, step);
            b.ValueChanged += _ => SendShape();
            row.AddChild(b);
        }
        holder.AddChild(row);
        parent.AddChild(holder);
        _shape[name] = (holder, a, b);
    }

    private void SendFlags()
    {
        if (!_filling)
            _edit()?.SetFlags(_physical.ButtonPressed, _temporary.ButtonPressed, _phantom.ButtonPressed);
    }

    /// <summary>The shape the Shape section's fields describe, on top of the selected prim's own.</summary>
    public PrimShape? ShapeFromFields()
    {
        if (_edit()?.Object() is not { Shape: { } current })
            return null;
        var kind = ShapeRules.KindOf(current);
        bool round = kind is PrimKind.Sphere or PrimKind.Torus or PrimKind.Tube or PrimKind.Ring;
        double V(string n) => _shape[n].A.Value;
        double W(string n) => _shape[n].B!.Value;
        double range = ShapeRules.TwistDegreesRange(current);
        var s = current with
        {
            ProfileHollow = V("hollow") / 100.0,
            ProfileHole = _hole.GetSelectedId() is var h and >= 0 ? h : current.ProfileHole,
            PathTwistBegin = V("twist") / range,
            PathTwist = W("twist") / range,
            PathShearX = V("top_shear"),
            PathShearY = W("top_shear"),
        };
        if (round)
        {
            s = s with { PathBegin = V("path_cut"), PathEnd = W("path_cut") };
            s = kind == PrimKind.Sphere
                ? s with { ProfileBegin = V("dimple"), ProfileEnd = W("dimple") }
                : s with
                {
                    ProfileBegin = V("profile_cut"), ProfileEnd = W("profile_cut"), PathScaleX = V("hole_size"), PathScaleY = W("hole_size"),
                    PathTaperX = V("taper"), PathTaperY = W("taper"), PathRadiusOffset = V("radius"), PathRevolutions = V("revolutions"), PathSkew = V("skew"),
                };
        }
        else
        {
            // a straight path: the cut is the profile's, the slice the path's, and taper is the top's size (scale = 1 - taper)
            s = s with
            {
                ProfileBegin = V("path_cut"), ProfileEnd = W("path_cut"), PathBegin = V("slice"), PathEnd = W("slice"),
                PathScaleX = 1 - V("taper"), PathScaleY = 1 - W("taper"),
            };
        }
        return s;
    }

    private void SendShape()
    {
        if (!_filling && ShapeFromFields() is { } s)
            _edit()?.SetShape(s);
    }

    public override void _Ready()
    {
        foreach (var box in FindChildren("*", "SpinBox", true, false).OfType<SpinBox>())
        {
            var typed = box.GetLineEdit();
            typed.TextSubmitted += _ => HandBackKeyboard(typed);
            box.ValueChanged += _ => { if (!_filling) HandBackKeyboard(typed); };
        }
        _name.TextSubmitted += _ => HandBackKeyboard(_name);
        _desc.TextSubmitted += _ => HandBackKeyboard(_desc);
    }

    /// <summary>A committed value lets go of the keyboard, so Ctrl+Z goes to the object again and not to the box's own text.
    /// Deferred: the box takes the value first.</summary>
    private static void HandBackKeyboard(LineEdit box) => EngineCalls.Post(() =>
    {
        if (IsInstanceValid(box) && box.HasFocus())
            box.ReleaseFocus();
    });

    public override void _Process(double delta)
    {
        // the hint follows a held Ctrl or Ctrl+Shift at once, as the tool's mode does; two key reads, only while the window shows
        if (!IsVisibleInTree())
            return;
        _textureTab.PollMedia();
        bool ctrl = Input.IsKeyPressed(Key.Ctrl), shift = Input.IsKeyPressed(Key.Shift);
        if (ctrl != _ctrlHeld || shift != _shiftHeld)
        {
            (_ctrlHeld, _shiftHeld) = (ctrl, shift);
            ShowHint();
        }
    }

    private void ShowHint()
    {
        var e = _edit();
        _hint.Text = e is not null
            ? BuildLayout.Hint(e.Tool, e.Manip, e.SelectFaces, _ctrlHeld, _shiftHeld, _s)
            : BuildLayout.Hint(BuildTool.Edit, ManipMode.Move, false, _ctrlHeld, _shiftHeld, _s);
        _hint.TooltipText = _hint.Text;
    }

    // the object's flags as the grid sends them (the official FLAGS_PHANTOM and FLAGS_TEMPORARY_ON_REZ)
    private const uint Phantom = 1u << 10, TemporaryOnRez = 1u << 29;

    /// <summary>Shows the controller's state; a field being typed in keeps its text.</summary>
    public void Refresh()
    {
        var e = _edit();
        // the price's unit is the grid's currency symbol, which is only known once the person is on a grid (empty on a grid with no money)
        _priceLabel.Text = _s.Get("edit.sale_price");
        _price.AccessibilityName = _priceLabel.Text.Length > 0 ? _priceLabel.Text : _s.Get("edit.sale_price.name");
        _filling = true;
        try
        {
            foreach (var (tool, b) in _tools)
                b.SetPressedNoSignal(e is { BuildMode: true } && e.Tool == tool);
            foreach (var (tool, b) in _tools)
                b.ThemeTypeVariation = b.ButtonPressed ? ReverieStyle.NarrowSegmentSelected : ReverieStyle.NarrowSegment;
            foreach (var (mode, b) in _manips)
            {
                b.SetPressedNoSignal(!(e?.SelectFaces ?? false) && (e?.Manip ?? ManipMode.Move) == mode);
                b.ThemeTypeVariation = b.ButtonPressed ? ReverieStyle.NarrowSegmentSelected : ReverieStyle.NarrowSegment;
            }
            _faceMode.SetPressedNoSignal(e?.SelectFaces ?? false);
            _faceMode.ThemeTypeVariation = _faceMode.ButtonPressed ? ReverieStyle.SegmentSelected : ReverieStyle.Segment;
            _undo.Disabled = !(e?.CanUndo ?? false);
            _redo.Disabled = !(e?.CanRedo ?? false);
            foreach (var (what, b) in _pasteButtons)
                b.Disabled = !(e?.CanPaste(what) ?? false);
            _manipTrack.Visible = e is null || e is { Tool: BuildTool.Edit or BuildTool.Move };
            _createRow.Visible = e is { BuildMode: true, Tool: BuildTool.Create };
            _card.Visible = !_createRow.Visible;   // Create has no selection to describe
            _editOptions.Visible = _linkRow.Visible = !_createRow.Visible;   // nor anything to stretch or link
            _keepTool.SetPressedNoSignal(e?.KeepToolSelected ?? false);
            // with Copy selection on no shape button shows chosen, as in the official window
            foreach (var (shape, b) in _shapeButtons)
            {
                b.SetPressedNoSignal(e is { CopySelection: false } && e.ShapeChoice == shape);
                b.ThemeTypeVariation = b.ButtonPressed ? ReverieStyle.NarrowSegmentSelected : ReverieStyle.NarrowSegment;
            }
            _copySelection.SetPressedNoSignal(e?.CopySelection ?? false);
            _copyCenters.SetPressedNoSignal(e?.CopyCenters ?? true);
            _copyRotates.SetPressedNoSignal(e?.CopyRotates ?? false);
            _copyCenters.Disabled = _copyRotates.Disabled = !(e?.CopySelection ?? false);
            _linked.SetPressedNoSignal(e?.EditLinked ?? false);
            _snap.SetPressedNoSignal(e?.SnapEnabled ?? true);
            _snapObjects.SetPressedNoSignal(e?.SnapToObjects ?? false);
            var pivotChoice = e?.PivotChoice ?? PivotMode.Centre;
            _pivotMode.Selected = _pivotMode.GetItemIndex((int)pivotChoice);
            _pivotUnit.Selected = _pivotUnit.GetItemIndex((int)(e?.PivotUnitChoice ?? PivotUnit.Percent));
            SetVec(_pivotOffset, e?.PivotOffset ?? System.Numerics.Vector3.Zero, pivotChoice != PivotMode.Custom);
            _pivotUnit.Disabled = pivotChoice != PivotMode.Custom;
            var arrangeStatus = e?.ArrangeStatus ?? ArrangeRefusal.TooFew;
            string arrangeWhy = arrangeStatus switch
            {
                ArrangeRefusal.Attachment => _s.Get("edit.align.no.attachment"),
                ArrangeRefusal.NoMove => _s.Get("edit.align.no.move"),
                ArrangeRefusal.TooFew => _s.Get("edit.align.no.few"),
                _ => _s.Get("edit.align.tip"),
            };
            foreach (var edgeButton in _alignEdge)
            {
                edgeButton.Disabled = arrangeStatus != ArrangeRefusal.None;
                edgeButton.TooltipText = arrangeWhy;
            }
            var distributeStatus = e?.DistributeStatus ?? ArrangeRefusal.TooFew;
            string distributeWhy = distributeStatus switch
            {
                ArrangeRefusal.Attachment => _s.Get("edit.distribute.no.attachment"),
                ArrangeRefusal.NoMove => _s.Get("edit.align.no.move"),
                ArrangeRefusal.TooFew => _s.Get("edit.distribute.no.few"),
                _ => null,
            };
            foreach (var modeButton in _distributeMode)
            {
                modeButton.Disabled = distributeStatus != ArrangeRefusal.None;
                modeButton.TooltipText = distributeWhy ?? _s.Get("edit.distribute.tip_" + (modeButton == _distributeMode[0] ? "centres" : "gaps"));
            }
            var mirrorStatus = e?.MirrorStatus ?? ArrangeRefusal.TooFew;
            _mirror.Disabled = mirrorStatus != ArrangeRefusal.None;
            _mirror.TooltipText = _s.Get(e?.MirrorRefusalKey ?? (e is null ? "edit.mirror.no.few" : "edit.mirror.tip"));
            _mirrorCopy.Disabled = e is null || !e.CanMirrorCopy;
            _mirrorCopy.TooltipText = _s.Get(e is { CanMirrorCopy: true } ? "edit.mirror.copy.tip" : e?.MirrorRefusalKey ?? "edit.mirror.no.copy");
            var notice = e?.MirrorNotice ?? [];
            _mirrorNotice.Visible = notice.Count > 0;
            _mirrorNoticeText.Text = notice.Count > 0 ? _s.Get("edit.mirror.notice", string.Join(", ", notice)) : "";
            _both.SetPressedNoSignal(e?.StretchBothSides ?? false);
            _stretchTex.SetPressedNoSignal(e?.StretchTextures ?? true);
            _ownedOnly.SetPressedNoSignal(e?.SelectOwnedOnly ?? false);
            var (linksets, parts) = e?.SelectionCounts() ?? (0, 0);
            _counts.Text = BuildLayout.SelectionCountLine(linksets, parts, _s);
            _counts.AccessibilityName = _counts.Text;
            var o = e?.Object();
            var access = o is null || e is null ? new EditAccess(false, false, false, false) : e.Access(o.Id.LocalId);
            int count = e?.Selection.Count ?? 0;
            DisabledTip.Set(Link, count < 2, _s.Get("disabled.edit.link"));
            DisabledTip.Set(Unlink, count == 0, _s.Get("disabled.edit.unlink"));
            if (LastRefusal is null)
                _status.Text = o is null ? _s.Get("edit.none") : access.ReadOnly ? _s.Get("edit.read_only") : count > 1 ? string.Format(CultureInfo.InvariantCulture, _s.Get("edit.selected"), count) : "";
            // "nothing selected" and the count stand on the selection line already; the line itself keeps its room
            _status.VisibleRatio = LastRefusal is not null || access.ReadOnly && o is not null ? 1 : 0;
            var props = o is null || e is null ? null : e.PropertiesOf(o.Id.LocalId);
            SetText(_name, props?.Name ?? "");
            SetText(_desc, props?.Description ?? "");
            _name.Editable = _desc.Editable = access.CanReshape;
            // people by name through the session's name cache, never by id (llpanelpermissions.cpp shows names)
            _creator.Text = props is null ? "" : BuildNames.Person(_names, props.CreatorId, _s);
            _owner.Text = props is null ? "" : BuildNames.Owner(_names, props.OwnerId, props.GroupId, false, _s);
            var sale = e?.SaleState();
            _forSale.SetPressedNoSignal(sale?.ForSale ?? false);
            _forSale.Disabled = !(sale?.BoxEnabled ?? false);
            _price.Editable = sale?.PriceEnabled ?? false;
            if (!_price.GetLineEdit().HasFocus() && sale is not null)
                _price.SetValueNoSignal(sale.Price);
            _saleType.Disabled = !(sale?.TypeEnabled ?? false);
            if (sale is not null)
                _saleType.Select(_saleType.GetItemIndex((int)sale.Type));
            var shownClick = e?.ClickChoiceShown;
            _clickAction.Disabled = !(e?.ClickChoiceEnabled ?? false);
            if (shownClick is { } sc)
                _clickAction.Select(_clickAction.GetItemIndex((int)sc));
            _impact.Text = e?.LandImpactShown() is var (roots, impact)
                ? _s.Get("edit.card.land_impact", new Counted("count.objects", roots), impact.ToString(CultureInfo.InvariantCulture))
                : "";
            _impact.Visible = _impact.Text.Length > 0;
            const uint copy = 1u << 15, modify = 1u << 14, transfer = 1u << 13, move = 1u << 19;
            bool owned = access.Owned;
            foreach (var c in new[] { _shareGroup, _anyMove, _anyCopy, _nextModify, _nextCopy, _nextTransfer, _locked })
                c.Disabled = !owned;
            _anyMove.SetPressedNoSignal(props is not null && (props.EveryoneMask & move) != 0);
            _anyCopy.SetPressedNoSignal(props is not null && (props.EveryoneMask & copy) != 0);
            _nextModify.SetPressedNoSignal(props is not null && (props.NextOwnerMask & modify) != 0);
            _nextCopy.SetPressedNoSignal(props is not null && (props.NextOwnerMask & copy) != 0);
            _nextTransfer.SetPressedNoSignal(props is not null && (props.NextOwnerMask & transfer) != 0);
            _locked.SetPressedNoSignal(access.Locked);
            uint flags = o?.Interaction?.Flags ?? 0;
            _physical.SetPressedNoSignal((flags & Viewer.Core.Interaction.ObjectFlagBits.Physics) != 0);
            _temporary.SetPressedNoSignal((flags & Viewer.Core.Interaction.ObjectFlagBits.TemporaryOnRez) != 0);
            _phantom.SetPressedNoSignal((flags & Viewer.Core.Interaction.ObjectFlagBits.Phantom) != 0);
            _physical.Disabled = _temporary.Disabled = _phantom.Disabled = !access.CanReshape;
            if (o is not null)
            {
                SetVec(_pos, o.Position, !access.CanPlace);
                SetVec(_size, o.Scale, !access.CanReshape);
                SetVec(_rot, EditNumbers.ToEulerDegrees(o.Rotation), !access.CanPlace);
                if (o.Shape is { } shape)
                    FillShape(shape, !access.CanReshape);
            }

            // the selection card: the object's name, what is picked, the owner
            _cardName.Text = o is null ? _s.Get("edit.card.none") : props?.Name is { Length: > 0 } n ? n : _s.Get("edit.summary.unnamed");
            int faces = e?.SelectedFaces.Count ?? 0;
            _cardPicked.Text = o is null ? "" : e!.SelectFaces && faces > 0
                ? (faces == 1 ? _s.Get("edit.card.face_one") : _s.Get("edit.card.faces", faces))
                : (count == 1 ? _s.Get("edit.card.prim_one") : _s.Get("edit.card.prims", count));
            _cardOwner.Text = props is null ? "" : _s.Get("edit.card.owner", BuildNames.Owner(_names, props.OwnerId, props.GroupId, false, _s));
            _cardPicked.Visible = _cardPicked.Text.Length > 0;
            _card.TooltipText = string.Join("\n", new[] { _cardName.Text, _cardPicked.Text, _impact.Text, _cardOwner.Text, _counts.Text }.Where(t => t.Length > 0));
        }
        finally { _filling = false; }
        _textureTab.Refresh();
        _featuresTab.Refresh(ShownTab == BuildTab.Features && IsVisibleInTree());
        _contentTab.Refresh(IsVisibleInTree());   // read once for each selected object, whether its tab is shown or not
        ShowHint();
    }

    /// <summary>The middle of a control of the window on screen, by its name, for the live check's pointer; null when it is not shown.
    /// "tab:texture" (and the earlier "section:look") is that tab's button.</summary>
    public float[]? ControlPoint(string name)
    {
        if (TabOfName(name) is { } tab)
        {
            var button = _tabs[tab].Button;
            if (!button.IsVisibleInTree())
                return null;
            var c = button.GetGlobalRect().GetCenter();
            return [c.X, c.Y];
        }
        // "popup:<dropdown>:<item>": an item of a dropdown's open list
        if (name.StartsWith("popup:", StringComparison.Ordinal) && name.Split(':') is [_, var owner, var item] && int.TryParse(item, out int index)
            && FindChild(owner, true, false) is OptionButton ob && ob.GetPopup() is { Visible: true } popup && index >= 0 && index < popup.ItemCount)
        {
            float h = popup.Size.Y / (float)popup.ItemCount;
            return [popup.Position.X + popup.Size.X / 2f, popup.Position.Y + h * (index + 0.5f)];
        }
        if (FindChild(name, true, false) is Control ctl && ctl.IsVisibleInTree())
        {
            if (ctl is SpinBox sb)
                ctl = sb.GetLineEdit();
            var g = ctl.GetGlobalRect().GetCenter();
            // a control in a popup window (the inventory picker) is placed in that window: add where the window stands
            var win = ctl.GetWindow();
            if (win is not null && win != GetWindow())
                g += new Vector2(win.Position.X, win.Position.Y);
            return [g.X, g.Y];
        }
        return null;
    }

    private static BuildTab? TabOfName(string name) =>
        name.StartsWith("tab:", StringComparison.Ordinal) || name.StartsWith("section:", StringComparison.Ordinal)
            ? BuildLayout.TabNamed(name[(name.IndexOf(':') + 1)..]) : null;

    /// <summary>Brings a control into view as a person would: it shows the tab (and the Texture tab's group) that holds it and scrolls
    /// it into view. A tab's own button ("tab:texture") is always in view, and is left for the click to press.</summary>
    public void ScrollTo(string name)
    {
        if (TabOfName(name) is not null || FindChild(name, true, false) is not Control ctl)
            return;
        foreach (var (id, p) in _tabs)
            if (p.Body.IsAncestorOf(ctl))
            {
                if (ShownTab != id)
                    ShowTab(id);
                if (id == BuildTab.Texture && _textureTab.ModeHolding(ctl) is { } mode)
                    _textureTab.ShowMode(mode);
                p.Page.EnsureControlVisible(ctl);
            }
    }

    private static void SetText(LineEdit e, string t)
    {
        if (!e.HasFocus() && e.Text != t)
            e.Text = t;
    }

    private System.Numerics.Vector3 PivotNumbers() => new((float)_pivotOffset[0].Value, (float)_pivotOffset[1].Value, (float)_pivotOffset[2].Value);
    private PivotUnit PivotUnitNow() => (PivotUnit)_pivotUnit.GetItemId(_pivotUnit.Selected);

    private static void SetVec(SpinBox[] boxes, System.Numerics.Vector3 v, bool readOnly)
    {
        float[] parts = [v.X, v.Y, v.Z];
        for (int i = 0; i < 3; i++)
        {
            boxes[i].Editable = !readOnly;
            if (!boxes[i].GetLineEdit().HasFocus())
                boxes[i].SetValueNoSignal(parts[i]);
        }
    }

    private void FillShape(PrimShape s, bool readOnly)
    {
        var kind = ShapeRules.KindOf(s);
        _type.Select(_type.GetItemIndex((int)kind));
        _type.Disabled = readOnly || kind == PrimKind.Sculpt;
        _hole.Select(Math.Max(0, _hole.GetItemIndex(s.ProfileHole & 0xF0)));
        bool round = kind is PrimKind.Sphere or PrimKind.Torus or PrimKind.Tube or PrimKind.Ring;
        bool ringish = kind is PrimKind.Torus or PrimKind.Tube or PrimKind.Ring;
        double range = ShapeRules.TwistDegreesRange(s);
        void Set(string n, double a, double? b = null, bool shown = true)
        {
            var (row, sa, sb) = _shape[n];
            // a row the search hid stays hidden until the search is cleared
            if (!_hiddenBySearch.Contains(row))
                row.Visible = shown && kind != PrimKind.Sculpt;
            sa.Editable = !readOnly;
            sa.SetValueNoSignal(a);
            if (sb is not null && b is { } bv)
            {
                sb.Editable = !readOnly;
                sb.SetValueNoSignal(bv);
            }
        }
        Set("path_cut", round ? s.PathBegin : s.ProfileBegin, round ? s.PathEnd : s.ProfileEnd);
        Set("hollow", s.ProfileHollow * 100);
        Set("twist", s.PathTwistBegin * range, s.PathTwist * range);
        Set("taper", ringish ? s.PathTaperX : 1 - s.PathScaleX, ringish ? s.PathTaperY : 1 - s.PathScaleY, kind != PrimKind.Sphere);
        Set("top_shear", s.PathShearX, s.PathShearY, kind != PrimKind.Sphere);
        Set("slice", s.PathBegin, s.PathEnd, !round);
        Set("dimple", s.ProfileBegin, s.ProfileEnd, kind == PrimKind.Sphere);
        Set("profile_cut", s.ProfileBegin, s.ProfileEnd, ringish);
        Set("hole_size", s.PathScaleX, s.PathScaleY, ringish);
        Set("radius", s.PathRadiusOffset, null, ringish);
        Set("revolutions", s.PathRevolutions, null, ringish);
        Set("skew", s.PathSkew, null, ringish);
    }

    /// <summary>The window's texts for the automation: the status line, the shown tab, the hint, the search's hits, and which shape
    /// rows show.</summary>
    public object Texts() => new
    {
        status = _status.Text,
        hint = _hint.Text,
        card = new[] { _cardName.Text, _cardPicked.Text, _cardOwner.Text },
        tab = BuildLayout.NameOf(ShownTab),
        search = _search.Text,
        search_hits = SearchShown(),
        tabs = Enum.GetValues<BuildTab>().Select(t => _s.Get(BuildLayout.TitleKey(t))).ToArray(),
        shape_rows = _shape.Where(kv => kv.Value.Row.Visible).Select(kv => kv.Key).ToArray(),
        type = _type.Selected >= 0 ? _type.GetItemText(_type.Selected) : null,
        texture = _textureTab.Texts(),
        features = _featuresTab.Texts(),
        contents = _contentTab.Names,
    };
}
