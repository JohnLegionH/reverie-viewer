// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Building;
using Viewer.Core.Protocol;
using Viewer.Godot.Presentation;
using Viewer.Shell;

namespace Viewer.Godot;

/// <summary>
/// The model upload windows: Upload Model (one file) and Bulk Models (several), after the official model preview (llfloatermodelpreview.cpp,
/// read as behaviour only) kept simple: each model turning in a small preview, its triangles and levels of detail, its land impact and fee as
/// the grid states them, the shared settings (generated levels of detail, physics, include textures, scale; in Bulk Models each file may
/// override the scale), and an Upload button that names the fee when there is one. Reading, planning, fees and the upload are the core's
/// (<see cref="ModelImport"/>, <see cref="LmvModelUpload"/>, <see cref="ModelUploadBatch"/>, tested without the engine); this only draws them.
/// Main thread only; the planning and the grid's answers run on the thread pool and come back through deferred calls.
/// </summary>
public static class ModelFeature
{
    public const string ModelFloaterId = "upload_model", BulkModelsFloaterId = "upload_bulk_models";

    public sealed record Panels(ModelUploadPanel Model, ModelUploadPanel Bulk, FileDialog ModelDialog, FileDialog BulkDialog);

    /// <summary>Opens a model window; it sizes itself to what it holds, as every window does.</summary>
    public static void OpenWindow(ShellRoot shell, ModelUploadPanel panel) =>
        shell.Shell.Floaters.Open(panel.Single ? ModelFloaterId : BulkModelsFloaterId);

    /// <summary>The avatar skeleton in <paramref name="characterFolder"/>, or null when there is none to read.</summary>
    public static Viewer.Core.Avatars.AvatarRig? RigIn(string? characterFolder)
    {
        if (characterFolder is null) return null;
        try
        {
            return new Viewer.Core.Avatars.AvatarRig(Viewer.Core.Avatars.CharacterSkeleton.Parse(
                File.ReadAllBytes(System.IO.Path.Combine(characterFolder, "avatar_skeleton.xml")), File.ReadAllBytes(System.IO.Path.Combine(characterFolder, "avatar_lad.xml"))));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <param name="rig">The avatar skeleton rigged files are checked against; without it they are refused.</param>
    /// <param name="body">The avatar a rigged model is shown on; without it there is no avatar view.</param>
    public static Panels Install(ShellRoot shell, Func<IModelUploadService?> service, Func<Guid> objectsFolder, Func<Guid> texturesFolder,
        Func<Viewer.Core.Avatars.AvatarRig?>? rig = null, Func<Task<AvatarPresenter.LoadedBody?>?>? body = null)
    {
        var s = shell.Shell;
        var model = new ModelUploadPanel(s.Strings, single: true, service, objectsFolder, texturesFolder, rig, body);
        var bulk = new ModelUploadPanel(s.Strings, single: false, service, objectsFolder, texturesFolder, rig, body);
        shell.AddFloater(new FloaterSpec(ModelFloaterId, "model.title", new UiSize(460, 620), new UiSize(360, 420), Layout: 2), model);
        shell.AddFloater(new FloaterSpec(BulkModelsFloaterId, "model.title.bulk", new UiSize(560, 620), new UiSize(400, 360), Layout: 2), bulk);
        string filter = "*" + string.Join(", *", ModelImport.Extensions) + " ; " + s.Strings.Get("model.title");
        var modelDialog = new FileDialog
        {
            Name = "upload_model_dialog", FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem, UseNativeDialog = true,
            Title = s.Strings.Get("model.dialog"), Filters = [filter],
        };
        // as the image bulk upload: every file is offered, and the ones that cannot go are marked with the reason
        var bulkDialog = new FileDialog
        {
            Name = "upload_bulk_models_dialog", FileMode = FileDialog.FileModeEnum.OpenFiles, Access = FileDialog.AccessEnum.Filesystem, UseNativeDialog = true,
            Title = s.Strings.Get("model.dialog.bulk"), Filters = [filter, "* ; *"],
        };
        shell.AddChild(modelDialog);
        shell.AddChild(bulkDialog);
        modelDialog.FileSelected += path => { model.Open([path]); OpenWindow(shell, model); };
        bulkDialog.FilesSelected += paths => { bulk.Open(paths); OpenWindow(shell, bulk); };
        return new Panels(model, bulk, modelDialog, bulkDialog);
    }

    /// <summary>Reads a model file and the files it names in its folder and the folders under it.</summary>
    public static ImportedModel Load(string path, Viewer.Core.Avatars.AvatarRig? rig = null)
    {
        if (!ModelImport.IsSupportedFile(path))
            return ImportedModel.Refused(ModelRefusals.Format);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return ImportedModel.Refused(ModelRefusals.Unreadable);
            if (info.Length > ModelImport.MaxFileBytes) return ImportedModel.Refused(ModelRefusals.TooLarge);
            string folder = info.DirectoryName ?? "";
            return ModelImport.Read(path, File.ReadAllBytes(path), ModelFiles.Beside(folder), rig);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ImportedModel.Refused(ModelRefusals.Unreadable, e.GetType().Name);
        }
    }

    /// <summary>A model image the core's PNG reader does not take (JPEG and others), read by the engine; main thread only.</summary>
    public static (int Width, int Height, byte[] Rgba)? DecodeWithEngine(byte[] bytes)
    {
        using var img = new Image();   // its full-size pixels go as soon as they are copied out
        var err = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? img.LoadJpgFromBuffer(bytes)
            : PngDecoder.IsPng(bytes) ? img.LoadPngFromBuffer(bytes) : img.LoadWebpFromBuffer(bytes);
        if (err != Error.Ok || img.IsEmpty())
            return null;
        img.Convert(Image.Format.Rgba8);
        return (img.GetWidth(), img.GetHeight(), img.GetData());
    }
}

/// <summary>A model turning slowly in its own small 3D view. Its faces go to the engine as every surface does (prepared bytes handed over
/// by <see cref="PrimLayer.HandOver"/>); the background is left clear, so the window's own theme shows behind the model.</summary>
public partial class ModelPreview : SubViewportContainer
{
    private readonly SubViewport _viewport;
    private readonly World3D _world = new();   // the preview's own world, made and kept here (never read back from the viewport)
    private readonly List<(StandardMaterial3D Material, int Image)> _materials = new();
    private Rid _mesh, _instance;
    private float _angle;

