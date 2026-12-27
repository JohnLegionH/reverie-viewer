// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Building;
using Viewer.Core.Inventory;
using Viewer.Core.Media;
using Viewer.Core.World;
using Viewer.Shell;
using Viewer.Shell.Build;

namespace Viewer.Godot;

/// <summary>
/// The Build window's Texture tab, laid out after the official panel_tools_texture.xml (read as behaviour): the texture (chosen from
/// inventory or the Library), Color, Transparency %, Glow, Full Bright, Mapping, the scales, Repeats per meter, Rotation degrees, the
/// offsets, Align planar faces, Copy and Paste, and the PBR material with its own scale, offset and rotation. Every change goes to the
/// edit controller, which sends it for the selected faces. Standard controls styled through the Theme alone. Main thread only.
/// </summary>
public sealed class EditTextureTab
{
    private readonly StringTable _s;
    private readonly Func<EditController?> _edit;
    private readonly Func<InventoryModel?> _inventory;
    private readonly Control _owner;
    private readonly Label _texture, _material;
    private readonly ColourButton _colour;
    private readonly SpinBox _transparency, _glow, _scaleU, _scaleV, _perMetre, _rotation, _offsetU, _offsetV;
    private readonly SpinBox _pbrScaleU, _pbrScaleV, _pbrOffsetU, _pbrOffsetV, _pbrRotation;
    private readonly CheckBox _fullbright;
    private readonly OptionButton _mapping, _shininess, _bumpiness;
    private readonly AssetSwatch _textureSwatch, _materialSwatch;
    private readonly Button _paste;
    private FacePickerWindows? _pickers;
    private readonly Label _refusal;
    private readonly Label _mediaName;
    private Label _mediaNote = null!;
    private bool _removeWaiting;
    private readonly Button _mediaAdd, _mediaEdit, _mediaRemove;
    private MediaSettingsWindow? _mediaWindow;
    private ShellRoot? _mediaShell;
    private bool _filling;

    /// <summary>Where the tab posts a question it must ask (removing media, media on several faces). Set by the host.</summary>
    public Action<Viewer.Shell.Notifications.Notification>? Ask { get; set; }

