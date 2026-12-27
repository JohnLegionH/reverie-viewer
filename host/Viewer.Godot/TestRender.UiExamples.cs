// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Viewer.Core.Building;
using Godot;
using Viewer.Core.Inventory;
using Viewer.Core.Session;
using Viewer.Shell;
using Viewer.Addons;
using Viewer.Shell.Addons;
using Viewer.Shell.Notifications;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>What the add-on host needs of the viewer in a picture: nothing is sent and there is no inventory.</summary>
    private sealed class RenderAddonServices : IAddonServices
    {
        public double Clock;
        public ExampleAoInventory? Sets;
        public double Now => Clock;
        public void SendAnimations(System.Collections.Generic.IReadOnlyList<(Guid Animation, bool Start)> requests) { }
        public bool Say(string text) => false;
        public IAddonInventory? Inventory => Sets;
        public IAddonInventoryWriter? InventoryWriter => Sets;
    }

    /// <summary>Two animation sets in the folders the overrider reads, for its window's pictures; nothing is written.</summary>
    private sealed class ExampleAoInventory : IAddonInventory, IAddonInventoryWriter
    {
        private readonly System.Collections.Generic.List<(Guid Parent, AddonFolder Folder)> _folders = [];
        private readonly System.Collections.Generic.List<(Guid Parent, AddonItem Item)> _items = [];
        private int _made = 100;
        private Guid Next() => new($"00000000-0000-4000-8000-{++_made:D12}");

        /// <param name="full">As much as a person who has used the overrider for years holds: many sets, long names, a long list.</param>
        public ExampleAoInventory(int moreStands = 0, bool full = false)
        {
            Guid ao = Folder(Folder(RootId, "#Firestorm"), "#AO"), main = Folder(ao, "Main:**");
            Folder(Folder(ao, "Dancing"), "Standing");
            Guid standing = Folder(main, "Standing");
            string[] stands = ["Relaxed stand", "Weight on one leg", "Looking around, a long animation name that is cut"];
            for (int i = 0; i < stands.Length; i++)
                Link(standing, stands[i], i);
            for (int i = 0; i < moreStands; i++)
                Link(standing, $"Another stand {i + 1}", stands.Length + i);
            Guid walking = Folder(main, "Walking");
            Link(walking, "Easy walk", 0);
            if (!full)
                return;
            for (int i = 0; i < 30; i++)
                Link(standing, $"A stand with a long descriptive name, number {i + 1} of them", stands.Length + i);
            for (int i = 1; i <= 14; i++)
                Link(Folder(Folder(ao, $"A set with a long name, kept for a particular outfit {i}"), "Standing"), "Relaxed stand", 0);
        }

        private Guid Folder(Guid parent, string name) { var id = Next(); _folders.Add((parent, new AddonFolder(id, name))); return id; }
        private void Link(Guid folder, string name, int order) =>
            _items.Add((folder, new AddonItem(Next(), name, order.ToString(System.Globalization.CultureInfo.InvariantCulture), true, true, Next(), Next())));

        public Guid RootId { get; } = new("00000000-0000-4000-8000-000000000001");
        public bool IsComplete(Guid folder) => true;
        public void Fetch(Guid folder) { }
        public void Refresh(Guid folder) { }
        public System.Collections.Generic.IReadOnlyList<AddonFolder> Folders(Guid folder) => _folders.Where(f => f.Parent == folder).Select(f => f.Folder).ToArray();
        public System.Collections.Generic.IReadOnlyList<AddonItem> Items(Guid folder) => _items.Where(i => i.Parent == folder).Select(i => i.Item).ToArray();
        public Guid AssetOf(Guid linkItemId) => _items.FirstOrDefault(i => i.Item.Id == linkItemId).Item.AssetId;
        public System.Threading.Tasks.Task<string?> ReadNotecardTextAsync(Guid itemId) => System.Threading.Tasks.Task.FromResult<string?>(null);
        public System.Threading.Tasks.Task<Guid> CreateFolderAsync(Guid parent, string name) => System.Threading.Tasks.Task.FromResult(Guid.Empty);
        public System.Threading.Tasks.Task<bool> LinkAsync(Guid folder, Guid target, string description) => System.Threading.Tasks.Task.FromResult(false);
        public System.Threading.Tasks.Task<bool> RenameFolderAsync(Guid folder, string name) => System.Threading.Tasks.Task.FromResult(false);
        public System.Threading.Tasks.Task<bool> MoveToTrashAsync(Guid id, bool isFolder) => System.Threading.Tasks.Task.FromResult(false);
    }

    /// <summary>An empty world for the restraints in a picture.</summary>
    private sealed class RenderRlvWorld : IRlvWorld
    {
        public bool Seated => false;
        public System.Numerics.Vector3? AgentPosition => null;
        public System.Numerics.Vector3? ObjectPosition(Guid objectId) => null;
        public System.Collections.Generic.IReadOnlyList<RlvAttachment> Attachments => [];
        public bool HasImSession(Guid id) => false;
    }

    /// <summary>The Add-ons window ("addons"), or one of the built-in add-ons' windows each in its own window as the viewer draws them
    /// ("addon-ao": the overrider's sets and animations editor; "addon-rlv": the restraints window), over the add-ons this build carries,
    /// started as the viewer starts them. No session or grid.</summary>
    private static void ExampleAddons(ShellRoot shell, StringTable strings, string scene)
    {
        // the overrider's window is drawn with sets to show: "addon-ao" its first tab, "addon-ao-sets" its second
        bool overrider = scene.StartsWith("addon-ao", StringComparison.Ordinal), setsTab = scene.StartsWith("addon-ao-sets", StringComparison.Ordinal);
        var services = new RenderAddonServices { Sets = overrider ? new ExampleAoInventory(scene == "addon-ao-long" ? 30 : 0, scene == "addon-ao-full") : null };
        var host = new AddonHost(services, new Viewer.Core.Diagnostics.CoreLog(new DiscardSink(), "render"))
        {
            Restraints = new RlvGate(new RenderRlvWorld(), (_, _) => true),
        };
        if (Main.BuiltInAddonsFolder() is { } folder)
            host.Discover(folder, builtIn: true);
        host.StartEnabled();
        if (scene == "addon-rlv")
        {
            // restrictions are off until switched on and take hold at the next login; one object has asked for one restriction
            host.SetEnabled("rlv", true);
            host.LoggedIn();
            host.Chat(new Viewer.Addons.ChatLine(Viewer.Addons.ChatKind.OwnerSay, new Guid("00000000-0000-4000-8000-0000000000a1"), "Example collar", "@sit=n"));
        }
        if (scene == "addons")
        {
            shell.AddFloater(new FloaterSpec(AddonsPanel.FloaterId, "addons.title", new UiSize(520, 460), new UiSize(320, 260)), new AddonsPanel(strings, host));
            shell.Shell.Floaters.Open(AddonsPanel.FloaterId);
            return;
        }
        if (overrider)
        {
            host.LoggedIn();
            host.Frame();
            services.Clock += 5;
            host.Frame();   // the sets are read on the second look
        }
        string addon = overrider ? "ao" : "rlv", window = overrider ? "main" : "restrictions";
        var (addonId, made) = host.Windows.First(w => w.AddonId == addon && w.Window.Id == window);
        string key = $"addon.{addonId}.{made.Id}";
        strings.Define(key + ".title", made.Title);
        var view = new AddonWindowView(strings, host, addonId);
        var scroll = new ScrollContainer { Name = "addon_scroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        scroll.AddChild(view);
        var spec = AddonWindowView.FloaterFor(key, made);
        shell.AddFloater(spec, scroll);
        view.Bind(made);
        // the fullest the window gets: the status line, and a change under way with its result line
        if (scene == "addon-ao-full")
            (view.FindChild("set_new", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        if (setsTab)
            ((AddonTabs)made.Controls.Single(c => c is AddonTabs)).Selected = 1;
        // the restraints window shows the wall-clock time a restriction was set: the picture shows the picture clock's time instead
        foreach (var child in view.GetChildren())
            if (child is Label label && System.Text.RegularExpressions.Regex.IsMatch(label.Text, @"set at [0-9]{2}:[0-9]{2}:[0-9]{2}"))
                label.Text = System.Text.RegularExpressions.Regex.Replace(label.Text, @"set at [0-9]{2}:[0-9]{2}:[0-9]{2}", "set at 12:00:00");
        shell.Shell.Floaters.Open(key);
    }

    /// <summary>The Gestures window after some use: sorted by chat trigger (descending), a gesture playing so Stop takes Play's place, and
    /// the question Delete asks showing. No session or grid.</summary>
    private static void ExampleGestureListUsed(ShellRoot shell)
    {
        var window = ExampleGestureList(shell);
        window.SortBy(Viewer.Shell.Inventory.GestureColumn.Trigger);
        window.SortBy(Viewer.Shell.Inventory.GestureColumn.Trigger);
        window.SetPlaying([new Guid("00000000-0000-4000-8000-000000000022")]);
        window.DeleteButton.EmitSignal(BaseButton.SignalName.Pressed);
    }
    /// <summary>A small made-up inventory for the pickers: a Textures folder (five textures), an
    /// Objects folder and a Library folder, every folder loaded.</summary>
    private static InventoryModel ExamplePickModel()
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        Guid owner = G(1), root = G(2), libraryOwner = G(3), libraryRoot = G(4), textures = G(10), objects = G(11), clothing = G(12);
        var model = new InventoryModel((_, _) => { });
        InventoryFolderData F(Guid id, Guid parent, string name, FolderKind kind = FolderKind.None) => new(id, parent, name, kind, 1, 0);
        var tops = new[] { F(textures, root, "Textures", FolderKind.Texture), F(objects, root, "Objects", FolderKind.Object), F(clothing, root, "Clothing", FolderKind.Clothing) };
        model.Apply(new InventorySkeletonReceived(owner, root, libraryOwner, libraryRoot,
            new[] { new InventoryFolderData(root, Guid.Empty, "My Inventory", FolderKind.Root, 1, -1) }.Concat(tops).ToArray(),
            [new InventoryFolderData(libraryRoot, Guid.Empty, "Library", FolderKind.Root, 1, 0)]));
        model.Apply(new InventoryFolderFetched(root, true, 2, tops.Length, tops, []));
        string[] names = ["Brick wall", "Grass", "Oak planks", "Sandstone", "Water ripple"];
        model.Apply(new InventoryFolderFetched(textures, true, 2, names.Length, [],
            names.Select((n, i) => new InventoryItemData(G(20 + i), textures, n, ItemKind.Texture, 0, 0, 0, null, AssetId: G(30 + i))).ToArray()));
        model.Apply(new InventoryFolderFetched(objects, true, 2, 0, [], []));
        model.Apply(new InventoryFolderFetched(clothing, true, 2, 0, [], []));
        model.Apply(new InventoryFolderFetched(libraryRoot, true, 2, 0, [], []));
        return model;
    }

    /// <summary>The Build window's texture picker over the example inventory, the third row chosen once its list is filled. No session or grid.</summary>
    private static FacePickerWindows ExampleTexturePicker(ShellRoot shell, StringTable strings, Viewer.Shell.Build.EditController edit)
    {
        var pickers = new FacePickerWindows(strings, shell, () => edit);
        pickers.OpenItems(ExamplePickModel(), ItemKind.Texture);
        return pickers;
    }

    /// <summary>The Take to folder window over the example inventory. No session or grid.</summary>
    private static FolderPickPanel ExampleTakeFolder(ShellRoot shell, StringTable strings)
    {
        var panel = new FolderPickPanel(strings, _ => { }, () => { });
        shell.AddFloater(new FloaterSpec(FolderPickPanel.FloaterId, "edit.take_folder.title", new UiSize(380, 460), new UiSize(320, 340)), panel);
        panel.Begin(ExamplePickModel());
        shell.Shell.Floaters.Open(FolderPickPanel.FloaterId);
        return panel;
    }

    /// <summary>The four upload windows (image, bulk images, model, bulk models) with no session: each opens empty, as it does before a file is chosen.</summary>
    private static ModelUploadPanel? ExampleUploads(ShellRoot shell, string scene = "")
    {
        BuildFeature.Install(shell, () => null, () => Guid.Empty);
        // the two messages a readable file can carry: pictures past the total the window holds, and points or lines left out
        bool overTotal = scene.StartsWith("upload-model-pictures-over", StringComparison.Ordinal), partsOut = scene.StartsWith("upload-model-parts", StringComparison.Ordinal);
        bool textured = scene is "upload-model-textures" or "upload-model-refused" || overTotal || partsOut;
        bool rigged = scene.StartsWith("upload-model-rig-", StringComparison.Ordinal);
        // the repository's own avatar data and, two folders up from it, its rigged test files (an exported build knows neither)
        string character = OS.GetCmdlineUserArgs().FirstOrDefault(x => x.StartsWith("--tr-character=", StringComparison.Ordinal))?["--tr-character=".Length..]
            ?? System.Environment.GetEnvironmentVariable("NV_CHARACTER_DIR") ?? "";
        string repo = System.IO.Path.GetFullPath(System.IO.Path.Combine(character.Length > 0 ? character : ".", "..", ".."));
        var rig = rigged ? ModelFeature.RigIn(character) : null;
        var body = rigged ? Viewer.Godot.Presentation.AvatarPresenter.LoadBody(character) : null;
        var models = ModelFeature.Install(shell, () => textured || rigged ? new ExampleModelGrid() : null, () => Guid.Empty, () => Guid.Empty,
            rigged ? () => rig : null, rigged ? () => body : null);
        if (rigged)
        {
            models.Model.Show([("sleeve.glb", ExampleRiggedModel(repo, rig!, scene))]);
            foreach (var preview in models.Model.FindChildren("*", "", true, false).OfType<ModelPreview>())
                preview.Held = 0.7f;
            return models.Model;
        }
        if (textured)
        {
            var model = ExampleTexturedModel(scene == "upload-model-refused" || overTotal);
            if (overTotal)   // the third side's picture is the one there was no room left for
                model = model with { Images = [.. model.Images.Select((image, i) => i == 2 ? new ModelImage(image.Name, []) { Problem = TextureReasons.OverTotal } : image)] };
            if (partsOut)
                model = model with { Warnings = [(ModelWarnings.PartsLeftOut, "house")] };
            models.Model.Show([("house.glb", model)]);
            foreach (var preview in models.Model.FindChildren("*", "", true, false).OfType<ModelPreview>())
                preview.Held = 0.7f;   // two of the box's sides in view, both with textures that upload
        }
        return null;
    }

    /// <summary>The sleeve test file as it reads, with every warning a rigged file can give, or refused for joints the skeleton lacks.</summary>
    private static ImportedModel ExampleRiggedModel(string repo, Viewer.Core.Avatars.AvatarRig rig, string scene)
    {
        if (scene.StartsWith("upload-model-rig-refused", StringComparison.Ordinal))
            return ImportedModel.Refused(ModelRefusals.SkinUnknownJoints) with
            {
                UnknownJoints = ["Hips", "Spine", "Spine1", "Spine2", "LeftShoulder", "LeftArm", "LeftForeArm", "LeftHand", "Head"],
            };
        var model = ModelFeature.Load(System.IO.Path.Combine(repo, "fixtures", "rigged-upload", "sleeve.glb"), rig);
        if (scene.StartsWith("upload-model-rig-warn", StringComparison.Ordinal))
            model = model with
            {
                Warnings = [(ModelWarnings.SkinUnweightedNearest, "sleeve: 12"), (ModelWarnings.SkinUnweightedNearest, "cuff: 3"),
                    (ModelWarnings.SkinWornLarge, "sleeve: 62 m"), (ModelWarnings.SkinWornSmall, "button: 4 mm"),
                    .. Enumerable.Range(1, 8).Select(i => (ModelWarnings.SkinUnweightedFirstJoint, (string?)$"strap {i}: {i}"))],
            };
        return model;
    }

    /// <summary>Opens the window as choosing the file does, checks what it says, and waits for the avatar view.</summary>
    private async Task ExampleRiggedWindow(ShellRoot shell, ModelUploadPanel panel, string scene, ViewportTexture window)
    {
        ModelFeature.OpenWindow(shell, panel);
        await Frames(4);
        var include = (CheckBox)panel.FindChild("include_skin", true, false);
        if (scene.StartsWith("upload-model-rig-refused", StringComparison.Ordinal))
        {
            if (!panel.Upload.Disabled) _failures.Add($"{scene}: a refused file must turn Upload off");
            if (!panel.Upload.TooltipText.Contains("Hips")) _failures.Add($"{scene}: the turned-off Upload button does not say why: '{panel.Upload.TooltipText}'");
            string said = string.Join(" / ", panel.Texts());
            if (!said.Contains("Hips") || !said.Contains("4 more")) _failures.Add($"{scene}: the unknown joints are not named: {said}");
            if (include.Visible) _failures.Add($"{scene}: a refused file offers skin weights");
            return;
        }
        if (!include.Visible || !include.ButtonPressed) _failures.Add($"{scene}: Include skin weights is not offered, or not on");
        include.ButtonPressed = false;
        await Frames(2);
        if (!string.Join(" ", panel.Texts()).Contains("plain mesh")) _failures.Add($"{scene}: with skin weights off the window does not say the mesh is plain");
        if (panel.Avatars.Any(a => a.IsVisibleInTree())) _failures.Add($"{scene}: with skin weights off the avatar view stays");
        include.ButtonPressed = true;
        var wait = System.Diagnostics.Stopwatch.StartNew();
        async Task Drawn()
        {
            while ((!panel.Avatars.Any() || panel.Avatars.Any(a => !a.Settled && !a.Failed) || panel.Upload.Disabled) && wait.Elapsed < TimeSpan.FromSeconds(30))
                await Frames(1);
            await Frames(8);
        }
        await Drawn();
        if (scene.StartsWith("upload-model-rig-avatar", StringComparison.Ordinal) && panel.Avatars.FirstOrDefault() is { } view)
        {
            // the avatar view as the window shows it, cut from the picture of the whole window and brought to one size, so that the count
            // below means the same at every interface size
            byte[] Shown()
            {
                using var whole = window.GetImage();
                var at = view.GetViewport().GetFinalTransform() * view.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, view.Size);
                using var cut = whole.GetRegion((Rect2I)at);
                cut.Convert(Image.Format.Rgb8);
                cut.Resize(190, 190, Image.Interpolation.Bilinear);
                return cut.GetData();
            }
            var standing = Shown();
            ((CheckBox)panel.FindChild("bent_pose", true, false)).ButtonPressed = true;
            await Frames(8);
            await Drawn();
            var bent = Shown();
            // the small motions that always play move edges by a shade: an arm and a leg bent move far more pixels clearly
            int moved = 0;
            for (int i = 0; i + 2 < bent.Length; i += 3)
                if (Math.Abs(bent[i] - standing[i]) + Math.Abs(bent[i + 1] - standing[i + 1]) + Math.Abs(bent[i + 2] - standing[i + 2]) > 60) moved++;
            if (moved < 500) _failures.Add($"{scene}: the bent pose looks much the same as standing ({moved} pixels differ)");
        }
        if (!panel.Avatars.Any() || panel.Avatars.Any(a => !a.Settled)) _failures.Add($"{scene}: the avatar view did not draw the model in 30 s: {string.Join("; ", panel.Avatars.Select(a => a.Describe()))}");
        if (panel.Upload.Disabled) _failures.Add($"{scene}: Upload is off for a file that can go");
        if (scene.StartsWith("upload-model-rig-warn", StringComparison.Ordinal))
        {
            if (panel.FindChild("warning_scroll", true, false) is not ScrollContainer list || !(((Control)list.GetChild(0)).Size.Y > list.Size.Y)) _failures.Add($"{scene}: the long warning list does not scroll inside itself");
        }
        await Frames(8);
    }

    /// <summary>A box whose sides have their own textures: two that upload and, with <paramref name="refused"/>, two that cannot.</summary>
    private static ImportedModel ExampleTexturedModel(bool refused)
    {
        static byte[] Png(float r, float g, float b)
        {
            var image = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
            image.Fill(ShellTheme.DataColour(r, g, b));
            return image.SavePngToBuffer();
        }
        var images = new List<ModelImage> { new("brick", Png(0.7f, 0.3f, 0.2f)), new("planks", Png(0.6f, 0.45f, 0.2f)) };
        if (refused)
        {
            images.Add(new ModelImage("roof tiles", []) { Problem = TextureReasons.Missing });
            images.Add(new ModelImage("window", [1, 2, 3, 4]));
        }
        var materials = images.Select((image, i) => new ModelMaterial(image.Name, System.Numerics.Vector4.One, i)).ToArray();
        // four walls of a box, one material each in turn
        var faces = new List<ModelFace>();
        float[][] corners = [[-1, -1, 1, -1], [1, -1, 1, 1], [1, 1, -1, 1], [-1, 1, -1, -1]];
        for (int m = 0; m < materials.Length; m++)
        {
            var positions = new List<float>();
            var normals = new List<float>();
            var uvs = new List<float>();
            var indices = new List<int>();
            for (int side = m; side < 4; side += materials.Length)
            {
                var c = corners[side];
                int first = positions.Count / 3;
                positions.AddRange([c[0], c[1], -1, c[2], c[3], -1, c[2], c[3], 1, c[0], c[1], 1]);
                for (int k = 0; k < 4; k++) normals.AddRange([(c[0] + c[2]) / 2, (c[1] + c[3]) / 2, 0]);
                uvs.AddRange([0, 0, 1, 0, 1, 1, 0, 1]);
                indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
            }
            faces.Add(new ModelFace(positions.ToArray(), normals.ToArray(), uvs.ToArray(), indices.ToArray(), m));
        }
        return new ImportedModel([new ModelMesh("house", faces)], materials, images);
    }

    /// <summary>A grid that states one fee and takes nothing.</summary>
    private sealed class ExampleModelGrid : IModelUploadService
    {
        public Task<ModelTicket> RequestModelAsync(ModelUploadPlan plan, CancellationToken ct) =>
            Task.FromResult(new ModelTicket(new Uri("https://grid.example.org/upload"), 30, 2.5, 0.5, 0.4, 0.5, null));
        public Task<UploadDone> SendModelAsync(Uri uploader, ModelUploadPlan plan, CancellationToken ct) =>
            Task.FromResult(new UploadDone(Guid.Empty, Guid.Empty, "not sent"));
    }

    /// <summary>Nothing in the upload window is hidden in a scroll area or cut off by the view when it opens.</summary>
    private void UploadWindowShowsAll(ShellRoot shell, string what)
    {
        var frame = shell.FindChildren("*", nameof(FloaterFrame), true, false).OfType<FloaterFrame>().FirstOrDefault(f => f.IsVisibleInTree())
            ?? shell.FindChildren("*", "", true, false).OfType<FloaterFrame>().FirstOrDefault(f => f.IsVisibleInTree());
        if (frame is null)
        {
            _failures.Add($"{what}: the upload window is not open");
            return;
        }
        var (x, y) = FitHidden(frame);
        // the warning list is meant to scroll inside itself: what it keeps below its own edge is not the window hiding something
        foreach (var list in frame.FindChildren("warning_scroll", "", true, false).OfType<ScrollContainer>().Where(l => l.IsVisibleInTree()))
            y -= Math.Max(0, ((Control)list.GetChild(0)).Size.Y - list.Size.Y);
        // the window's own list of models, on its own: the measure above gives the largest hidden amount only
        if (frame.FindChild("model_scroll", true, false) is ScrollContainer models && ((Control)models.GetChild(0)).Size.Y - models.Size.Y > 0.5f)
            _failures.Add($"{what}: the upload window's list of models scrolls when it opens, {((Control)models.GetChild(0)).Size.Y - models.Size.Y:F0} hidden");
        _result["upload_window"] = new { hiddenWidth = x, hiddenHeight = y, width = frame.Size.X, height = frame.Size.Y };
        if (x > 0.5f || y > 0.5f)
            _failures.Add($"{what}: the upload window hides {x:F0} x {y:F0} of its content when it opens");
        var button = frame.FindChild("model_upload_button", true, false) as Button;
        if (button is null || !shell.GetViewportRect().Encloses(button.GetGlobalRect()))
            _failures.Add($"{what}: the Upload button is not wholly in view");
    }

    /// <summary>An unknown-authority certificate for a reserved example host.</summary>
    private static Viewer.Core.Net.CertificateRefusal ExampleCertificate() =>
        new("grid.example.org", "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF", "UntrustedRoot", "CN=grid.example.org", new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero))
        {
            Kind = Viewer.Core.Net.CertificateProblem.UnknownAuthority, Issuer = "CN=Example Authority",
            NotBefore = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        };

    /// <summary>The Grid options window with the example box's settings. No session or grid.</summary>
    private static void ExampleGridOptions(ShellRoot shell, StringTable strings, Viewer.Shell.Build.EditController edit)
    {
        var panel = new GridPanel(strings, () => edit);
        shell.AddFloater(new FloaterSpec(GridPanel.FloaterId, "grid.title", new UiSize(300, 360), new UiSize(260, 300)), panel);
        panel.Refresh();
        shell.Shell.Floaters.Open(GridPanel.FloaterId);
    }

    /// <summary>An item whose name is longer than the Contents list at every interface size.</summary>
    private static TaskItem ExampleLongTaskItem() =>
        new(new Guid("00000000-0000-4000-8000-000000000043"), "A script with a deliberately long name that cannot fit in the list at any interface size", 10, 10,
            new Guid("00000000-0000-4000-8000-000000000001"), 0x7fffffff, 0, AssetId: new Guid("00000000-0000-4000-8000-000000000053"), CreatorId: new Guid("00000000-0000-4000-8000-000000000001"));

    /// <summary>The items of the example box the Contents tab and the object contents window list: a script, a notecard and a texture.</summary>
    private static TaskItem[] ExampleTaskItems()
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        const uint full = 0x7fffffff;
        return
        [
            new TaskItem(G(40), "Door script", 10, 10, G(1), full, 0, AssetId: G(50), CreatorId: G(1)),
            new TaskItem(G(41), "Read me", 7, 7, G(1), full, 0, AssetId: G(51), CreatorId: G(1)),
            new TaskItem(G(42), "Floor texture", 0, 0, G(1), full, 0, AssetId: G(52), CreatorId: G(1)),
        ];
    }

    /// <summary>The Open (object contents) window listing the example box's items, and the Buy window offering a copy of it. No session or grid.</summary>
    /// <summary>The video pack row of a render case: how the pack stands in each state the row shows.</summary>
    private static Viewer.Core.Media.Packs.VideoPackRowInfo ExampleVideoPack(string state) => state switch
    {
        "installed" => new(Viewer.Core.Media.Packs.VideoPackRowState.Installed, "3.0.21", 14_400_000),
        "downloading" => new(Viewer.Core.Media.Packs.VideoPackRowState.Downloading, null, 0),
        "unavailable" => new(Viewer.Core.Media.Packs.VideoPackRowState.NotAvailableHere, null, 0),
        "removing" => new(Viewer.Core.Media.Packs.VideoPackRowState.Removing, null, 0),
        "removefailed" => new(Viewer.Core.Media.Packs.VideoPackRowState.Installed, "3.0.21", 14_400_000, RemoveFailed: true),
        _ => new(Viewer.Core.Media.Packs.VideoPackRowState.NotInstalled, null, 0),
    };

    private static void ExampleTrade(InteractFeature.Panels interact, ShellRoot shell, string scene)
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        var items = ExampleTaskItems();
        if (scene == "objectcontents")
        {
            interact.Contents.Show(new ObjectContentsView(G(31), 1, items, false), canCopy: true);
            shell.Shell.Floaters.Open(InteractFeature.ContentsId);
            return;
        }
        interact.Buy.Show(new BuyOffer(G(31), 1, "Example chair", 3, 50, true), null, new ObjectContentsView(G(31), 1, items, false));
        shell.Shell.Floaters.Open(InteractFeature.BuyId);
    }

    /// <summary>The object info window an object's name in a notice opens. No session or grid.</summary>
    private static void ExampleObjectInfo(NotificationFeature.Panels notices, ShellRoot shell)
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        notices.Object.Show(new ObjectInfo(G(60), G(1), "Example fountain", false, "Example Region (128, 64, 22)"), "Test User");
        shell.Shell.Floaters.Open(NotificationFeature.ObjectId);
    }
}