    /// <summary>An angle to hold the model at instead of turning it (the render cases, whose pictures must not depend on time).</summary>
    public float? Held { get; set; }

    /// <summary>Half the diagonal of what is framed, in metres.</summary>
    public float Radius { get; private set; }

    public ModelPreview(ImportedModel model, int side, Func<int, ImageTexture?> texture)
    {
        Name = "preview";
        model = model with { Meshes = model.Meshes.Select(ModelSkins.Unrigged).ToArray() };
        Stretch = true;
        CustomMinimumSize = new Vector2(side, side);
        _viewport = new SubViewport { Name = "view", Size = new Vector2I(side, side), World3D = _world, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible };
        AddChild(_viewport);
        _viewport.AddChild(new DirectionalLight3D { Name = "key", RotationDegrees = new Vector3(-40, 30, 0) });
        _viewport.AddChild(new DirectionalLight3D { Name = "fill", RotationDegrees = new Vector3(-20, 210, 0), LightEnergy = 0.5f });
        var all = model.Meshes.Select(m => m.Bounds()).ToArray();
        var min = all.Length == 0 ? System.Numerics.Vector3.Zero : all.Select(b => b.Min).Aggregate(System.Numerics.Vector3.Min);
        var max = all.Length == 0 ? System.Numerics.Vector3.One : all.Select(b => b.Max).Aggregate(System.Numerics.Vector3.Max);
        var centre = (min + max) / 2;
        float radius = Radius = Math.Max(0.01f, (max - min).Length() / 2);
        _mesh = Rids.MeshCreate("model preview");
        int surface = 0;
        foreach (var f in model.Meshes.SelectMany(m => m.Faces))
        {
            if (f.Triangles == 0) continue;
            // centred on the model, in the viewer's axes; the shared encoder turns them to the engine's, as it does every prim's faces
            var p = new float[f.Positions.Length];
            for (int i = 0; i + 2 < p.Length; i += 3) { p[i] = f.Positions[i] - centre.X; p[i + 1] = f.Positions[i + 1] - centre.Y; p[i + 2] = f.Positions[i + 2] - centre.Z; }
            PrimLayer.HandOver(_mesh, Viewer.Shell.MeshSurfaceData.Encode(p, f.Normals, f.Indices, f.Uvs, colors: null, slAxes: true, reverseWinding: true));
            var mat = f.Material >= 0 && f.Material < model.Materials.Count ? model.Materials[f.Material] : ModelMaterial.Default;
            // the model's own colour is data from the file, not interface styling
            var material = new StandardMaterial3D { AlbedoColor = ShellTheme.DataColour(mat.BaseColor.X, mat.BaseColor.Y, mat.BaseColor.Z) };
            int image = mat.BaseColorProblem is null ? mat.BaseColorImage : -1;
            if (image >= 0 && texture(image) is { } tex) material.AlbedoTexture = tex;
            _materials.Add((material, image));
            RenderingServer.MeshSurfaceSetMaterial(_mesh, surface++, material.GetRid());
        }
        var camera = new Camera3D { Name = "camera", Fov = 40 };
        _viewport.AddChild(camera);
        camera.Position = new Vector3(0, radius * 0.6f, radius * 3.2f);
        camera.LookAtFromPosition(camera.Position, Vector3.Zero, Vector3.Up);
    }