    public EditTextureTab(StringTable strings, Func<EditController?> edit, Func<InventoryModel?> inventory, VBoxContainer page, Control owner)
    {
        _s = strings;
        _edit = edit;
        _inventory = inventory;
        _owner = owner;

        // the face's colour as a swatch; a press opens the shared colour picker window (which stays open while the person clicks
        // elsewhere). Its changes go to the selected faces, and Cancel puts back each face's own colour (the official selectionRevertColors)
        _colour = new ColourButton { Name = "colour", TitleKey = "edit.picker.colour.title", TooltipText = strings.Get("colour.swatch.tip") };
        _colour.AccessibilityName = strings.Get("edit.tex.colour");
        _colour.Request = FaceColourRequest;
        var colourRow = new HBoxContainer { Name = "colour_row" };
        var colourLine = Line("colour", "edit.tex.colour", _colour);
        colourLine.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        colourRow.AddChild(colourLine);
        page.AddChild(colourRow);
        var seeThrough = new HBoxContainer { Name = "see_through_row" };
        page.AddChild(seeThrough);
        _transparency = Spin(seeThrough, "transparency", "edit.tex.transparency", 0, 100, 1, v => new FaceChange(Transparency: (float)v));
        _glow = Spin(seeThrough, "glow", "edit.tex.glow", 0, 1, 0.01, v => new FaceChange(Glow: (float)v));
        foreach (var line in seeThrough.GetChildren().OfType<Control>())
        {
            line.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            if (line.GetChild(0) is Label label)
                label.CustomMinimumSize = Vector2.Zero;
        }
        // the label stands in the label column like its neighbours, with the tick box (no text of its own) beside it; a click on the label ticks it
        _fullbright = new CheckBox { Name = "fullbright" };
        _fullbright.AccessibilityName = strings.Get("edit.tex.fullbright");
        _fullbright.Toggled += on => { if (!_filling) _edit()?.EditFaces(new FaceChange(Fullbright: on)); };
        var fullbrightLine = Line("fullbright", "edit.tex.fullbright", _fullbright);
        _fullbright.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        if (fullbrightLine.GetChild(0) is Label fullbrightLabel)
        {
            fullbrightLabel.MouseFilter = Control.MouseFilterEnum.Stop;
            fullbrightLabel.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && !_fullbright.Disabled) _fullbright.ButtonPressed = !_fullbright.ButtonPressed; };
        }
        if (fullbrightLine.GetChild(0) is Control cell)
            cell.CustomMinimumSize = Vector2.Zero;
        colourRow.AddChild(fullbrightLine);

        _refusal = new Label { Name = "faces_refusal", AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        _refusal.AccessibilityName = strings.Get("edit.tex.faces_unknown");
        page.AddChild(_refusal);   // above the groups: color, transparency, glow and full bright work in every one

        // Textures, PBR or Media: one group at a time (the official selector, panel_tools_texture.xml "combobox matmedia")
        var selector = new HBoxContainer { Name = "tex_mode" };
        selector.AddThemeConstantOverride("separation", 2);
        page.AddChild(selector);
        foreach (var mode in Enum.GetValues<TextureMode>())
        {
            string name = mode.ToString().ToLowerInvariant();
            var chosen = mode;
            var button = Btn("texmode_" + name, "edit.tex.mode." + name, () => ShowMode(chosen));
            button.ToggleMode = true;
            button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            selector.AddChild(button);
            var box = new VBoxContainer { Name = "tex_group_" + name };
            box.AddThemeConstantOverride("separation", 1);
            page.AddChild(box);
            _modes[mode] = (button, box);
        }
        var textures = _modes[TextureMode.Textures].Box;
        var pbr = _modes[TextureMode.Pbr].Box;
        var media = _modes[TextureMode.Media].Box;

        // the picture's row and, beside it, the name and Upload: two rows to the search, so finding one does not hide the other
        var texBlock = new HBoxContainer { Name = "texture_block" };
        var texRow = new HBoxContainer { Name = "texture_row" };
        texBlock.AddChild(texRow);
        texRow.AddChild(LabelCell("texture_label", "edit.tex.texture"));
        _textureSwatch = Swatch("texture_choose", "edit.tex.texture.tip", ItemKind.Texture, a => _edit()?.EditFaces(new FaceChange(TextureId: a)));
        texRow.AddChild(_textureSwatch);
        var texSide = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        texBlock.AddChild(texSide);
        _texture = new Label { Name = "texture_name", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        _texture.AccessibilityName = strings.Get("edit.tex.texture");
        texSide.AddChild(_texture);
        var upload = Btn("upload_image", "edit.tex.upload", () => _mediaShell?.Shell.Commands.Execute(Viewer.Shell.BuildMenu.ImageCommand));
        upload.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        texSide.AddChild(upload);
        textures.AddChild(texBlock);

        _mapping = new OptionButton { Name = "mapping" };
        _mapping.AccessibilityName = strings.Get("edit.tex.mapping");
        _mapping.AddItem(strings.Get("edit.tex.mapping.default"), (int)TexGen.Default);
        _mapping.AddItem(strings.Get("edit.tex.mapping.planar"), (int)TexGen.Planar);
        _mapping.ItemSelected += i => { if (!_filling) _edit()?.EditFaces(new FaceChange(TexGen: (TexGen)_mapping.GetItemId((int)i))); };
        textures.AddChild(Line("mapping", "edit.tex.mapping", _mapping));
        // shininess and bumpiness of the face, as the official Texture tab's two lists (panel_tools_texture.xml); a prim without a material
        _shininess = Choice("shininess", ShininessKeys, v => new FaceChange(Shininess: v));
        _bumpiness = Choice("bumpiness", BumpinessKeys, v => new FaceChange(Bumpiness: v));
        var surface = new HBoxContainer { Name = "surface_row" };
        foreach (var (name, box) in new[] { ("shininess", _shininess), ("bumpiness", _bumpiness) })
        {
            var line = new HBoxContainer { Name = name + "_line", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            line.AddChild(new Label { Name = name + "_label", Text = strings.Get("edit.tex." + name), VerticalAlignment = VerticalAlignment.Center });
            line.AddChild(box);
            surface.AddChild(line);
        }
        textures.AddChild(surface);
        _scaleU = Spin(textures, "scale_u", "edit.tex.scale_u", -100, 100, TexturePanelSpecs.StepFor(TexturePanelSpecs.RepeatDecimals), v => new FaceChange(RepeatU: (float)v), TexturePanelSpecs.RepeatArrowStep);
        _scaleV = Spin(textures, "scale_v", "edit.tex.scale_v", -100, 100, TexturePanelSpecs.StepFor(TexturePanelSpecs.RepeatDecimals), v => new FaceChange(RepeatV: (float)v), TexturePanelSpecs.RepeatArrowStep);
        _perMetre = Spin(textures, "per_metre", "edit.tex.per_metre", 0, 100, TexturePanelSpecs.StepFor(TexturePanelSpecs.RepeatDecimals), null, TexturePanelSpecs.RepeatArrowStep);
        _perMetre.ValueChanged += v => { if (!_filling) _edit()?.SetRepeatsPerMetre((float)v); };
        _rotation = Spin(textures, "texture_rotation", "edit.tex.rotation", -360, 360, TexturePanelSpecs.StepFor(TexturePanelSpecs.RotationDecimals), v => new FaceChange(RotationDegrees: (float)v), TexturePanelSpecs.RotationArrowStep);
        _offsetU = Spin(textures, "offset_u", "edit.tex.offset_u", -1, 1, TexturePanelSpecs.StepFor(TexturePanelSpecs.OffsetDecimals), v => new FaceChange(OffsetU: (float)v), TexturePanelSpecs.OffsetArrowStep);
        _offsetV = Spin(textures, "offset_v", "edit.tex.offset_v", -1, 1, TexturePanelSpecs.StepFor(TexturePanelSpecs.OffsetDecimals), v => new FaceChange(OffsetV: (float)v), TexturePanelSpecs.OffsetArrowStep);
        // says why a face edit was not sent (the prim's own texture data is not held), until the next edit goes through

        var alignRow = new HBoxContainer { Name = "align_row" };
        alignRow.AddChild(new Label { Text = strings.Get("edit.tex.align_label") });
        alignRow.AddChild(Btn("align", "edit.tex.align", () => _edit()?.AlignPlanarFaces()));
        // align, copy and paste share one line; each is still hidden by the search on its own
        var faceRow = new HBoxContainer { Name = "face_row" };
        textures.AddChild(faceRow);
        faceRow.AddChild(alignRow);

        var clip = new HBoxContainer { Name = "face_clipboard" };
        clip.AddChild(Btn("face_copy", "edit.copy", () => _edit()?.CopyFaces()));
        _paste = Btn("face_paste", "edit.paste", () => _edit()?.PasteFaces());
        clip.AddChild(_paste);
        faceRow.AddChild(clip);

        // media on the selected faces: the address (or None, or Multiple media) with Add, Edit and Remove, after the official panel's
        // media row (llpanelface.cpp refreshMedia, onClickBtnAddMedia, onClickBtnDeleteMedia)
        var mediaRow = new VBoxContainer { Name = "media_row" };
        var mediaLine = new HBoxContainer();
        mediaLine.AddChild(LabelCell("media_label", "edit.media.label"));
        _mediaName = new Label { Name = "media_name", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        _mediaName.AccessibilityName = strings.Get("edit.media.label");
        mediaLine.AddChild(_mediaName);
        mediaRow.AddChild(mediaLine);
        var mediaButtons = new HFlowContainer { Name = "media_buttons" };
        _mediaAdd = Btn("media_add", "edit.media.add", AddMedia);
        _mediaEdit = Btn("media_edit", "edit.media.edit", OpenMediaWindow);
        _mediaRemove = Btn("media_remove", "edit.media.remove", RemoveMedia);
        mediaButtons.AddChild(_mediaAdd);
        mediaButtons.AddChild(_mediaEdit);
        mediaButtons.AddChild(_mediaRemove);
        mediaRow.AddChild(mediaButtons);
        _mediaNote = new Label { Name = "media_note", AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        mediaRow.AddChild(_mediaNote);
        media.AddChild(mediaRow);

        // the material's name beside its label; its two buttons wrap on the line below, so no button is squeezed
        var matRow = new VBoxContainer { Name = "material_row" };
        var matName = new HBoxContainer();
        matName.AddChild(LabelCell("material_label", "edit.tex.material"));
        _materialSwatch = Swatch("material_choose", "edit.tex.material.tip", ItemKind.Material, a => _edit()?.ApplyMaterial(a));
        matName.AddChild(_materialSwatch);
        _material = new Label { Name = "material_name", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };   // a long name wraps, it is not cut
        _material.AccessibilityName = strings.Get("edit.tex.material");
        matName.AddChild(_material);
        matRow.AddChild(matName);
        var matButtons = new HFlowContainer();
        matButtons.AddChild(Btn("material_remove", "edit.tex.material.remove", () => _edit()?.RemoveMaterial()));
        matRow.AddChild(matButtons);
        pbr.AddChild(matRow);
        _pbrScaleU = Spin(pbr, "pbr_scale_u", "edit.tex.pbr_scale_u", -100, 100, 0.01, null);
        _pbrScaleV = Spin(pbr, "pbr_scale_v", "edit.tex.pbr_scale_v", -100, 100, 0.01, null);
        _pbrRotation = Spin(pbr, "pbr_rotation", "edit.tex.pbr_rotation", -360, 360, 0.1, null);
        _pbrOffsetU = Spin(pbr, "pbr_offset_u", "edit.tex.pbr_offset_u", -1, 1, 0.001, null);
        _pbrOffsetV = Spin(pbr, "pbr_offset_v", "edit.tex.pbr_offset_v", -1, 1, 0.001, null);
        foreach (var b in new[] { _pbrScaleU, _pbrScaleV, _pbrOffsetU, _pbrOffsetV, _pbrRotation })
            b.ValueChanged += _ => SendPbrTransform();
        ShowMode(TextureMode.Textures);
    }

    private Button Btn(string name, string key, Action pressed)
    {
        var b = new Button { Name = name, Text = _s.Get(key) };
        b.AccessibilityName = b.Text;
        b.Pressed += pressed;
        return b;
    }

    private static readonly string[] ShininessKeys = ["none", "low", "medium", "high"];

    /// <summary>The official bumpiness list, in the order its values are sent (0 to 17).</summary>
    private static readonly string[] BumpinessKeys =
        ["none", "brightness", "darkness", "woodgrain", "bark", "bricks", "checker", "concrete", "crustytile", "cutstone", "discs", "gravel", "petridish", "siding", "stonetile", "stucco", "suction", "weave"];

    private OptionButton Choice(string name, string[] keys, Func<byte, FaceChange> change)
    {
        var box = new OptionButton { Name = name, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true, FitToLongestItem = false };
        box.AccessibilityName = _s.Get("edit.tex." + name);
        for (int i = 0; i < keys.Length; i++)
            box.AddItem(_s.Get($"edit.tex.{name}.{keys[i]}"), i);
        box.ItemSelected += i => { if (!_filling) _edit()?.EditFaces(change((byte)box.GetItemId((int)i))); };
        return box;
    }

    /// <summary>A face's picture: a press opens the chooser, an item of its kind dropped on it goes to the faces.</summary>
    private AssetSwatch Swatch(string name, string tipKey, ItemKind kind, Action<Guid> apply)
    {
        var swatch = new AssetSwatch(name, _s.Get(tipKey)) { Takes = data => AssetSwatch.AssetOf(data, _inventory(), kind) };
        swatch.Pressed += () => OpenPicker(kind);
        swatch.Dropped += apply;
        return swatch;
    }

    /// <summary>Where the swatches' pictures come from; given by the host.</summary>
    public void AttachPictures(Func<Guid, Task<Viewer.Core.Imaging.DecodedTexture?>> texture, Func<Guid, (bool, PbrMaterial?)> material)
    {
        _textureSwatch.TextureImage = _materialSwatch.TextureImage = texture;
        _materialSwatch.MaterialAsset = material;
    }

    /// <summary>A number box. <paramref name="step"/> is the finest value it holds and shows (the box rounds a value to it, so it is the last
    /// shown decimal); <paramref name="arrowStep"/>, when given, is how far an arrow or the wheel moves it.</summary>
    private SpinBox Spin(Container page, string name, string key, double min, double max, double step, Func<double, FaceChange>? change, double? arrowStep = null)
    {
        var s = new SpinBox
        {
            Name = name, MinValue = min, MaxValue = max, Step = step, AllowGreater = false, AllowLesser = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, AccessibilityName = _s.Get(key),
        };
        if (arrowStep is { } arrow)
            s.CustomArrowStep = arrow;
        if (change is not null)
            s.ValueChanged += v => { if (!_filling) _edit()?.EditFaces(change(v)); };
        page.AddChild(Line(name, key, s));
        return s;
    }

    /// <summary>The label column of the Look section: wide enough for its longest name ("Repeats per meter"), so every control starts at the same x.</summary>
    private const float LabelColumn = EditPanel.LabelColumn;

    private readonly Dictionary<TextureMode, (Button Button, VBoxContainer Box)> _modes = new();

    /// <summary>The group shown: Textures, PBR or Media (the official selector).</summary>
    public TextureMode Mode { get; private set; }

    public void ShowMode(TextureMode mode)
    {
        Mode = mode;
        foreach (var (id, m) in _modes)
        {
            m.Box.Visible = id == mode;
            m.Button.SetPressedNoSignal(id == mode);
            m.Button.ThemeTypeVariation = id == mode ? ReverieStyle.SegmentSelected : ReverieStyle.Segment;
        }
    }

    /// <summary>The group a control stands in (null: it shows in every group).</summary>
    public TextureMode? ModeHolding(Node control)
    {
        foreach (var (id, m) in _modes)
            if (m.Box.IsAncestorOf(control))
                return id;
        return null;
    }

    private Label LabelCell(string name, string key) => new() { Name = name, Text = _s.Get(key), CustomMinimumSize = new Vector2(LabelColumn, 0), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A label in a fixed column with its control beside it (UI-STANDARD U1); the line is named "&lt;row&gt;_line" so a search hides it with the row.</summary>
    private HBoxContainer Line(string name, string key, Control control)
    {
        var line = new HBoxContainer { Name = name + "_line" };
        line.AddChild(LabelCell(name + "_label", key));
        control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        line.AddChild(control);
        return line;
    }

    private void SendPbrTransform()
    {
        if (_filling)
            return;
        _edit()?.SetMaterialTransform(new TextureTransform((float)_pbrOffsetU.Value, (float)_pbrOffsetV.Value, (float)_pbrScaleU.Value, (float)_pbrScaleV.Value,
            (float)(_pbrRotation.Value * Math.PI / 180.0)));
    }

    /// <summary>The colour picker's request for the selected faces: each change goes to them all, and Cancel puts back each face's own
    /// colour as it was when the picker opened.</summary>
    private ColourRequest? FaceColourRequest()
    {
        if (_edit() is not { } e)
            return null;
        var saved = e.SaveFacePicks();
        return new ColourRequest("edit.picker.colour.title", ColourPickerWindow.ToUi(_colour.Color), false,
            c => _edit()?.EditFaces(new FaceChange(Colour: new System.Numerics.Vector3(c.R, c.G, c.B))),
            _ => _edit()?.RevertColours(saved));
    }

    /// <summary>The shown face's texture, by name where the inventory has it.</summary>
    public string TextureName => _textureFull;
    private string _textureFull = "";
    /// <summary>Whether the shown texture is named (an inventory name or a standard texture) and not just an id.</summary>
    public bool TextureNamed => !Guid.TryParse(_textureFull, out _);

    /// <summary>The face colour's swatch (it opens the shared colour picker).</summary>
    public ColourButton Colour => _colour;

    /// <summary>Gives the tab its picker windows (a shell to put them in); without them the choose buttons and the swatch do nothing.</summary>
    public void AttachPickers(ShellRoot shell)
    {
        _pickers ??= new FacePickerWindows(_s, shell, _edit);
        if (_mediaWindow is not null)
            return;
        _mediaShell = shell;
        _mediaWindow = new MediaSettingsWindow(_s, _edit, id => shell.Shell.Floaters.Close(id));
        shell.AddFloater(new FloaterSpec(MediaSettingsWindow.FloaterId, "edit.media.title", new UiSize(700, 560), new UiSize(360, 420), Layout: 2), _mediaWindow, _mediaWindow.Footer);
        shell.Shell.Floaters.Opened += id => { if (id == MediaSettingsWindow.FloaterId) _mediaWindow.Load(); };
        shell.Shell.Floaters.Closed += id => { if (id == EditPanel.FloaterId) shell.Shell.Floaters.Close(MediaSettingsWindow.FloaterId); };
    }

    /// <summary>The media settings window, for the automation and the live check.</summary>
    public MediaSettingsWindow? MediaWindow => _mediaWindow;

    /// <summary>The Media row's text: the address, None, or Multiple media.</summary>
    public string MediaText => _mediaName.Text;

    /// <summary>The Media row as the automation reads it: its text, which of Add, Edit and Remove are enabled, and whether the window is open.</summary>
    public object MediaRowState() => new
    {
        text = _mediaName.Text, add = !_mediaAdd.Disabled, edit = !_mediaEdit.Disabled, remove = !_mediaRemove.Disabled,
        window = _mediaShell?.Shell.Floaters.IsOpen(MediaSettingsWindow.FloaterId) ?? false, waiting = _removeWaiting, note = _mediaNote.Visible ? _mediaNote.Text : "",
    };

    /// <summary>Remove as pressed with the question answered yes (the automation's stand-in); true when it was sent.</summary>
    public bool RemoveMediaConfirmed()
    {
        SendRemove(_edit());
        return _removeWaiting;
    }

    /// <summary>Add: with several faces selected the official viewer asks first, then opens the settings window (onClickBtnAddMedia).</summary>
    public void AddMedia()
    {
        if (_edit() is not { } e || !e.MediaState().Editable)
            return;
        if (e.MultipleFacesSelected && Ask is { } ask)
            ask(Viewer.Shell.Notifications.Confirmations.MediaOnManyFaces(OpenMediaWindow));
        else
            OpenMediaWindow();
    }

    /// <summary>Opens the media settings window for the selected faces (onClickBtnEditMedia).</summary>
    public void OpenMediaWindow()
    {
        if (_mediaShell is not { } shell)
            return;
        if (shell.Shell.Floaters.IsOpen(MediaSettingsWindow.FloaterId))
            _mediaWindow?.Load();
        shell.Shell.Floaters.Open(MediaSettingsWindow.FloaterId);
    }

    /// <summary>Remove: asks first, then takes the media off the selected faces (onClickBtnDeleteMedia).</summary>
    public void RemoveMedia()
    {
        if (_edit() is not { } e || !PrimMediaEdit.CanRemove(e.MediaState().Editable, e.MediaState().Row))
            return;
        if (Ask is { } ask)
        {
            // Yes acts on the faces the question was asked about: if the selection moved while it was open, nothing is removed
            string asked = e.MediaSelectionKey();
            ask(Viewer.Shell.Notifications.Confirmations.DeleteMedia(() => { if (_edit() is { } now && now.MediaSelectionKey() == asked) SendRemove(now); }));
        }
        else
            SendRemove(e);
    }

    // The settings window and the row wait for the region: the window closes when the region says the media is gone, and a refusal or
    // a failed send leaves the media shown with a plain message (the row itself follows what the region holds).
    private void SendRemove(EditController? e)
    {
        if (e is null)
            return;
        bool sent = e.RemoveMedia();
        ShowMediaNote(sent ? "" : e.MediaRefusal is { } why && _s.Has(why) ? _s.Get(why) : _s.Get("edit.media.not_sent"));
        _removeWaiting = sent;
    }

    private void ShowMediaNote(string text)
    {
        _mediaNote.Text = text;
        _mediaNote.Visible = text.Length > 0;
    }

    /// <summary>Called every frame by the Build window; does nothing unless a Remove is waiting for the region.</summary>
    public void PollMedia()
    {
        if (!_removeWaiting)
            return;
        if (_edit() is not { } e)
        {
            _removeWaiting = false;
            return;
        }
        switch (e.RemoveOutcome())
        {
            case EditController.MediaRemoveOutcome.Done:
                _mediaShell?.Shell.Floaters.Close(MediaSettingsWindow.FloaterId);
                ShowMediaNote("");
                _removeWaiting = false;
                Refresh();
                break;
            case EditController.MediaRemoveOutcome.Failed:
                ShowMediaNote(e.MediaRefusal is { } why && _s.Has(why) ? _s.Get(why) : _s.Get("edit.media.not_sent"));
                _removeWaiting = false;
                break;
            case EditController.MediaRemoveOutcome.None:
                _removeWaiting = false;
                break;
        }
    }

    private void RefreshMedia(EditController? e)
    {
        var view = e?.MediaState();
        _mediaName.Text = view is null ? _s.Get("edit.media.none") : view.Row.Kind switch
        {
            MediaRowKind.Mixed => _s.Get("edit.media.multiple"),
            MediaRowKind.One when view.Row.Entry is { HomeUrl.Length: > 0 } entry => entry.HomeUrl,
            MediaRowKind.One => _s.Get("edit.media.current.none"),
            _ => _s.Get("edit.media.none"),
        };
        _mediaName.TooltipText = view?.Row.Kind == MediaRowKind.One ? _mediaName.Text : string.Empty;
        bool editable = view?.Editable ?? false;
        _mediaAdd.Disabled = !editable;
        _mediaEdit.Disabled = !(editable && (view?.Row.AnyHasMedia ?? false));
        _mediaRemove.Disabled = view is null || !PrimMediaEdit.CanRemove(view.Editable, view.Row);
        if (_mediaShell is { } shell && shell.Shell.Floaters.IsOpen(MediaSettingsWindow.FloaterId))
            _mediaWindow?.Follow();
    }

    /// <summary>The picker windows, for the automation and the live check.</summary>
    public FacePickerWindows? Pickers => _pickers;

    /// <summary>The texture or material picker's list while its window is open, for the automation and the live check.</summary>
    public InventoryPickPanel? Picker => _pickers is { ItemsOpen: true } p ? p.Items : null;

    /// <summary>Opens the inventory picker window for textures or materials (the account's and the Library's).</summary>
    public void OpenPicker(ItemKind kind)
    {
        if (_inventory() is { } model)
            _pickers?.OpenItems(model, kind);
    }

    /// <summary>Shows the face the controller shows; a field being typed in keeps its text.</summary>
    public void Refresh()
    {
        var e = _edit();
        _refusal.Text = e?.FaceRefusal is { } why && _s.Has(why) ? _s.Get(why) : string.Empty;
        _refusal.Visible = _refusal.Text.Length > 0;
        _filling = true;
        try
        {
            var f = e?.FaceShown();
            bool editable = f is not null && e?.Primary is { } p && e.Access(p).CanReshape;
            _textureFull = f is { } face ? Show(_texture, face.TextureId) : Clear(_texture);
            if (f is { } shown)
            {
                _colour.Color = ShellTheme.DataColour(shown.Colour.R, shown.Colour.G, shown.Colour.B);   // the face's own colour, not a theme colour
                Set(_transparency, Math.Round((1 - shown.Colour.A) * 100));
                Set(_glow, shown.Glow);
                _fullbright.SetPressedNoSignal(shown.Fullbright);
                _mapping.Select(_mapping.GetItemIndex((int)shown.TexGen));
                _shininess.Select(shown.Shiny);
                _bumpiness.Select(Math.Min(shown.Bump, (byte)(BumpinessKeys.Length - 1)));
                Set(_scaleU, shown.RepeatU);
                Set(_scaleV, shown.RepeatV);
                Set(_rotation, shown.Rotation * 180.0 / Math.PI);
                Set(_offsetU, shown.OffsetU);
                Set(_offsetV, shown.OffsetV);
                if (e?.ShownFaceSize is { } size)
                    Set(_perMetre, FaceRules.PerMetre(shown.RepeatU, size.Face, size.Scale));
            }
            foreach (var c in new[] { _transparency, _glow, _scaleU, _scaleV, _perMetre, _rotation, _offsetU, _offsetV })
                c.Editable = editable;
            _fullbright.Disabled = !editable;
            _mapping.Disabled = !editable;
            _shininess.Disabled = _bumpiness.Disabled = !editable;
            _textureSwatch.Disabled = _materialSwatch.Disabled = !editable;
            _textureSwatch.Show(f?.TextureId ?? Guid.Empty, material: false);
            _materialSwatch.Show(e?.ShownMaterial ?? Guid.Empty, material: true);
            _colour.Disabled = !editable;
            _paste.Disabled = !(e?.CanPasteFaces ?? false) || !editable;
            RefreshMedia(e);
            Guid material = e?.ShownMaterial ?? Guid.Empty;
            if (material == Guid.Empty) { Clear(_material); _material.Text = _s.Get("edit.tex.material.none"); }
            else Show(_material, material);
            var t = e?.ShownMaterialTransform ?? TextureTransform.Identity;
            Set(_pbrScaleU, t.ScaleU);
            Set(_pbrScaleV, t.ScaleV);
            Set(_pbrOffsetU, t.OffsetU);
            Set(_pbrOffsetV, t.OffsetV);
            Set(_pbrRotation, t.Rotation * 180.0 / Math.PI);
            foreach (var c in new[] { _pbrScaleU, _pbrScaleV, _pbrOffsetU, _pbrOffsetV, _pbrRotation })
                c.Editable = editable && material != Guid.Empty;
        }
        finally { _filling = false; }
    }

    private static void Set(SpinBox s, double v)
    {
        if (!s.GetLineEdit().HasFocus())
            s.SetValueNoSignal(v);
    }

    /// <summary>An asset's name from the inventory when an item there holds it, else its id.</summary>
    private string NameOf(Guid asset) =>
        _inventory()?.AllItems().FirstOrDefault(i => i.AssetId == asset) is { } item ? item.Name : asset.ToString();

    private static string Clear(Label label)
    {
        label.Text = label.TooltipText = string.Empty;
        return string.Empty;
    }

    /// <summary>Shows an asset on a label by its name (a standard texture by its own name, else the first part of its id), with the whole
    /// id as the tooltip when the name is not an inventory name; the automation's text keeps what <see cref="NameOf"/> gives.</summary>
    private string Show(Label label, Guid asset)
    {
        string full = NameOf(asset);
        bool named = full != asset.ToString();
        label.Text = BuildNames.Texture(asset, named ? full : null, _s);
        label.TooltipText = named ? string.Empty : asset.ToString();
        return full;
    }

    /// <summary>The automation's way to set a field by its control name: the field's value is set as a typed entry sets it, so its own
    /// change handler runs and the edit goes to the selected faces as any panel edit does. False for a name the tab has no number field for.</summary>
    public bool SetField(string name, double value)
    {
        var field = name switch
        {
            "transparency" => _transparency, "glow" => _glow, "scale_u" => _scaleU, "scale_v" => _scaleV, "per_metre" => _perMetre,
            "texture_rotation" => _rotation, "offset_u" => _offsetU, "offset_v" => _offsetV, _ => null,
        };
        if (field is null)
            return false;
        field.Value = value;
        return true;
    }

    /// <summary>The tab's texts for the automation: the shown face's values as the fields show them.</summary>
    public object Texts() => new
    {
        texture = _textureFull,
        material = _material.Text,
        transparency = _transparency.Value, glow = _glow.Value, fullbright = _fullbright.ButtonPressed,
        mapping = _mapping.Selected >= 0 ? _mapping.GetItemText(_mapping.Selected) : null,
        scale_u = _scaleU.Value, scale_v = _scaleV.Value, per_metre = _perMetre.Value, rotation = _rotation.Value,
        offset_u = _offsetU.Value, offset_v = _offsetV.Value,
    };
}

/// <summary>
/// The list of an inventory picker for one kind of item (textures or materials), the account's and the Library's, by name with a search.
/// A row chosen (clicked, or moved to with the keys) raises <see cref="Selected"/>; a row activated (double-clicked, or Enter) raises
/// <see cref="Activated"/>. Shown in the texture picker window and in the Features tab's popup.
/// </summary>
public partial class InventoryPickPanel : VBoxContainer
{
    private readonly StringTable _strings;
    private readonly ItemList _list;
    private readonly LineEdit _search;
    private readonly Label _empty;
    private Viewer.Shell.Build.InventoryPickList? _pick;
    private IReadOnlyList<InventoryItemData> _rows = [];
    private string _shown = "\0";

    public ItemList List => _list;

    /// <summary>A row was chosen: its asset.</summary>
    public event Action<Guid>? Selected;

    /// <summary>A row was activated: its asset.</summary>
    public event Action<Guid>? Activated;

    public InventoryPickPanel(StringTable strings)
    {
        _strings = strings;
        Name = "inventory_pick";
        SizeFlagsVertical = SizeFlags.ExpandFill;
        _search = new LineEdit { Name = "pick_search", PlaceholderText = strings.Get("appearance.texture.search") };
        _search.AccessibilityName = strings.Get("appearance.texture.search");
        AddChild(_search);
        _list = new ItemList { Name = "pick_list", CustomMinimumSize = new Vector2(320, 300), SizeFlagsVertical = SizeFlags.ExpandFill };
        _list.AccessibilityName = strings.Get("appearance.texture.list");
        _list.ItemSelected += i => { if (AssetAt((int)i) is { } a) Selected?.Invoke(a); };
        _list.ItemActivated += i => { if (AssetAt((int)i) is { } a) Activated?.Invoke(a); };
        AddChild(_list);
        // with none of the kind anywhere in the inventory, the list says so (materials)
        _empty = new Label { Name = "pick_empty", Visible = false };
        AddChild(_empty);
    }

    /// <summary>Shows the items of <paramref name="kind"/> from <paramref name="model"/>, from the top, with an empty search.</summary>
    public void Begin(InventoryModel model, ItemKind kind)
    {
        _pick = new Viewer.Shell.Build.InventoryPickList(model, kind);
        _empty.Text = _pick.EmptyKey is { } k ? _strings.Get(k) : "";
        _search.Clear();
        _shown = "\0";
        _rows = [];
        _list.Clear();
    }

    public override void _Process(double delta)
    {
        if (_pick is null || !IsVisibleInTree())
            return;
        // every folder not yet loaded is fetched: an item can sit in any folder, not only its kind's own
        bool ready = _pick.AllLoaded;
        if (!ready)
            _pick.Fetch();
        if (_shown != _search.Text || !ready || _rows.Count == 0)
            Fill();
        _empty.Visible = ready && _rows.Count == 0 && _search.Text.Trim().Length == 0 && _pick.EmptyKey is not null;
    }

    private void Fill()
    {
        if (_pick is null)
            return;
        // the chosen row stays chosen when the list is filled again (more folders arrived)
        var chosen = _list.GetSelectedItems() is { Length: > 0 } sel && sel[0] < _rows.Count ? _rows[sel[0]].Id : (Guid?)null;
        _rows = _pick.Rows(_search.Text);
        _shown = _search.Text;
        _list.Clear();
        for (int i = 0; i < _rows.Count; i++)
        {
            _list.AddItem(_rows[i].Name);
            if (_rows[i].Id == chosen)
                _list.Select(i);
        }
    }

    /// <summary>The asset of the row at <paramref name="index"/>, or null.</summary>
    public Guid? AssetAt(int index) => index >= 0 && index < _rows.Count ? _rows[index].AssetId : null;

    /// <summary>The asset of the chosen row, or null.</summary>
    public Guid? SelectedAsset => _list.GetSelectedItems() is { Length: > 0 } s ? AssetAt(s[0]) : null;

    /// <summary>The rows' names (for the automation).</summary>
    public IReadOnlyList<string> Names => _rows.Select(r => r.Name).ToList();
}

/// <summary>An inventory picker as a popup (the Features tab's projector texture): the list, and a button that uses the chosen row.</summary>
public partial class InventoryPickPopup : PopupPanel
{
    private readonly InventoryPickPanel _panel;
    private readonly Action<Guid> _use;

    public ItemList List => _panel.List;

    public InventoryPickPopup(StringTable strings, InventoryModel model, ItemKind kind, Action<Guid> use)
    {
        _use = use;
        Name = "inventory_pick_popup";
        var box = new VBoxContainer();
        _panel = new InventoryPickPanel(strings);
        _panel.Begin(model, kind);
        _panel.Activated += Use;
        box.AddChild(_panel);
        var use_ = new Button { Name = "pick_use", Text = strings.Get("appearance.texture.pick") };
        use_.AccessibilityName = use_.Text;
        use_.Pressed += () => { if (_panel.SelectedAsset is { } a) Use(a); };
        box.AddChild(use_);
        AddChild(box);
        ReverieRestyle.Apply(this);   // a popup is not a floater: it takes the Reverie look itself
    }

    private void Use(Guid asset)
    {
        _use(asset);
        Hide();
    }

    /// <summary>The rows' names (for the automation).</summary>
    public IReadOnlyList<string> Names => _panel.Names;
}

/// <summary>
/// The Build window's texture (or material) picker, and its link to the shared colour picker (<see cref="ColourPickerWindow"/>), each a window of its own with a title bar and a close button, as the
/// official LLFloaterTexturePicker and LLFloaterColorPicker are (floater_texture_ctrl.xml 1-13, floater_color_picker.xml 1-9): they stay
/// open while the person clicks elsewhere. A choice is applied as it is made (the official Apply now, on by default: TextureLivePreview
/// and ApplyColorImmediately, settings.xml 228-248); OK keeps it and closes (lltexturectrl.cpp 1060-1068, llfloatercolorpicker.cpp
/// 407-420); Cancel, the close button, or the Build window closing puts back each face's texture, material or colour as it was when the
/// picker opened (lltexturectrl.cpp 1047-1057, llfloatercolorpicker.cpp 391-403, llpanelface.cpp 3280-3283 and 2907-2910). Main thread only.
/// </summary>
public sealed class FacePickerWindows
{
    public const string ItemPickerId = "edit_item_picker";
    public const string ColourPickerId = ColourPickerWindow.FloaterId;

    private readonly StringTable _s;
    private readonly ShellRoot _shell;
    private readonly Func<EditController?> _edit;
    private readonly InventoryPickPanel _items;
    private readonly ColourPickerWindow _colours;
    private PickSession<Guid>? _itemSession;
    private ItemKind _itemKind;

    public InventoryPickPanel Items => _items;
    public ColourPickerWindow Colours => _colours;

    public FacePickerWindows(StringTable strings, ShellRoot shell, Func<EditController?> edit)
    {
        _s = strings;
        _shell = shell;
        _edit = edit;

        var itemBox = new VBoxContainer { Name = "item_picker" };
        _items = new InventoryPickPanel(strings);
        _items.Selected += a => _itemSession?.Choose(a);
        _items.Activated += a => { _itemSession?.Choose(a); EndItems(keep: true); };
        itemBox.AddChild(_items);
        itemBox.AddChild(Buttons("pick", () => EndItems(keep: true), () => EndItems(keep: false)));
        shell.AddFloater(new FloaterSpec(ItemPickerId, "edit.picker.texture.title", new UiSize(380, 480), new UiSize(320, 360)), itemBox);

        _colours = ColourPickerWindow.Install(shell);

        shell.Shell.Floaters.Closed += id =>
        {
            if (id == ItemPickerId)
                _itemSession?.Closed();
            else if (id == EditPanel.FloaterId)
            {
                // the pickers belong to the Build window: they close with it, putting back what was not kept
                _shell.Shell.Floaters.Close(ItemPickerId);
                foreach (var panel in _shell.FindChildren("edit_panel", "", true, false))
                    _colours.CloseIfFrom(panel);
            }
        };
    }

    private HBoxContainer Buttons(string prefix, Action ok, Action cancel)
    {
        var row = new HBoxContainer { Name = prefix + "_buttons", Alignment = BoxContainer.AlignmentMode.End };
        var okButton = new Button { Name = prefix + "_ok", Text = _s.Get("edit.picker.ok") };
        okButton.AccessibilityName = okButton.Text;
        okButton.Pressed += ok;
        var cancelButton = new Button { Name = prefix + "_cancel", Text = _s.Get("edit.picker.cancel") };
        cancelButton.AccessibilityName = cancelButton.Text;
        cancelButton.Pressed += cancel;
        row.AddChild(okButton);
        row.AddChild(cancelButton);
        return row;
    }

    /// <summary>True while the texture (or material) picker is open.</summary>
    public bool ItemsOpen => _shell.Shell.Floaters.IsOpen(ItemPickerId);

    /// <summary>True while the shared colour picker is open.</summary>
    public bool ColoursOpen => _colours.IsOpen;

    /// <summary>Opens the picker for textures or materials. Open already for the same kind, it comes to the front; for the other kind,
    /// the open one ends as a close does (what it applied is put back) and the new one opens.</summary>
    public void OpenItems(InventoryModel model, ItemKind kind)
    {
        if (_edit() is not { } e)
            return;
        if (ItemsOpen && _itemKind == kind && _itemSession is { Ended: false })
        {
            _shell.Shell.Floaters.Focus(ItemPickerId);
            return;
        }
        _shell.Shell.Floaters.Close(ItemPickerId);
        var saved = e.SaveFacePicks();
        _itemKind = kind;
        _itemSession = kind == ItemKind.Material
            ? new PickSession<Guid>(id => _edit()?.ApplyMaterial(id), () => _edit()?.RevertMaterials(saved))
            : new PickSession<Guid>(id => _edit()?.EditFaces(new FaceChange(TextureId: id)), () => _edit()?.RevertTextures(saved));
        _items.Begin(model, kind);
        _shell.SetFloaterTitle(ItemPickerId, _s.Get(kind == ItemKind.Material ? "edit.picker.material.title" : "edit.picker.texture.title"));
        _shell.Shell.Floaters.Open(ItemPickerId);
    }

    private void EndItems(bool keep)
    {
        if (keep) _itemSession?.Ok(); else _itemSession?.Cancel();
        _shell.Shell.Floaters.Close(ItemPickerId);
    }

}