    /// <summary>Draws the faces with the textures <paramref name="texture"/> gives now, and the rest plain.</summary>
    public void Textures(Func<int, ImageTexture?> texture)
    {
        foreach (var (material, image) in _materials)
            material.AlbedoTexture = image >= 0 ? texture(image) : null;
    }

    public override void _Ready()
    {
        if (_mesh.IsValid && !_instance.IsValid)
            _instance = Rids.InstanceCreate2(_mesh, _world.Scenario, "model preview");
    }

    public override void _Process(double delta)
    {
        if (!_instance.IsValid) return;
        _angle = Held ?? _angle + (float)delta * 0.6f;
        RenderingServer.InstanceSetTransform(_instance, new Transform3D(new Basis(Vector3.Up, _angle), Vector3.Zero));
    }

    public override void _ExitTree()
    {
        if (_instance.IsValid) { Rids.Free(_instance); _instance = default; }
        if (_mesh.IsValid) { Rids.Free(_mesh); _mesh = default; }
    }
}

/// <summary>Upload Model (<c>single</c>) or Bulk Models.</summary>
public partial class ModelUploadPanel : VBoxContainer
{
    private sealed class Row
    {
        public required string Path;
        public required ImportedModel Model;
        public LineEdit? Name;
        public SpinBox? Scale;
        public required Label Info, Fee, State, TextureList;
        public ModelPreview? Preview;
        public ModelAvatarPreview? Avatar;
        public ModelRigInfo? Rig;
        public Label? RigLine;
        /// <summary>The warnings, one line each, and what hides with them.</summary>
        public VBoxContainer? Warnings;
        public Control? WarningArea;
        public readonly Dictionary<int, ImageTexture?> Images = new();
        /// <summary>What happens to the textures with Include textures ticked, and with it not.</summary>
        public TextureReport Included = TextureReport.Empty, Excluded = TextureReport.Empty;
    }

    private readonly StringTable _strings;
    private readonly bool _single;
    private readonly Func<IModelUploadService?> _service;
    private readonly Func<Guid> _objects, _textures;
    private readonly VBoxContainer _rows = new() { Name = "model_rows", SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly CheckBox _autoLods, _includeTextures, _includeSkin;
    private readonly Func<Viewer.Core.Avatars.AvatarRig?>? _rigSource;
    private readonly Func<Task<AvatarPresenter.LoadedBody?>?>? _body;
    private Viewer.Core.Avatars.AvatarRig? _rig;
    private readonly OptionButton _physics;
    private readonly SpinBox _scale;
    private readonly Label _total = new() { Name = "model_total", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _summary = new() { Name = "model_summary" };
    private readonly List<Row> _list = new();
    // the pictures of the models shown, and the preview texture of each
    private ModelPictures _pictures = new(ModelFeature.DecodeWithEngine);
    private readonly Dictionary<byte[], ImageTexture> _textureOf = new();
    private readonly int _mainThread = System.Environment.CurrentManagedThreadId;
    private ModelUploadBatch? _batch;
    private bool _running, _ran;
    private CancellationTokenSource _cts = new();
    private int _generation;

    public Button Upload { get; }
    public Button Close { get; }

    public event Action? Finished;

    public bool Single => _single;

    /// <summary>The avatar views of the rigged models shown.</summary>
    public IEnumerable<ModelAvatarPreview> Avatars => _list.Where(r => r.Avatar is not null).Select(r => r.Avatar!);

    /// <summary>What the last upload made: each model's name and new inventory item (failed ones left out).</summary>
    public IReadOnlyList<(string Name, Guid ItemId)> Uploaded => _batch is { } b
        ? b.Jobs.Zip(b.States).Where(p => p.Second.State == UploadItemState.Done && p.Second.ItemId != Guid.Empty).Select(p => (p.First.Name, p.Second.ItemId)).ToArray()
        : [];

    public ModelUploadPanel(StringTable strings, bool single, Func<IModelUploadService?> service, Func<Guid> objects, Func<Guid> textures,
        Func<Viewer.Core.Avatars.AvatarRig?>? rig = null, Func<Task<AvatarPresenter.LoadedBody?>?>? body = null)
    {
        _rigSource = rig;
        _body = body;
        _strings = strings;
        _single = single;
        _service = service;
        _objects = objects;
        _textures = textures;
        Name = single ? "upload_model_panel" : "upload_bulk_models_panel";
        var scroll = new ScrollContainer { Name = "model_scroll", SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        // never squeezed to nothing by what stands under it: in a view too small for the window, each of the rows' controls still scrolls into sight
        scroll.CustomMinimumSize = new Vector2(0, 72);
        scroll.AddChild(_rows);
        AddChild(scroll);
        var settings = new GridContainer { Name = "model_settings", Columns = 2 };
        _autoLods = new CheckBox { Name = "auto_lods", Text = strings.Get("model.auto_lods"), ButtonPressed = true };
        _includeTextures = new CheckBox { Name = "include_textures", Text = strings.Get("model.include_textures"), ButtonPressed = new ModelSettings().IncludeTextures };
        _includeSkin = new CheckBox { Name = "include_skin", Text = strings.Get("model.include_skin"), ButtonPressed = true, Visible = false };
        _includeSkin.AccessibilityName = _includeSkin.Text;
        _physics = new OptionButton { Name = "physics" };
        _physics.AddItem(strings.Get("model.physics.none"), (int)PhysicsSource.None);
        _physics.AddItem(strings.Get("model.physics.lowest"), (int)PhysicsSource.LowestLod);
        _physics.AccessibilityName = strings.Get("model.physics");
        _scale = new SpinBox { Name = "scale", MinValue = ModelSettings.MinScale, MaxValue = ModelSettings.MaxScale, Step = 0.01, Value = 1 };
        _scale.AccessibilityName = strings.Get("model.scale");
        _autoLods.AccessibilityName = _autoLods.Text;
        _includeTextures.AccessibilityName = _includeTextures.Text;
        settings.AddChild(_autoLods); settings.AddChild(_includeTextures);
        settings.AddChild(new Label { Text = strings.Get("model.physics") }); settings.AddChild(_physics);
        settings.AddChild(new Label { Text = strings.Get("model.scale") }); settings.AddChild(_scale);
        AddChild(settings);
        AddChild(_includeSkin);
        AddChild(new Label { Name = "model_destination", Text = strings.Get("model.destination") });
        AddChild(_total);
        AddChild(_summary);
        var buttons = new HBoxContainer { Name = "model_buttons" };
        Upload = new Button { Name = "model_upload_button", Text = strings.Get("upload.button") };
        Close = new Button { Name = "model_close_button", Text = strings.Get("upload.close") };
        Upload.AccessibilityName = Upload.Text;
        Close.AccessibilityName = Close.Text;
        SetOff("model.off.empty");
        buttons.AddChild(Upload); buttons.AddChild(Close);
        AddChild(buttons);
        Upload.Pressed += OnUpload;
        _autoLods.Toggled += _ => AskFees();
        _includeTextures.Toggled += _ => { ShowTextures(); AskFees(); };
        _includeSkin.Toggled += _ => { ShowRig(); AskFees(); };
        _physics.ItemSelected += _ => AskFees();
        _scale.ValueChanged += v =>
        {
            foreach (var r in _list) if (r.Scale is { } s) s.SetValueNoSignal(v);
            AskFees();
        };
    }

    private ModelSettings Settings(Row? row = null) => new(_autoLods.ButtonPressed, (PhysicsSource)_physics.GetSelectedId(), _includeTextures.ButtonPressed,
        (float)(row?.Scale?.Value ?? _scale.Value), _includeSkin.ButtonPressed);

    /// <summary>Sets the shared settings (for checks): include textures, physics from the lowest LOD, generated LODs, scale, skin weights.</summary>
    public void Choose(bool includeTextures, bool lowestPhysics, bool autoLods, float scale, bool includeSkin = true)
    {
        _includeSkin.SetPressedNoSignal(includeSkin);
        ShowRig();
        _includeTextures.SetPressedNoSignal(includeTextures);
        _physics.Select(lowestPhysics ? 1 : 0);
        _autoLods.SetPressedNoSignal(autoLods);
        _scale.SetValueNoSignal(scale);
        foreach (var r in _list) r.Scale?.SetValueNoSignal(scale);
        ShowTextures();
        AskFees();
    }

    public IReadOnlyList<string> Texts() =>
        _list.Select(r => $"{r.Name?.Text ?? System.IO.Path.GetFileName(r.Path)} | {r.RigLine?.Text} | {string.Join("\n", r.Warnings?.GetChildren().OfType<Label>().Where(l => !l.IsQueuedForDeletion()).Select(l => l.Text) ?? [])} | {r.Info.Text} | {r.Fee.Text} | {r.State.Text} | {r.TextureList.Text}").Append(_total.Text).Append(Upload.Text).ToArray();

    public IReadOnlyList<ModelItemStatus> States => _batch?.States ?? [];

    /// <summary>Another account is here: the files the last one opened, and the settings it chose for them, go.</summary>
    public void ForgetAccount()
    {
        _autoLods.SetPressedNoSignal(true);
        _includeTextures.SetPressedNoSignal(new ModelSettings().IncludeTextures);
        _physics.Select(0);
        _scale.SetValueNoSignal(1);
        Show([]);
    }

    public void Open(IReadOnlyList<string> paths)
    {
        _rig ??= _rigSource?.Invoke();
        Show(paths.Select(p => (p, ModelFeature.Load(p, _rig))).ToArray());
    }

    /// <summary>Shows models already read, each under its file's path (<see cref="Open"/>, and the render cases, which have no files).</summary>
    public void Show(IReadOnlyList<(string Path, ImportedModel Model)> models)
    {
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        _generation++;
        _batch = null;
        _running = false;
        _ran = false;
        _rig ??= _rigSource?.Invoke();
        _includeSkin.SetPressedNoSignal(true);
        foreach (var c in _rows.GetChildren()) { _rows.RemoveChild(c); c.QueueFree(); }
        _list.Clear();
        _pictures = new ModelPictures(ModelFeature.DecodeWithEngine);
        _textureOf.Clear();
        foreach (var (path, model) in models)
            _list.Add(AddRow(path, model));
        _includeSkin.Visible = _list.Any(r => r.Rig is { Rigged: true });
        ShowRig();
        ShowTextures();
        AskFees();
    }

    private Row AddRow(string path, ImportedModel model)
    {
        var whole = new VBoxContainer { Name = "model_row_" + _list.Count };
        var box = new HBoxContainer { Name = "model_top" };
        whole.AddChild(box);
        var fields = new VBoxContainer { Name = "fields", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddChild(fields);
        var row = new Row
        {
            TextureList = new Label { Name = "textures", AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = model.Ok },
            Path = path, Model = model,
            Info = new Label { Name = "info", AutowrapMode = TextServer.AutowrapMode.WordSmart },
            Fee = new Label { Name = "fee", AutowrapMode = TextServer.AutowrapMode.WordSmart },
            State = new Label { Name = "state", AutowrapMode = TextServer.AutowrapMode.WordSmart },
        };
        if (model.Ok)
        {
            row.Name = new LineEdit { Name = "name", Text = UploadImageRules.DefaultName(path), PlaceholderText = _strings.Get("upload.name"), MaxLength = 63 };
            row.Name.AccessibilityName = _strings.Get("upload.name");
            fields.AddChild(row.Name);
            if (!_single)
            {
                row.Scale = new SpinBox { Name = "row_scale", MinValue = ModelSettings.MinScale, MaxValue = ModelSettings.MaxScale, Step = 0.01, Value = _scale.Value, Prefix = _strings.Get("model.scale") };
                row.Scale.AccessibilityName = _strings.Get("model.scale");
                row.Scale.ValueChanged += _ => AskFees();
                fields.AddChild(row.Scale);
            }
        }
        else
        {
            fields.AddChild(new Label { Name = "file", Text = System.IO.Path.GetFileName(path) });
            row.State.Text = RefusalText(model);
        }
        if (model.Ok && _rig is { } skeleton && ModelRigInfo.Of(model, skeleton) is { Rigged: true } info)
        {
            row.Rig = info;
            row.RigLine = new Label { Name = "rig", AutowrapMode = TextServer.AutowrapMode.WordSmart };
            fields.AddChild(row.RigLine);
        }
        if (model.Ok && (row.Rig is not null || model.Warnings.Count > 0))
        {
            row.Warnings = new VBoxContainer { Name = "warnings", SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.WarningArea = row.Warnings;
            // more warnings than a list's rows are a long list: it scrolls inside itself, as every long list does
            if (model.Warnings.Count > FloaterFrame.ListRows)
            {
                var list = new ScrollContainer { Name = "warning_scroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
                list.AddChild(row.Warnings);
                FloaterFrame.MakeLongList(list, row.Warnings);
                row.WarningArea = list;
            }
            fields.AddChild(row.WarningArea);
        }
        fields.AddChild(row.Info); fields.AddChild(row.Fee); fields.AddChild(row.State);
        if (model.Ok)
        {
            ReadTextures(row);
            bool onAvatar = _single && row.Rig is not null && _body?.Invoke() is not null;
            row.Preview = new ModelPreview(model, onAvatar ? 190 : _single ? 220 : 96, _ => null);
            if (!onAvatar)
            {
                box.AddChild(row.Preview);
                box.MoveChild(row.Preview, 0);
            }
            else
            {
                // the two views side by side, beside the fields
                var views = new HBoxContainer { Name = "model_views", Alignment = BoxContainer.AlignmentMode.Center };
                row.Avatar = new ModelAvatarPreview(model, _body!.Invoke()!, 190);
                views.AddChild(row.Preview);
                var worn = new VBoxContainer { Name = "worn" };
                worn.AddChild(row.Avatar);
                var bent = new CheckBox { Name = "bent_pose", Text = _strings.Get("model.rig.bent") };
                bent.AccessibilityName = bent.Text;
                var avatar = row.Avatar;
                bent.Toggled += on => avatar.Bent = on;
                avatar.Unavailable += () =>
                {
                    avatar.Visible = false;
                    bent.Visible = false;
                    worn.AddChild(new Label { Name = "no_avatar", Text = _strings.Get("model.rig.no_avatar"), AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(190, 0) });
                };
                worn.AddChild(bent);
                views.AddChild(worn);
                box.AddChild(views);
                box.MoveChild(views, 0);
            }
        }
        whole.AddChild(row.TextureList);
        _rows.AddChild(whole);
        return row;
    }

    private string RefusalText(ImportedModel model)
    {
        string text = _strings.Get(model.Refusal!);
        if (model.UnknownJoints.Count > 0)
        {
            var (shown, more) = ModelRigInfo.FirstNames(model.UnknownJoints);
            return text + "\n" + (more > 0 ? _strings.Get("model.rig.unknown_more", shown, more) : _strings.Get("model.rig.unknown", shown));
        }
        return model.Refusal!.StartsWith("model.refused.skin_", StringComparison.Ordinal) && model.Detail is { } detail ? text + "\n" + detail : text;
    }

    /// <summary>What each rigged model says about its skin, and each model's warnings; its skin warnings only while the skin weights go with
    /// it.</summary>
    private void ShowRig()
    {
        bool include = _includeSkin.ButtonPressed;
        foreach (var r in _list)
        {
            if (r.Rig is { } rig)
            {
                var lines = new List<string> { _strings.Get("model.rig", rig.Joints) };
                if (!include) lines.Add(_strings.Get("model.rig.off"));
                else if (rig.HasJointPositions) lines.Add(_strings.Get("model.rig.positions"));
                r.RigLine!.Text = string.Join("\n", lines);
                if (r.Avatar is { } a) a.GetParent<Control>().Visible = include;
            }
            if (r.Warnings is null) continue;
            // what was left out comes first, so that a long list does not hide it
            var (shown, more) = ModelRigInfo.WarningLines([.. r.Model.Warnings.Where(w => include || w.Key == ModelWarnings.PartsLeftOut)
                .OrderByDescending(w => w.Key == ModelWarnings.PartsLeftOut)]);
            var warnings = shown.Select(w => _strings.Get(w.Key, w.Detail)).ToList();
            if (more > 0) warnings.Add(_strings.Get("model.rig.more_warnings", more));
            foreach (var old in r.Warnings!.GetChildren()) { r.Warnings.RemoveChild(old); old.QueueFree(); }
            foreach (var line in warnings)
                r.Warnings.AddChild(new Label { Text = line, AutowrapMode = TextServer.AutowrapMode.WordSmart });
            r.WarningArea!.Visible = warnings.Count > 0;
        }
    }

    /// <summary>Works out what happens to each of the model's textures and makes the preview's small copies. Only the pictures a material uses
    /// are opened, on the main thread, where the engine reads what the core's PNG reader does not.</summary>
    private void ReadTextures(Row row)
    {
        row.Included = ModelTextures.CheckWith(row.Model, true, _pictures);
        row.Excluded = ModelTextures.CheckWith(row.Model, false, _pictures);
        foreach (int i in row.Included.Uploading)
        {
            if (_pictures.Small(row.Model.Images[i]) is not { } p) continue;
            if (!_textureOf.TryGetValue(p.Rgba, out var texture))
                _textureOf[p.Rgba] = texture = ImageTexture.CreateFromImage(Image.CreateFromData(p.Width, p.Height, false, Image.Format.Rgba8, p.Rgba));
            row.Images[i] = texture;
        }
    }

    /// <summary>Each model's list of what happens to its textures, and its preview drawn with only the ones that upload.</summary>
    private void ShowTextures()
    {
        bool include = _includeTextures.ButtonPressed;
        foreach (var r in _list.Where(r => r.Model.Ok))
        {
            var report = include ? r.Included : r.Excluded;
            var lines = new List<string>
            {
                r.Model.Images.Count == 0 && report.NotUploading.Count == 0 ? _strings.Get("model.textures.none")
                    : !include ? _strings.Get("model.textures.off")
                    : report.NotUploading.Count == 0 ? _strings.Get("model.textures.upload", report.Uploading.Count)
                    : _strings.Get("model.textures.some", report.Uploading.Count, report.NotUploading.Count),
            };
            // pictures left out for the total come first, so that a long list does not hide them
            lines.AddRange(report.NotUploading.OrderByDescending(t => t.Reason == TextureReasons.OverTotal).Select(t => _strings.Get("model.textures.line", t.Name, _strings.Get(t.Reason))));
            lines.AddRange(report.PlainMaterials.Select(m => _strings.Get("model.textures.plain", m)));
            if (report.FacesWithoutMaterial) lines.Add(_strings.Get("model.textures.no_material"));
            // a file may name thousands of materials: the rest are counted, not laid out
            if (lines.Count > ModelRigInfo.WarningsShown)
                lines = [.. lines.Take(ModelRigInfo.WarningsShown), _strings.Get("model.textures.more", lines.Count - ModelRigInfo.WarningsShown)];
            r.TextureList.Text = string.Join("\n", lines);
            r.Preview?.Textures(i => report.Uploading.Contains(i) ? r.Images.GetValueOrDefault(i) : null);
        }
    }

    /// <summary>The engine's reading of a full picture for the upload, which plans on the thread pool: it is asked for on the main thread.</summary>
    private (int Width, int Height, byte[] Rgba)? DecodeOnMain(byte[] bytes)
    {
        if (System.Environment.CurrentManagedThreadId == _mainThread)
            return ModelFeature.DecodeWithEngine(bytes);
        var done = new TaskCompletionSource<(int, int, byte[])?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool posted = EngineCalls.Post(() =>
        {
            try { done.SetResult(ModelFeature.DecodeWithEngine(bytes)); }
            catch (Exception e) when (e is not OutOfMemoryException) { done.SetResult(null); }
        });
        return posted ? done.Task.GetAwaiter().GetResult() : null;
    }

    private ModelJob JobOf(Row r)
    {
        if (!r.Model.Ok)
            return new ModelJob(System.IO.Path.GetFileName(r.Path), () => null, r.Model.Refusal);
        string name = (r.Name?.Text ?? "").Trim();
        if (name.Length == 0) name = UploadImageRules.DefaultName(r.Path);
        var settings = Settings(r);
        Guid objects = _objects(), textures = _textures();
        var model = r.Model;
        var pictures = _pictures;
        return new ModelJob(name, () => LmvModelUpload.Plan(model, settings, name, "", objects, textures, img => pictures.Encode(img, DecodeOnMain)));
    }

    /// <summary>Plans every model with the settings shown and asks the grid each one's fee and weights; nothing is sent.</summary>
    private void AskFees()
    {
        if (_running || _list.Count == 0)
            return;
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        int generation = ++_generation;
        _ran = false;
        if (_service() is not { } service)
        {
            _batch = null;
            Refresh(noService: true);
            return;
        }
        var batch = new ModelUploadBatch(service, _list.Select(JobOf).ToArray());
        _batch = batch;
        var ct = _cts.Token;
        batch.Changed += () => EngineCalls.Post(() => { if (generation == _generation) Refresh(); });
        Task.Run(async () =>
        {
            try { await batch.CheckFeesAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            EngineCalls.Post(() => { if (generation == _generation) Refresh(); });
        });
        Refresh();
    }

    private void OnUpload()
    {
        if (_running || _ran || _batch is not { } batch || batch.TotalFee is null)
            return;
        _running = true;
        int generation = _generation;
        var ct = _cts.Token;
        Task.Run(async () =>
        {
            try { await batch.RunAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            EngineCalls.Post(() =>
            {
                if (generation != _generation) return;
                _running = false;
                _ran = true;
                Refresh();
                Finished?.Invoke();
            });
        });
        Refresh();
    }

    // Upload is off while there is a reason, and says it when pointed at; a single refused file gives its own
    private void SetOff(string? reason)
    {
        Upload.Disabled = reason is not null;
        Upload.TooltipText = reason is null ? ""
            : reason == "model.none" && _list is [{ Model.Ok: false } only] ? RefusalText(only.Model)
            : _strings.Get(reason);
        Upload.AccessibilityDescription = Upload.TooltipText;
    }

    private void Refresh(bool noService = false)
    {
        var states = _batch?.States;
        int going = 0;
        for (int i = 0; i < _list.Count; i++)
        {
            var r = _list[i];
            if (r.Model.Ok)
            {
                int tris = r.Model.Triangles;
                var t = ModelLods.Targets(tris);
                r.Info.Text = _strings.Get("model.triangles", tris.ToString(CultureInfo.InvariantCulture)) + "\n" + (_autoLods.ButtonPressed
                    ? _strings.Get("model.lods", t[3], t[2], t[1], t[0]) : _strings.Get("model.lods", tris, tris, tris, tris));
            }
            var st = states is not null && i < states.Count ? states[i] : null;
            if (!r.Model.Ok) continue;
            if (st?.Fee is { } fee)
            {
                r.Fee.Text = _strings.Get("model.land_impact", fee.LandImpact.ToString("0.##", CultureInfo.InvariantCulture)) + " · "
                    + (fee.Price > 0 ? _strings.Get("model.fee.amount", fee.Price) : _strings.Get("model.fee.none")) + "\n"
                    + _strings.Get("model.weights", fee.Streaming.ToString("0.##", CultureInfo.InvariantCulture), fee.Physics.ToString("0.##", CultureInfo.InvariantCulture), fee.Simulation.ToString("0.##", CultureInfo.InvariantCulture));
                going++;
            }
            else
                r.Fee.Text = noService ? _strings.Get("upload.cost.no_service") : st?.State == UploadItemState.Failed ? "" : _strings.Get("model.fee.checking");
            r.State.Text = st is null ? "" : st.State switch
            {
                UploadItemState.Waiting => "",
                UploadItemState.Sending or UploadItemState.Encoding => _strings.Get("upload.state.sending"),
                UploadItemState.Done => _strings.Get("model.state.done"),
                _ => st.Error is { } e && e.StartsWith("model.", StringComparison.Ordinal) ? _strings.Get(e)
                    : st.Fee is null ? _strings.Get("model.fee.refused", st.Error ?? "") : _strings.Get("upload.state.failed", st.Error ?? ""),
            };
            if (r.Name is { } n) n.Editable = !_running && !_ran;
        }
        int? total = _batch?.TotalFee;
        _total.Text = _list.All(r => !r.Model.Ok) ? (_list.Count == 0 ? "" : _strings.Get("model.none"))
            : states is not null && states.Any(s => s.Error == ModelRefusals.NoPermission) ? _strings.Get(ModelRefusals.NoPermission)
            : noService ? _strings.Get("upload.cost.no_service")
            : total is not { } tf ? _strings.Get("model.fee.checking")
            : tf > 0 ? _strings.Get("model.fee.amount", tf) : _strings.Get("model.fee.none");
        var (key, amount) = UploadCost.Button(total, 1);
        Upload.Text = amount is { } a ? _strings.Get(key, a.ToString(CultureInfo.InvariantCulture)) : _strings.Get(key);
        Upload.AccessibilityName = Upload.Text;
        SetOff(ModelUploadButton.OffReason(_list.Count, _list.Count(r => r.Model.Ok), _running, _ran, noService,
            states is not null && states.Any(s => s.Error == ModelRefusals.NoPermission), total is not null, going));
        _summary.Text = _ran && states is not null ? _strings.Get("upload.summary", states.Count(s => s.State == UploadItemState.Done), states.Count) : "";
        _autoLods.Disabled = _includeTextures.Disabled = _includeSkin.Disabled = _running || _ran;
        _physics.Disabled = _running || _ran;
        _scale.Editable = !_running && !_ran;
    }
}
