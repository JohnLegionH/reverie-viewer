// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Actions;
using Viewer.Core.Diagnostics;
using Viewer.Core.Session;
using Viewer.Shell;
using Viewer.Shell.Notifications;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>The clock text every interface picture shows, so pictures taken hours apart match.</summary>
    private const string TestClockText = "12:00 PM";

    /// <summary>
    /// The inventory scene's content: a small made-up inventory with an item being dragged over a closed folder, so the picture shows
    /// the drag look (the drop-target outline with its text on the folder, the dashed outline on the dragged row). The marks are held in
    /// place, because a still picture has no drag going on.
    /// </summary>
    private static void ExampleInventoryDrag(InventoryPanel panel, bool dragCue = true)
    {
        Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        Guid owner = G(1), root = G(2), libraryOwner = G(3), libraryRoot = G(4), note = G(20);
        var model = new Viewer.Core.Inventory.InventoryModel((_, _) => { });
        Viewer.Core.Inventory.InventoryFolderData F(Guid id, string name, Viewer.Core.Inventory.FolderKind kind = Viewer.Core.Inventory.FolderKind.None) =>
            new(id, id == root ? Guid.Empty : root, name, kind, 1, id == root ? -1 : 1);
        var tops = new[] { F(G(10), "Clothing"), F(G(11), "Landmarks"), F(G(12), "Notecards"), F(G(13), "Objects") };
        model.Apply(new Viewer.Core.Inventory.InventorySkeletonReceived(owner, root, libraryOwner, libraryRoot,
            new[] { F(root, "My Inventory", Viewer.Core.Inventory.FolderKind.Root) }.Concat(tops).ToArray(),
            new[] { new Viewer.Core.Inventory.InventoryFolderData(libraryRoot, Guid.Empty, "Library", Viewer.Core.Inventory.FolderKind.Root, 1, 0) }));
        model.Apply(new Viewer.Core.Inventory.InventoryFolderFetched(root, true, 2, tops.Length + 1, tops,
            new[] { new Viewer.Core.Inventory.InventoryItemData(note, root, "Welcome note", Viewer.Core.Inventory.ItemKind.Notecard, 7, 7, 0, null) }));
        panel.Bind(model, _ => new ActionResult(ActionStatus.Sent));
        if (dragCue)
            panel.TreeView.HoldCue(new Viewer.Shell.Inventory.DropCue(note, G(13)));
    }

    /// <summary>The Empty Trash question: a Trash with a folder and two things in it, read by the window when the menu entry is chosen.</summary>
    private static void ExampleEmptyTrash(InventoryPanel panel)
    {
        Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        Guid owner = G(1), root = G(2), libraryOwner = G(3), libraryRoot = G(4), trash = G(10), old = G(11);
        var asked = new List<Guid>();
        var model = new Viewer.Core.Inventory.InventoryModel((f, _) => asked.Add(f));
        model.Apply(new Viewer.Core.Inventory.InventorySkeletonReceived(owner, root, libraryOwner, libraryRoot,
            new[]
            {
                new Viewer.Core.Inventory.InventoryFolderData(root, Guid.Empty, "My Inventory", Viewer.Core.Inventory.FolderKind.Root, 1),
                new Viewer.Core.Inventory.InventoryFolderData(trash, root, "Trash", Viewer.Core.Inventory.FolderKind.Trash, 1),
                new Viewer.Core.Inventory.InventoryFolderData(old, trash, "Old things", Viewer.Core.Inventory.FolderKind.None, 1),
            },
            new[] { new Viewer.Core.Inventory.InventoryFolderData(libraryRoot, Guid.Empty, "Library", Viewer.Core.Inventory.FolderKind.Root, 1, 0) }));
        Viewer.Core.Inventory.InventoryItemData Item(int n, Guid parent, string name) =>
            new(G(n), parent, name, Viewer.Core.Inventory.ItemKind.Notecard, 7, 7, 0, null);
        void Answer()
        {
            while (asked.Count > 0)
            {
                var id = asked[0];
                asked.RemoveAt(0);
                var items = id == trash ? new[] { Item(20, trash, "Draft note") } : id == old ? new[] { Item(21, old, "Old note") } : Array.Empty<Viewer.Core.Inventory.InventoryItemData>();
                var folders = id == trash ? new[] { model.Folder(old)! } : id == root ? new[] { model.Folder(trash)! } : Array.Empty<Viewer.Core.Inventory.InventoryFolderData>();
                model.Apply(new Viewer.Core.Inventory.InventoryFolderFetched(id, true, 2, -1, folders, items));
            }
        }
        panel.Bind(model, _ => new ActionResult(ActionStatus.Sent));
        panel.Expand(root);
        model.EnsureLoaded(root);
        Answer();
        panel.Expand(trash);
        panel.Rebuild();
        panel.PrepareRowMenu(trash);
        panel.OnEmptyTrash();
        for (int i = 0; i < 4 && panel.Purge.Stage == Viewer.Shell.Inventory.TrashStage.Reading; i++)
        {
            Answer();
            panel.PollPurge();
        }
    }

    /// <summary>The inventory scene with two objects the outfit links to: one on the avatar, and one that has had its time to arrive
    /// and did not, so the picture shows both labels.</summary>
    private static void ExampleInventoryNotAttached(InventoryPanel panel)
    {
        Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        Guid owner = G(1), root = G(2), libraryOwner = G(3), libraryRoot = G(4), cof = G(10), objects = G(13), jacket = G(21), hat = G(22);
        var model = new Viewer.Core.Inventory.InventoryModel((_, _) => { });
        Viewer.Core.Inventory.InventoryFolderData F(Guid id, string name, Viewer.Core.Inventory.FolderKind kind) =>
            new(id, id == root ? Guid.Empty : root, name, kind, 1, id == root ? -1 : 1);
        var tops = new[] { F(cof, "Current Outfit", Viewer.Core.Inventory.FolderKind.CurrentOutfit), F(objects, "Objects", Viewer.Core.Inventory.FolderKind.Object) };
        model.Apply(new Viewer.Core.Inventory.InventorySkeletonReceived(owner, root, libraryOwner, libraryRoot,
            new[] { F(root, "My Inventory", Viewer.Core.Inventory.FolderKind.Root) }.Concat(tops).ToArray(),
            new[] { new Viewer.Core.Inventory.InventoryFolderData(libraryRoot, Guid.Empty, "Library", Viewer.Core.Inventory.FolderKind.Root, 1, 0) }));
        model.Apply(new Viewer.Core.Inventory.InventoryFolderFetched(root, true, 2, tops.Length, tops, []));
        Viewer.Core.Inventory.InventoryItemData Object(Guid id, string name) => new(id, objects, name, Viewer.Core.Inventory.ItemKind.Object, 6, 6, 0, null);
        model.Apply(new Viewer.Core.Inventory.InventoryFolderFetched(objects, true, 2, 2, [], [Object(hat, "Example Hat"), Object(jacket, "Example Jacket")]));
        Viewer.Core.Inventory.InventoryItemData Link(Guid id, Guid to) => new(id, cof, "object", Viewer.Core.Inventory.ItemKind.Link, 24, 6, 0, null, to);
        model.Apply(new Viewer.Core.Inventory.InventoryFolderFetched(cof, true, 2, 2, [], [Link(G(31), jacket), Link(G(32), hat)]));
        var attached = new HashSet<Guid> { jacket };
        panel.Bind(model, _ => new ActionResult(ActionStatus.Sent), wornObjects: () => attached, stillArriving: _ => false);
        panel.View!.Expand(objects);
    }

    /// <summary>The Item Properties scene: a made-up item the agent may copy and give away but not modify, so the picture shows
    /// greyed and open fields side by side.</summary>
    private static void ExampleItemProperties(ShellRoot shell, Func<Guid, string?>? nameOf = null, bool install = true)
    {
        Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        Guid owner = G(1), root = G(2), libraryOwner = G(3), libraryRoot = G(4), creator = G(5), chair = G(30);
        var model = new Viewer.Core.Inventory.InventoryModel((_, _) => { });
        model.Apply(new Viewer.Core.Inventory.InventorySkeletonReceived(owner, root, libraryOwner, libraryRoot,
            new[] { new Viewer.Core.Inventory.InventoryFolderData(root, Guid.Empty, "My Inventory", Viewer.Core.Inventory.FolderKind.Root, 1, -1) },
            new[] { new Viewer.Core.Inventory.InventoryFolderData(libraryRoot, Guid.Empty, "Library", Viewer.Core.Inventory.FolderKind.Root, 1, 0) }));
        const uint copy = Viewer.Core.Inventory.ItemPermissions.Copy, transfer = Viewer.Core.Inventory.ItemPermissions.Transfer;
        var rights = new Viewer.Core.Inventory.ItemPermissions(copy | transfer, copy | transfer, 0, 0, copy | transfer, creator, owner, Guid.Empty, false, 0, 0);
        model.Apply(new Viewer.Core.Inventory.InventoryFolderFetched(root, true, 2, 1, Array.Empty<Viewer.Core.Inventory.InventoryFolderData>(),
            new[] { new Viewer.Core.Inventory.InventoryItemData(chair, root, "Oak chair", Viewer.Core.Inventory.ItemKind.Object, 6, 6, 0,
                new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero), null, "A chair for the porch", null, rights) }));
        var panel = install ? ItemPropertiesFeature.Install(shell) : (ItemPropertiesPanel)shell.Frames[ItemPropertiesFeature.FloaterId].FindChild("item_properties_panel", true, false);
        panel.Bind(model, new Viewer.Shell.Inventory.InventoryActions(model, _ => new ActionResult(ActionStatus.Sent)), nameOf ?? (id => id == creator ? "Example Maker" : "Test User"));
        panel.ShowItem(chair);
    }

    /// <summary>The picture size of the interface scenes.</summary>
    private const int UiWidth = 960, UiHeight = 600;

    /// <summary>The scene names --tr-ui accepts: the in-world frame and each window on its own.</summary>
    public static readonly string[] UiScenes =
    [
        "inworld", "inventory", "inventory-150", "inventory-200", "inventory-notattached", "inventory-notattached-200", "inventory-emptytrash", "inventory-emptytrash-200", "itemproperties", "itemproperties-150", "itemproperties-200", "outfits", "people", "people-150", "people-200", "people-nearby", "people-nearby-150", "people-nearby-200", "people-rows", "people-rows-150", "people-rows-200", "conversations", "map", "minimap", "teleport", "notifications", "scriptdialog",
        "permission", "inspect", "land", 
        "preferences", "preferences-150", "preferences-200", "preferences-general", "preferences-general-150", "preferences-general-200", "preferences-general-nametags", "preferences-general-nametags-150", "preferences-general-nametags-200", "preferences-chat", "preferences-chat-150", "preferences-chat-200", "preferences-interface-colors", "preferences-interface-colors-150", "preferences-interface-colors-200", "preferences-interface-size", "preferences-interface-size-150", "preferences-interface-size-200", "preferences-graphics", "preferences-graphics-150", "preferences-graphics-200", "preferences-graphics-advanced", "preferences-graphics-advanced-150", "preferences-graphics-advanced-200", "preferences-sound", "preferences-sound-150", "preferences-sound-200", "preferences-sound-media", "preferences-sound-media-150", "preferences-sound-media-200", "preferences-sound-viewer", "preferences-sound-viewer-150", "preferences-sound-viewer-200", "preferences-sound-chat", "preferences-sound-chat-150", "preferences-sound-chat-200", "preferences-sound-world", "preferences-sound-world-150", "preferences-sound-world-200", "preferences-cache", "preferences-cache-150", "preferences-cache-200", "preferences-moveview", "preferences-moveview-150", "preferences-moveview-200", "preferences-moveview-movement", "preferences-moveview-movement-150", "preferences-moveview-movement-200", "preferences-moveview-mouselook", "preferences-moveview-mouselook-150", "preferences-moveview-mouselook-200", "preferences-privacy", "preferences-privacy-150", "preferences-privacy-200", "preferences-building", "preferences-building-150", "preferences-building-200", "preferences-building-surface", "preferences-building-surface-150", "preferences-building-surface-200", "preferences-building-owner", "preferences-building-owner-150", "preferences-building-owner-200", "reconnect", "login", "appearance", "appearance-shape", "appearance-shirt", "personal", "personal-150", "personal-200", "build",
        "build-look", "build-media", "build-media-150", "build-media-200", "media-settings", "media-settings-150", "media-settings-200", "media-settings-sites", "media-settings-sites-150", "media-settings-sites-200", "build-search", "build-create", "build-object", "build-150", "build-200", "build-contents-150", "build-contents-200", "build-look-150", "build-look-200", "build-placement", "build-placement-150", "build-placement-200", "build-create-150", "build-create-200", "build-object-150", "build-object-200", "build-features", "build-features-150", "build-features-200", "build-arrange", "build-arrange-150", "build-arrange-200", "colourpicker", "script", "script-error", "script-readonly", "script-engine", "script-engine-on", "script-engine-early", "script-engine-nosave", "script-engine-slua", "script-sl", "commandlist", "commandlist-search", "commandlist-setting",
        "notecard", "notecard-readonly", "gesture", "gestures", "newmenu", "scriptqueue",
        "texturepicker", "build-contents", "takefolder", "gridoptions", "objectcontents", "buy", "objectinfo",
        "gestures-used", "addons", "addons-150", "addons-200", "addon-ao", "addon-ao-150", "addon-ao-200", "addon-ao-sets", "addon-ao-sets-150", "addon-ao-sets-200", "addon-rlv",
        "upload-image", "upload-bulk", "upload-model", "upload-model-textures", "upload-model-textures-150", "upload-model-textures-200", "upload-model-refused", "upload-model-refused-150", "upload-model-refused-200", "upload-model-pictures-over", "upload-model-pictures-over-200", "upload-model-parts", "upload-model-parts-200", "upload-model-rig-ok", "upload-model-rig-ok-150", "upload-model-rig-ok-200", "upload-model-rig-warn", "upload-model-rig-warn-150", "upload-model-rig-warn-200", "upload-model-rig-refused", "upload-model-rig-refused-150", "upload-model-rig-refused-200", "upload-model-rig-avatar", "upload-model-rig-avatar-150", "upload-model-rig-avatar-200", "upload-bulk-models", "snapshot", "snapshot-150", "snapshot-200", "about", "licences", "login-dialog",
        "update-ask", "update-ask-150", "update-ask-200", "update-notice", "update-notice-150", "update-notice-200", 
        "music-ask", "music-ask-150", "music-ask-200", "media-ask", "media-ask-150", "media-ask-200", "media-refused", "media-refused-150", "media-refused-200", "media-refused-downgrade", "media-refused-notvideo", "media-refused-erroranswer", "media-refused-localaddress", "media-refused-localaddress-150", "media-refused-localaddress-200", "media-refused-localstopped", "media-refused-localstopped-150", "media-refused-localstopped-200", "music-refused-localaddress", "music-refused-localaddress-150", "music-refused-localaddress-200", "music-refused-localstopped", "music-refused-localstopped-150", "music-refused-localstopped-200", "music-refused-broken", "music-refused-broken-150", "music-refused-broken-200", "music-refused-format", "music-refused-format-150", "music-refused-format-200", "media-note-noplayer", "media-note-noplayer-150", "media-note-noplayer-200", "media-note-refused", "media-note-refused-150", "media-note-refused-200", "media-hint", "media-hint-stop", "media-note-full", "media-note-off",
        "pack-ask", "pack-ask-150", "pack-ask-200", "pack-failed", "pack-failed-150", "pack-failed-200", "pack-mismatch", "pack-mismatch-150", "pack-mismatch-200",
        "media-hint-pack", "media-note-novideo", "media-note-packbusy",
        "preferences-videopack-none", "preferences-videopack-installed", "preferences-videopack-downloading", "preferences-videopack-unavailable",
        "preferences-videopack-removing", "preferences-videopack-removefailed", "preferences-videopack-removefailed-150", "preferences-videopack-removefailed-200",
        "preferences-videopack-none-150", "preferences-videopack-none-200", "preferences-videopack-installed-150", "preferences-videopack-installed-200",
        "hover", "hover-150", "hover-200", "hover-off", "hover-off-150", "hover-off-200",
        "camera", "camera-150", "camera-200", "camera-position", "camera-position-150", "camera-position-200",
        "places", "places-150", "places-200", "places-history", "places-history-150", "places-history-200", "places-empty", "places-empty-150", "places-empty-200", "places-emptyhistory", "places-emptyhistory-150", "places-emptyhistory-200", "notice-attach", "notice-attach-150", "notice-attach-200", "confirm-replace", "confirm-replace-150", "confirm-replace-200",
    ];

    /// <summary>The Camera controls window with two saved views, one of them picked, so every control is in its working state.</summary>
    private static CameraControlsWindow ExampleCameraControls(ShellRoot shell, SettingsService settings)
    {
        var saved = new CameraPresets();
        saved.Save("Close up", new System.Numerics.Vector3(-1.2f, 0f, 0.4f), new System.Numerics.Vector3(0.5f, 0f, 0.8f));
        saved.Save("A view with a much longer name than usual", new System.Numerics.Vector3(-4f, 1f, 2f), new System.Numerics.Vector3(1f, 0f, 1f));
        settings.SetText(CameraControlsWindow.SavedKey, saved.ToText());
        settings.SetText(CameraControlsWindow.PickedKey, "A view with a much longer name than usual");
        return CameraControlsFeature.Install(shell, settings, _ => { }, () => (CameraPresets.Rear.Offset, CameraPresets.Rear.Focus));
    }

    /// <summary>A question box is as tall as what it holds: every line of its words shown, its buttons inside it, and no more than two lines'
    /// worth of empty space between the words and the buttons.</summary>
    private void CheckQuestionFits(AcceptDialog dialog, string name)
    {
        var label = dialog.GetLabel();
        var button = dialog.GetOkButton();
        int lines = label.GetLineCount();
        float line = label.GetLineHeight(), spacing = label.GetThemeConstant("line_spacing");
        float wordsEnd = label.GetGlobalRect().Position.Y + lines * line + Math.Max(0, lines - 1) * spacing;
        float buttonTop = button.GetGlobalRect().Position.Y, gap = buttonTop - wordsEnd;
        _result["question"] = new { lines, line, gap, width = dialog.Size.X, height = dialog.Size.Y };
        if (gap > 2 * line)
            _failures.Add($"{name}: {gap:F0} px of empty space between the question's words and its buttons (a line is {line:F0} px, {lines} lines of words)");
        if (gap < 0)
            _failures.Add($"{name}: the question's words run under its buttons by {-gap:F0} px");
        if (label.GetVisibleLineCount() < lines)
            _failures.Add($"{name}: {lines - label.GetVisibleLineCount()} of the question's {lines} lines are not shown");
        if (button.GetGlobalRect().End.Y > dialog.Size.Y + 0.5f)
            _failures.Add($"{name}: the buttons reach past the bottom of the box");
    }

    /// <summary>The example script the script editor's pictures show (this viewer's own text).</summary>
    private const string ExampleScriptText =
        "// Says hello when touched\n" +
        "integer count = 0;\n" +
        "\n" +
        "default\n" +
        "{\n" +
        "    state_entry()\n" +
        "    {\n" +
        "        llSetText(\"Touch me\", <1.0, 1.0, 1.0>, 1.0);\n" +
        "    }\n" +
        "\n" +
        "    touch_start(integer total)\n" +
        "    {\n" +
        "        count += total\n" +
        "        llSay(0, \"Hello, \" + llDetectedName(0) + \"! Touches: \" + (string)count);\n" +
        "    }\n" +
        "}\n";

    /// <summary>The example Lua script of the SLua engine picture (this viewer's own text).</summary>
    private const string ExampleLuaText =
        "--!slua\n" +
        "-- Says hello when touched\n" +
        "local count = 0\n" +
        "\n" +
        "LLEvents:on(\"touch_start\", function(total)\n" +
        "    count += total\n" +
        "    ll.Say(0, \"Hello! Touches: \" .. count)\n" +
        "end)\n";

    /// <summary>
    /// The script editor with an example script: "script", a script inside an object with Save, Running (ticked, as the region answered),
    /// Reset and Mono, after a save that compiled; "script-error", the same script after a save whose compiler named a line (the error listed
    /// under the code and the caret put on its place by a click on it); "script-readonly", a library script opened read only. No session or grid.
    /// </summary>
    private static ScriptEditorPanel ExampleScript(ShellRoot shell, string scene)
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        bool engineScene = scene.StartsWith("script-engine", StringComparison.Ordinal) || scene == "script-sl";
        var feature = new ScriptEditorFeature(shell);
        feature.Bind(null, openSim: scene != "script-sl");
        const uint full = 0x7fffffff;
        bool readOnly = scene == "script-readonly";
        var owner = readOnly ? G(3) : G(1);
        var access = new Viewer.Core.Inventory.ScriptAccess(G(20), G(21), G(1),
            new Viewer.Core.Inventory.NotecardPermissions(owner, owner, full, full, 0, readOnly ? Viewer.Core.Inventory.NotecardPermissions.Copy : 0, full),
            InLibrary: readOnly, ObjectId: readOnly ? Guid.Empty : G(30), LocalId: readOnly ? 0u : 7u);
        var panel = feature.Open(access, readOnly ? "Example library script" : "Example script");
        string text = scene == "script-error" ? ExampleScriptText : ExampleScriptText.Replace("count += total\n", "count += total;\n", StringComparison.Ordinal);
        if (engineScene)
        {
            ExampleEngineRow(panel, scene, text);
            return panel;
        }
        panel.ShowText(text);
        if (readOnly)
            return panel;
        panel.ShowRunning(true, true);
        if (scene == "script-error")
        {
            panel.ShowAnswer(new Viewer.Core.Inventory.ScriptSaveResult(Viewer.Core.Inventory.ScriptSaveStatus.Saved, false, G(22),
                [Viewer.Core.Inventory.ScriptMessage.Parse("(13, 8) : ERROR : Syntax error")]));
            panel.ErrorClicked(0);
        }
        else
            panel.ShowAnswer(new Viewer.Core.Inventory.ScriptSaveResult(Viewer.Core.Inventory.ScriptSaveStatus.Saved, true, G(22), []));
        return panel;
    }

    /// <summary>
    /// The script editor's engine row as a person meets it, for the guide's pictures. "script-engine": a region that lists YEngine and Alpha and
    /// keeps a choice, the tick clear and the greyed drop-down naming the engine the first line asks for; "script-engine-on": ticked, Alpha
    /// chosen; "script-engine-early": Alpha marked early access, picked, with the warning; "script-engine-nosave": the region lists engines
    /// but keeps no choice, so the tick is greyed; "script-engine-slua": a region that also lists SLua and runs Lua, SLua (Lua) picked; "script-sl": Second Life's four-way compiler list. No session or grid.
    /// </summary>
    private static void ExampleEngineRow(ScriptEditorPanel panel, string scene, string text)
    {
        var region = scene switch
        {
            "script-sl" => new Viewer.Core.Inventory.ScriptRegion([], true, false, false),
            "script-engine-nosave" => new Viewer.Core.Inventory.ScriptRegion(["YEngine", "Alpha"], false, false, false),
            "script-engine-slua" => new Viewer.Core.Inventory.ScriptRegion(["YEngine", "Alpha", "SLua"], true, true, false),
            "script-engine-early" => new Viewer.Core.Inventory.ScriptRegion(["YEngine", "Alpha"], false, true, false) { EarlyAccess = ["Alpha"] },
            _ => new Viewer.Core.Inventory.ScriptRegion(["YEngine", "Alpha"], false, true, false),
        };
        panel.Editing!.Region = region;
        // the first line names the engine the greyed drop-down shows
        panel.ShowText(scene is "script-engine" or "script-engine-nosave" ? "//YEngine:\n" + text
            : scene == "script-engine-slua" ? ExampleLuaText : text);
        panel.ShowRunning(true, true);
        if (scene is "script-engine-on" or "script-engine-early" or "script-engine-slua")
        {
            panel.Editing.SetChooseEngine(true);
            panel.Editing.Choose(scene == "script-engine-slua" ? Viewer.Core.Inventory.ScriptTarget.Luau : Viewer.Core.Inventory.ScriptTarget.Engine("Alpha"));
            if (scene == "script-engine-early")
                panel.EarlyWarning.Visible = true;
        }
        panel.ShowFixture();
    }

    /// <summary>
    /// The notecard editor with an example card holding an embedded landmark: "notecard", the user's own card, editable, with the caret at
    /// the end; "notecard-readonly", someone else's card that may be copied but not modified (Save hidden, "Read only" shown). No session or grid.
    /// </summary>
    private static NotecardPanel? ExampleNotecard(ShellRoot shell, bool readOnly)
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        const uint full = 0x7fffffff;
        var feature = new NotecardFeature(shell);
        var owner = readOnly ? G(3) : G(1);
        var perms = new Viewer.Core.Inventory.NotecardPermissions(owner, owner, full, readOnly ? full & ~Viewer.Core.Inventory.NotecardPermissions.Modify : full, 0,
            readOnly ? Viewer.Core.Inventory.NotecardPermissions.Copy : 0, full);
        var access = new Viewer.Core.Inventory.NotecardAccess(G(40), G(41), G(1), perms, InLibrary: false);
        var landmark = new Viewer.Core.Inventory.NotecardEmbeddedItem(0, G(42), G(43), "Example landmark", "Example Region (128, 64, 22)", 3, 3, Viewer.Core.Inventory.ItemKind.Landmark,
            new Viewer.Core.Inventory.NotecardPermissions(G(1), G(1), full, full, 0, 0, full));
        string text = "Welcome!\n\nMeet us here: " + char.ConvertFromUtf32(Viewer.Core.Inventory.NotecardFormat.FirstEmbeddedChar)
            + "\n\nBring a friend, and see https://example.org/events for the times.";
        var doc = new Viewer.Core.Inventory.NotecardDocument(2, text, [landmark]);
        var opened = new Viewer.Shell.Inventory.NotecardOpenResult(Viewer.Shell.Inventory.NotecardOpenStatus.Ok, G(40), readOnly ? "Club rules" : "Example welcome",
            "Where to find us", access, doc);
        var panel = feature.ShowOpened(opened);
        if (panel is not null && !readOnly)
        {
            panel.Editor.SetCaretLine(panel.Editor.GetLineCount() - 1);
            panel.Editor.SetCaretColumn(panel.Editor.GetLine(panel.Editor.GetLineCount() - 1).Length);
        }
        return panel;
    }

    /// <summary>The gesture editor with an example gesture: a trigger and its replacement, Shift+F2, and five steps (an animation started,
    /// a sound, a line of chat, a timed wait and the animation stopped), the second step chosen. No session or grid.</summary>
    private static void ExampleGesture(ShellRoot shell, StringTable strings)
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        var panel = new GesturePanel(strings);
        shell.AddFloater(new FloaterSpec(GesturePanel.FloaterId, "gesture.title", new UiSize(480, 560), new UiSize(400, 440)), panel);
        var doc = new Viewer.Core.Inventory.GestureDocument
        {
            Trigger = "/wave", Replace = "Hello!", Key = Viewer.Core.Inventory.GestureKeys.F2, Mask = Viewer.Core.Inventory.GestureKeys.MaskShift,
            Steps =
            {
                Viewer.Core.Inventory.GestureStep.Animation("Wave", G(50), stop: false),
                Viewer.Core.Inventory.GestureStep.Sound("Chime", G(51)),
                Viewer.Core.Inventory.GestureStep.Chat("waves hello"),
                Viewer.Core.Inventory.GestureStep.WaitTime(2f),
                Viewer.Core.Inventory.GestureStep.Animation("Wave", G(50), stop: true),
            },
        };
        panel.Show(doc, active: true, canEdit: true, [(G(50), "Wave"), (G(52), "Bow")], [(G(51), "Chime")]);
        panel.StepList.Select(1);
        panel.StepList.EmitSignal(ItemList.SignalName.ItemSelected, 1);
        shell.SetFloaterTitle(GesturePanel.FloaterId, "Wave hello");
        shell.Shell.Floaters.Open(GesturePanel.FloaterId);
    }

    /// <summary>The compile queue's window after a run over two objects whose contents never came (the wait ends at once): the queue's
    /// lines in the list, the count line under it and Close. No session or grid.</summary>
    private static void ExampleScriptQueue(ShellRoot shell, StringTable strings)
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        var window = new ScriptQueueWindow(strings, () => { });
        shell.AddFloater(new FloaterSpec(ScriptQueueWindow.FloaterId, "queue.title.compile", new UiSize(300, 400), new UiSize(240, 240)), window.Root);
        var queue = new Viewer.Shell.Build.ScriptQueue(Viewer.Shell.Build.ScriptQueueAction.CompileMono,
            [new Viewer.Shell.Build.ScriptQueueObject(1, G(30), "Example door"), new Viewer.Shell.Build.ScriptQueueObject(2, G(31), "Example lamp")],
            G(1), _ => new ActionResult(ActionStatus.Sent), null, (_, _) => Task.CompletedTask);
        queue.RunAsync().GetAwaiter().GetResult();
        window.Show(queue);
        shell.SetFloaterTitle(ScriptQueueWindow.FloaterId, strings.Get(Viewer.Shell.Build.ScriptQueue.TitleKey(queue.Action)));
        shell.Shell.Floaters.Open(ScriptQueueWindow.FloaterId);
    }

    /// <summary>The Snapshot window with an example picture and a folder already chosen. No session or grid.</summary>
    private static void ExampleSnapshot(ShellRoot shell)
    {
        var settings = new SettingsService(null);
        settings.Set(Settings.SnapshotFileFormat, 1);   // JPEG, so the quality row is in the picture
        TravelFeature.Install(shell, settings);   // it makes the World menu, which Snapshot joins
        var window = SnapshotFeature.Install(shell, settings);
        shell.Shell.Floaters.Open(SnapshotFeature.FloaterId);
        window.ShowPreview(Backdrop());
        window.ShowFolder("Pictures/Reverie");
        window.ShowStatus(shell.Shell.Strings.Get("snapshot.ready", 1920, 1080));
    }

    /// <summary>The Gestures window with an example inventory: five gestures in the Gestures folder, two of them active (one with its
    /// trigger and Shift+F2, one whose file has a trigger only), the second row chosen. No session or grid.</summary>
    private static GesturesWindow ExampleGestureList(ShellRoot shell)
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        Guid owner = G(1), root = G(2), libraryOwner = G(3), libraryRoot = G(4), folder = G(10);
        var model = new Viewer.Core.Inventory.InventoryModel((_, _) => { });
        var gestures = new Viewer.Core.Inventory.InventoryFolderData(folder, root, "Gestures", Viewer.Core.Inventory.FolderKind.Gesture, 1, 5);
        model.Apply(new Viewer.Core.Inventory.InventorySkeletonReceived(owner, root, libraryOwner, libraryRoot,
            [new Viewer.Core.Inventory.InventoryFolderData(root, Guid.Empty, "My Inventory", Viewer.Core.Inventory.FolderKind.Root, 1, -1), gestures],
            [new Viewer.Core.Inventory.InventoryFolderData(libraryRoot, Guid.Empty, "Library", Viewer.Core.Inventory.FolderKind.Root, 1, 0)]));
        string[] names = ["Wave hello", "Bow", "Clap", "Laugh", "Shrug"];
        model.Apply(new Viewer.Core.Inventory.InventoryFolderFetched(folder, true, 2, names.Length, [],
            names.Select((n, i) => new Viewer.Core.Inventory.InventoryItemData(G(20 + i), folder, n, Viewer.Core.Inventory.ItemKind.Gesture, 21, 20, 0, null)).ToArray()));
        var docs = new Dictionary<Guid, Viewer.Core.Inventory.GestureDocument>
        {
            [G(20)] = new() { Trigger = "/wave", Key = Viewer.Core.Inventory.GestureKeys.F2, Mask = Viewer.Core.Inventory.GestureKeys.MaskShift },
            [G(23)] = new() { Trigger = "/lol" },
        };
        var window = GesturesFeature.Install(shell);
        shell.Shell.Floaters.Open(GesturesFeature.FloaterId);
        window.Show(Viewer.Shell.Inventory.GestureListRows.Build(model, docs.Keys.ToArray(), id => docs.GetValueOrDefault(id), "Loading..."));
        window.ClickRow(G(22), add: false);
        return window;
    }


    /// <summary>The Build window with an example box selected (the Edit tool; a hollowed, twisted box), on an in-memory world with no
    /// session or grid. <paramref name="scene"/>: "build" every section closed (each shows its summary); "build-look" only Look open;
    /// "build-search" a search for "hollow" (the Shape section open on its two rows); the colour picker scenes as "build".</summary>
    private static Viewer.Shell.Build.EditController ExampleBuild(ShellRoot shell, StringTable strings, string scene = "build", Action<EditPanel>? panelOut = null,
        Action<ActionIntent, Action<System.Numerics.Vector3>>? sent = null)   // told of each message, and able to give the box the size it asked for
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        var world = new Viewer.Core.World.WorldState(new Viewer.Core.Diagnostics.CoreLog(new DiscardSink(), "render"));
        var sim = new Viewer.Core.Session.SimRef(256000UL << 32 | 256000UL, "Example");
        world.BeginRegion(sim, new Viewer.Core.Session.RegionInfo("Example", 1000, 1000, 256, 256, false));
        const uint own = Viewer.Core.Interaction.ObjectFlagBits.YouOwner | Viewer.Core.Interaction.ObjectFlagBits.Modify | Viewer.Core.Interaction.ObjectFlagBits.Move
            | Viewer.Core.Interaction.ObjectFlagBits.Copy | Viewer.Core.Interaction.ObjectFlagBits.Transfer;
        // the sphere and the torus show the building block rows the box does not
        var shape = scene switch
        {
            "build-sphere" => Viewer.Core.Building.ShapeRules.OfKind(Viewer.Core.Building.PrimKind.Sphere),
            "build-torus" => Viewer.Core.Building.ShapeRules.OfKind(Viewer.Core.Building.PrimKind.Torus),
            _ => Viewer.Core.Meshing.PrimShape.Box with { ProfileHollow = 0.5, PathTwist = 0.5 },
        };
        var box = new Viewer.Core.World.PrimData(1, G(31), 0, 0, new System.Numerics.Vector3(128.5f, 64.25f, 22.1f),
            Viewer.Core.Building.EditNumbers.FromEulerDegrees(new System.Numerics.Vector3(0, 0, 30)), new System.Numerics.Vector3(10f, 10f, 0.2f), Interaction: new Viewer.Core.World.PrimInteraction(scene == "build-object" ? Viewer.Core.Interaction.ClickAction.Buy : (byte)0, own), Shape: shape);
        world.ApplyObject(sim, box);
        var edit = new Viewer.Shell.Build.EditController(world, intent =>
        {
            sent?.Invoke(intent, size => world.ApplyObject(sim, box with { Scale = size }));
            return new ActionResult(ActionStatus.Sent);
        });
        // the region takes media on objects; the media scenes put an example page on the shown face (a neutral address)
        edit.MediaServiceAvailable = () => true;
        if (scene is "build-media" or "media-settings")
            edit.MediaOf = _ => [new Viewer.Core.Media.FaceMediaEntry(0, "https://media.example.org/page", "https://media.example.org/", AutoPlay: true, AutoLoop: true, Width: 1024, Height: 768,
                ControlPermissions: Viewer.Core.Media.MediaPerm.Owner, InteractPermissions: Viewer.Core.Media.MediaPerm.All, WhitelistEnabled: true, Whitelist: ["media.example.org/*", "cdn.example.org/*"])];
        edit.SelectTool(Viewer.Shell.Build.BuildTool.Edit);
        edit.SelectMany([1], shift: false);
        if (scene is "build-media" or "media-settings")
            edit.SelectFaceIndexes([0]);   // the face that carries the example media
        // the Object scene shows the sale (a copy for L$ 50) and a land impact; the Create scene the Create tool's options
        bool sold = scene == "build-object";
        edit.Receive(new Viewer.Core.Session.ObjectPropertiesReceived(G(31), "Floor", "Plank floor", G(32), G(32), Guid.Empty, null,
            0x7fffffff, 0, 1u << 19 | 1u << 15 | 1u << 13, sold ? 50 : 0, sold, sold ? (byte)2 : (byte)0));
        edit.Receive(new Viewer.Core.Session.ObjectCostReceived(G(31), 3.4f, 3.4f));
        if (scene == "build-create")
        {
            edit.SelectTool(Viewer.Shell.Build.BuildTool.Create);
            edit.ChooseShape(Viewer.Core.Building.CreateShape.Torus);
        }
        if (scene == "build-contents")
            edit.Receive(new TaskInventoryReceived(G(31), [.. ExampleTaskItems(), ExampleLongTaskItem()]));   // one name too long for the list: it must end in an ellipsis
        // the owner and creator are named as the session's name cache would name them (a neutral example name)
        var inventory = ExamplePickModel();
        var panel = new EditPanel(strings, () => edit, () => inventory, new SettingsService(null), () => G(32), id => id == G(32) ? "Test User" : null);
        // the face's picture is a made-up weave, so the Texture tab is drawn with a picture and no grid
        panel.TextureTab.AttachPictures(_ => System.Threading.Tasks.Task.FromResult<Viewer.Core.Imaging.DecodedTexture?>(ExampleWeave()), _ => (true, null));
        var spec = Viewer.Shell.Build.BuildWindow.Spec;
        shell.AddFloater(spec, panel);
        panel.ShowTab(scene switch
        {
            "build-placement" or "build-torus" or "build-sphere" => Viewer.Shell.Build.BuildTab.Object,
            "build-features" => Viewer.Shell.Build.BuildTab.Features,
            "build-look" or "build-media" => Viewer.Shell.Build.BuildTab.Texture,
            "build-contents" => Viewer.Shell.Build.BuildTab.Content,
            "build-arrange" => Viewer.Shell.Build.BuildTab.Arrange,
            _ => Viewer.Shell.Build.BuildTab.General,
        });
        if (scene == "build-media")
            panel.TextureTab.ShowMode(Viewer.Shell.Build.TextureMode.Media);
        if (scene == "build-search")
            panel.SearchText = "hollow";
        panel.Refresh();
        panelOut?.Invoke(panel);
        return edit;
    }

    /// <summary>A 64 px two-color weave.</summary>
    private static Viewer.Core.Imaging.DecodedTexture ExampleWeave()
    {
        const int n = 64;
        var rgba = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                bool over = ((x / 8) + (y / 8)) % 2 == 0;
                int i = (y * n + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = over ? ((byte)176, (byte)124, (byte)72, (byte)255) : ((byte)112, (byte)76, (byte)44, (byte)255);
            }
        return new Viewer.Core.Imaging.DecodedTexture(n, n, rgba, Viewer.Core.Imaging.AlphaClass.Opaque, 3);
    }

    /// <summary>
    /// --tr-ui=SCENE [--tr-theme=PRESET] [--tr-alter=wrongtoken]: one interface scene drawn as the viewer draws it, in a look, against
    /// its golden. The windows are shown empty or with example content (no session, no grid). --tr-alter=wrongtoken draws the same
    /// scene with the accent and the text colour replaced by wrong values: the diff against the golden MUST fail.
    /// </summary>
    private async Task<int> UiSceneRun(string scene, string look, bool wrongToken, string? golden)
    {
        if (Array.IndexOf(ReverieScenes, scene) >= 0)
            return await ReverieSceneRun(scene, look, golden);   // the Reverie top bar and component gallery (TestRender.Reverie.cs)
        if (Array.IndexOf(UiScenes, scene) < 0)
            throw new ArgumentException("--tr-ui must be one of " + string.Join(", ", UiScenes) + ", " + string.Join(", ", ReverieScenes));
        // the Sound page at interface sizes 150 and 200 % is drawn in a picture 1.5 and 2 times as large (the same window, larger on screen);
        // "-open" has its collapsed sections open, as the page keeps them
        // "media-settings-sites": the media settings window with its content scrolled to the allowed-sites section
        bool sitesView = scene.StartsWith("media-settings-sites", StringComparison.Ordinal);
        int pct = scene.EndsWith("-150", StringComparison.Ordinal) ? 150 : scene.EndsWith("-200", StringComparison.Ordinal) ? 200 : 100;
        // "preferences-videopack-<state>": the Sound page's Media tab, the video pack row in that state (none, installed, downloading or unavailable)
        const string VideoPackScene = "preferences-videopack-";
        string? videoPackState = scene.StartsWith(VideoPackScene, StringComparison.Ordinal) ? scene[VideoPackScene.Length..].Replace("-150", "").Replace("-200", "") : null;
        if (videoPackState is not null)
            scene = "preferences-sound-media";
        if (pct != 100 && scene.StartsWith("build", StringComparison.Ordinal))
            scene = scene[..^4];   // a Build case at 150 or 200 %: the same window, drawn larger
        else if (pct != 100 && (scene.StartsWith("addons", StringComparison.Ordinal) || scene.StartsWith("personal", StringComparison.Ordinal)))
            scene = scene[..^4];   // Add-ons and Personal Lighting at 150 or 200 %
        else if (pct != 100 && scene.StartsWith("addon-ao", StringComparison.Ordinal))
            scene = scene[..^4];   // the overrider's window at 150 or 200 %
        else if (pct != 100 && scene.StartsWith("media-settings", StringComparison.Ordinal))
            scene = "media-settings";
        else if (pct != 100 && scene.StartsWith("snapshot", StringComparison.Ordinal))
            scene = "snapshot";
        else if (pct != 100 && (scene.StartsWith("music-ask", StringComparison.Ordinal) || scene.StartsWith("music-refused", StringComparison.Ordinal) || scene.StartsWith("media-", StringComparison.Ordinal) || scene.StartsWith("pack-", StringComparison.Ordinal)))
            scene = scene[..^4];
        else if (pct != 100 && (scene.StartsWith("inventory", StringComparison.Ordinal) || scene.StartsWith("itemproperties", StringComparison.Ordinal)))
            scene = scene[..^4];
        else if (pct != 100 && (scene.StartsWith("people-", StringComparison.Ordinal) || scene.StartsWith("hover-", StringComparison.Ordinal) || scene.StartsWith("camera-", StringComparison.Ordinal) || scene.StartsWith("places", StringComparison.Ordinal) || scene.StartsWith("notice-", StringComparison.Ordinal) || scene.StartsWith("confirm-", StringComparison.Ordinal)))
            scene = scene[..^4];
        else if (pct != 100 && (scene.StartsWith("update-", StringComparison.Ordinal) || (scene.StartsWith("preferences", StringComparison.Ordinal) && videoPackState is null)))
            scene = scene[..^4];
        else if (pct != 100 && scene.StartsWith("upload-model-", StringComparison.Ordinal))
            scene = scene[..^4];
        else if (pct != 100)
            scene = "preferences-sound-media";   // the video pack cases
        if (scene == "media-settings-sites")
            scene = "media-settings";
        // --tr-ui-small-window: not a larger picture but the same one, the window staying the smallest supported size on screen, so at
        // 150 and 200 percent the layout has that much less room (a by-hand look, not a case of the render set: it has no golden)
        bool smallWindow = OS.GetCmdlineUserArgs().Contains("--tr-ui-small-window");
        // the Build scenes are drawn in a taller view (720 units), one the whole window fits
        int viewH = scene.StartsWith("build", StringComparison.Ordinal) ? 720 : UiHeight;
        int picW = smallWindow ? 1152 : UiWidth * pct / 100, picH = smallWindow ? 648 : viewH * pct / 100;
        var strings = StringTable.English();
        // NV_UI_NORESTYLE=1: the windows as the classic look built them, for the before list of controls (NV_UI_CONTROLS=1)
        ReverieRestyle.Enabled = System.Environment.GetEnvironmentVariable("NV_UI_NORESTYLE") != "1";
        var tokens = ThemePresets.Get(look);
        if (wrongToken)
            tokens = tokens with { Accent = new UiColour(1f, 0f, 1f), Text = new UiColour(0f, 1f, 0f) };
        UiTheme.Apply(tokens, pct);
        var rig = MakeRig(new Vector2I(picW, picH));
        if (pct != 100)
        {
            rig.Viewport.Size2DOverride = new Vector2I(picW * 100 / pct, picH * 100 / pct);
            rig.Viewport.Size2DOverrideStretch = true;
        }
        var shell = new ShellRoot(new ShellController(strings, () => { })) { FixedClockText = TestClockText };
        if (pct != 100)
            shell.ScaleSink = _ => { };   // the override above stands in for the window's content scale
        rig.Viewport.AddChild(shell);
        var settings = new SettingsService(null);
        ThemeStore.Save(settings, "render", ThemeChoice.Default with { Preset = ThemePresets.Classic });   // the stored look the pictures were made with (the Classic preset)
        settings.Set(Settings.DrawDistance, 1024);   // the pictures keep a distance of 1,024 (no level has it: Custom), whatever the default level is

        // a stand-in for the 3D view: a sky-to-ground blend, so the bars and windows are seen over a scene
        var backdrop = new TextureRect { Name = "backdrop", Texture = Backdrop(), StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore };
        backdrop.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shell.MainView.AddChild(backdrop);

        string open = "";
        LoginScreen? loginShown = null;
        NotecardPanel? notecardShown = null;
        InventoryPanel? newMenuOf = null;
        EditPanel? contentsPanel = null;
        FacePickerWindows? texturePickers = null;
        FolderPickPanel? takeFolder = null;
        ModelUploadPanel? riggedShown = null;
        AcceptDialog? askShown = null;
        HoverHeightWindow? hoverShown = null;
        CameraControlsWindow? cameraShown = null;
        switch (scene)
        {
            case "login":
                var login = new LoginScreen(strings, null);
                shell.MainView.AddChild(login);
                login.ShowExampleGrid(ExampleGrid());
                login.ApplyBranding(ExampleBranding());
                ((LineEdit)login.ById["password"]).Text = new string('x', 64);   // a long password: its dots must stop before the show button
                loginShown = login;
                break;
            case "reconnect":
                var model = new LoginModel(strings, _ => throw new InvalidOperationException("no login in a render case"), null);
                var drop = new DropPanel(strings, new Viewer.Shell.Reconnect.ReconnectModel(model, strings, (_, _) => Task.CompletedTask));
                shell.MainView.AddChild(drop);
                drop.ShowNotice(new Viewer.Shell.Reconnect.DropNotice(strings.Get("drop.title"), strings.Get("drop.body"), strings.Get("drop.reason.unknown"), true));
                break;
            case "update-ask":      // the question asked once, over the login screen
            case "update-notice":   // a newer release, a security update that also updates the video pack
                var updateLogin = new LoginScreen(strings, null);
                shell.MainView.AddChild(updateLogin);
                updateLogin.ShowExampleGrid(ExampleGrid());
                updateLogin.ApplyBranding(ExampleBranding());
                updateLogin.Dialogs.Show(scene == "update-ask" ? UpdateAtStart.Question(strings)
                    : UpdateAtStart.NoticeDialog(strings, new UpdateFound("9.0.0", new Uri(UpdateAtStart.ReleasePage), Security: true, VideoPack: true)));
                break;
            case "login-dialog":
                var dialogLogin = new LoginScreen(strings, null);
                shell.MainView.AddChild(dialogLogin);
                dialogLogin.ShowExampleGrid(ExampleGrid());
                dialogLogin.ApplyBranding(ExampleBranding());
                dialogLogin.Dialogs.Show(LoginDialogs.TrustCertificate(strings, ExampleCertificate()));
                break;
            case "script":
            case "script-error":
            case "script-readonly":
            case "script-engine":
            case "script-engine-on":
            case "script-engine-early":
            case "script-engine-nosave":
            case "script-engine-slua":
            case "script-sl":
                ExampleScript(shell, scene);
                break;
            case "notecard":
            case "notecard-readonly":
                notecardShown = ExampleNotecard(shell, scene == "notecard-readonly");
                break;
            case "gesture":
                ExampleGesture(shell, strings);
                break;
            case "gestures":
                ExampleGestureList(shell);
                break;
            case "snapshot":
                ExampleSnapshot(shell);
                break;
            case "music-ask":   // the parcel music question, built and shown as the viewer does it
                rig.Viewport.GuiEmbedSubwindows = true;
                var musicAsk = Main.BuildMusicAsk(strings);
                shell.AddChild(musicAsk);
                Main.ShowMusicAsk(musicAsk, strings, "radio.example.org");
                askShown = musicAsk;
                break;
            case "media-ask":   // the question before a video plays from a site, built and shown as the viewer does it
                rig.Viewport.GuiEmbedSubwindows = true;
                var mediaAsk = Main.BuildMediaAsk(strings);
                shell.AddChild(mediaAsk);
                Main.ShowMediaAsk(mediaAsk, strings, "video.example.org");
                askShown = mediaAsk;
                break;
            case "music-refused-localaddress":   // the word about parcel music from the person's own network, with the switch off
            case "music-refused-localstopped":   // and after the switch was turned off
                rig.Viewport.GuiEmbedSubwindows = true;
                var musicRefusal = Main.BuildMediaRefusal(strings);
                shell.AddChild(musicRefusal);
                Main.ShowMusicRefusalBox(musicRefusal, strings, string.Join(".", 192, 168, 1, 20), scene == "music-refused-localstopped");
                askShown = musicRefusal;
                break;
            case "music-refused-broken":   // the word about a stream stopped as broken or too large: the same box, words and width the viewer sets
                rig.Viewport.GuiEmbedSubwindows = true;
                var brokenMusic = Main.BuildMediaRefusal(strings);
                shell.AddChild(brokenMusic);
                brokenMusic.Title = strings.Get("music.ask.title");
                brokenMusic.DialogText = strings.Get("music.stopped.broken", "radio.example.org");
                Main.PopupQuestion(brokenMusic, 460);
                askShown = brokenMusic;
                break;
            case "music-refused-format":   // the word about a stream in a format the viewer cannot play
                rig.Viewport.GuiEmbedSubwindows = true;
                var formatMusic = Main.BuildMediaRefusal(strings);
                shell.AddChild(formatMusic);
                formatMusic.Title = strings.Get("music.ask.title");
                formatMusic.DialogText = strings.Get("music.stopped.format", "radio.example.org");
                Main.PopupQuestion(formatMusic, 460);
                askShown = formatMusic;
                break;
            case "media-refused":   // the word about an https address whose certificate did not pass the checks
            case "media-refused-downgrade":   // and about an https address that sent the viewer on to plain http on the same site
            case "media-refused-notvideo":   // and about an address whose site did not say it is a video
            case "media-refused-erroranswer":   // and about an address whose site answered with an error
            case "media-refused-localaddress":   // and about an address on the person's own network, with the switch off
            case "media-refused-localstopped":   // and about one that was stopped when the switch was turned off
                rig.Viewport.GuiEmbedSubwindows = true;
                var mediaRefusal = Main.BuildMediaRefusal(strings);
                shell.AddChild(mediaRefusal);
                Main.ShowMediaRefusal(mediaRefusal, strings,
                    scene.StartsWith("media-refused-downgrade", StringComparison.Ordinal) ? Viewer.Core.Media.Video.VideoAddressKind.Downgrade
                    : scene.StartsWith("media-refused-notvideo", StringComparison.Ordinal) ? Viewer.Core.Media.Video.VideoAddressKind.NotVideo
                    : scene.StartsWith("media-refused-erroranswer", StringComparison.Ordinal) ? Viewer.Core.Media.Video.VideoAddressKind.ErrorAnswer
                    : scene.StartsWith("media-refused-localaddress", StringComparison.Ordinal) ? Viewer.Core.Media.Video.VideoAddressKind.LocalAddress
                    : scene.StartsWith("media-refused-localstopped", StringComparison.Ordinal) ? Viewer.Core.Media.Video.VideoAddressKind.LocalStopped
                    : Viewer.Core.Media.Video.VideoAddressKind.Certificate,
                    scene.StartsWith("media-refused-local", StringComparison.Ordinal) ? "http://" + string.Join(".", 192, 168, 1, 20) + "/clip.mp4" :
                    scene.StartsWith("media-refused-notvideo", StringComparison.Ordinal) || scene.StartsWith("media-refused-erroranswer", StringComparison.Ordinal) ? "https://video.example.org/stream" : "https://video.example.org/clip.mp4");
                askShown = mediaRefusal;
                break;
            case "media-hint":   // the note beside the pointer over a face that has media, before it was started
            case "media-hint-stop":   // and over one that plays
                var hint = new MediaHint();
                shell.MainView.AddChild(hint);
                hint.ShowAt(strings.Get(scene == "media-hint" ? "media.hint.play" : "media.hint.stop"), new Vector2(420, 260), shell.MainView.Size);
                break;
            case "media-hint-pack":   // over a face with video while the video pack is not there
                var packHint = new MediaHint();
                shell.MainView.AddChild(packHint);
                packHint.ShowAt(strings.Get("media.hint.getpack"), new Vector2(420, 260), shell.MainView.Size);
                break;
            case "media-note-novideo":   // a click where the built-in list has a video pack for other systems only
            case "media-note-packbusy":   // a click while the pack downloads
            case "media-note-noplayer":   // a click where the pack is there and the program that plays video is not
            case "media-note-refused":   // and where Windows would not start that program with reduced rights
                rig.Viewport.GuiEmbedSubwindows = true;
                var packNote = Main.BuildMediaRefusal(strings);
                shell.AddChild(packNote);
                Main.ShowMediaNote(packNote, strings, scene.Replace("media-note-", "media.note.", StringComparison.Ordinal), 0);
                askShown = packNote;
                break;
            case "media-note-full":   // the word when a click would be the fifth face
            case "media-note-off":   // and when media is switched off
                rig.Viewport.GuiEmbedSubwindows = true;
                var mediaNote = Main.BuildMediaRefusal(strings);
                shell.AddChild(mediaNote);
                Main.ShowMediaNote(mediaNote, strings, scene == "media-note-full" ? "media.note.full" : "media.note.off", Viewer.Core.Media.Helper.MediaSurfacePlan.MaxFaces);
                askShown = mediaNote;
                break;
            case "pack-ask":   // the question before a pack's download, built and shown as the viewer does it
                rig.Viewport.GuiEmbedSubwindows = true;
                var packAsk = Main.BuildPackAsk(strings);
                shell.AddChild(packAsk);
                Main.ShowPackQuestion(packAsk, strings, "video", 52_000_000, "downloads.example.org");
                askShown = packAsk;
                break;
            case "pack-failed":   // the word after a download that did not end well (the longer of its two texts)
                rig.Viewport.GuiEmbedSubwindows = true;
                var packDone = Main.BuildPackDone(strings);
                shell.AddChild(packDone);
                Main.ShowPackDone(packDone, strings, "web", "failed");
                askShown = packDone;
                break;
            case "pack-mismatch":   // the word after a download whose size or hash was not the listed one
                rig.Viewport.GuiEmbedSubwindows = true;
                var packMismatch = Main.BuildPackDone(strings);
                shell.AddChild(packMismatch);
                Main.ShowPackDone(packMismatch, strings, "video", "mismatch");
                askShown = packMismatch;
                break;
            case "gestures-used":
                ExampleGestureListUsed(shell);
                break;
            case "scriptqueue":
                ExampleScriptQueue(shell, strings);
                break;
            case "scriptdialog":
            case "permission":
                ScriptPanel(shell, strings, scene == "permission");
                break;
            default:
                var chat = ChatFeature.Install(shell, settings);
                var peoplePanel = PeopleFeature.Install(shell, settings, chat.Conversations);
                if (scene == "people")
                    peoplePanel.Tabs.CurrentTab = 1;   // this picture checks the friends list; the window opens on Nearby
                if (scene == "people-rows")
                {
                    peoplePanel.Nearby.Source = () =>
                    [
                        (new Viewer.Core.Social.NearbyAvatar(Guid.Parse("00000000-0000-0000-0000-00000000000a"), 4.2f, false), "Test User"),
                        (new Viewer.Core.Social.NearbyAvatar(Guid.Parse("00000000-0000-0000-0000-00000000000b"), 37.5f, false), "Example Resident With A Long Name"),
                        (new Viewer.Core.Social.NearbyAvatar(Guid.Parse("00000000-0000-0000-0000-00000000000c"), 112.0f, true), "Another Example"),
                    ];
                    peoplePanel.Nearby.Refresh();
                }
                var inventoryPanel = InventoryFeature.Install(shell);
                if (scene is "inventory" or "newmenu")
                    ExampleInventoryDrag(inventoryPanel, dragCue: scene == "inventory");
                if (scene == "inventory-notattached")
                    ExampleInventoryNotAttached(inventoryPanel);
                if (scene == "newmenu")
                {
                    newMenuOf = inventoryPanel;
                    rig.Viewport.GuiEmbedSubwindows = true;   // the menus are drawn inside the picture
                }
                OutfitFeature.Install(shell);
                if (scene == "itemproperties")
                    ExampleItemProperties(shell);
                var appearancePanel = AppearanceFeature.Install(shell, redrawGapMs: 0);
                if (scene.StartsWith("appearance", StringComparison.Ordinal))
                    await ExampleAppearance(appearancePanel, scene);
                var travelShown = TravelFeature.Install(shell, settings);
                if (scene.StartsWith("places", StringComparison.Ordinal))
                {
                    travelShown.Places.Tabs.CurrentTab = scene is "places-history" or "places-emptyhistory" ? PlacesPanel.HistoryTab : PlacesPanel.LandmarksTab;
                    ExamplePlaces(travelShown.Places, full: scene is "places" or "places-history");
                }
                var noticePanels = NotificationFeature.Install(shell);
                var interactPanels = InteractFeature.Install(shell);
                PersonalLightingFeature.Install(shell, new Viewer.Core.World.PersonalLighting(), () => null);
                if (scene.StartsWith("build", StringComparison.Ordinal) || scene is "colourpicker" or "texturepicker" or "gridoptions" or "media-settings")
                {
                    var buildEdit = ExampleBuild(shell, strings, scene, p => contentsPanel = p);
                    if (scene == "media-settings")
                        contentsPanel?.TextureTab.AttachPickers(shell);   // makes the media settings window, opened below
                    if (scene == "colourpicker")
                        ColourPickerWindow.Install(shell).Open(new ColourRequest("edit.picker.colour.title", new UiColour(0.8f, 0.3f, 0.2f), false, _ => { }));
                    else if (scene == "texturepicker")
                        texturePickers = ExampleTexturePicker(shell, strings, buildEdit);
                    else if (scene == "gridoptions")
                        ExampleGridOptions(shell, strings, buildEdit);
                    else if (scene == "build-contents")
                        rig.Viewport.GuiEmbedSubwindows = true;   // the right-click menu is drawn inside the picture
                }
                if (scene is "addons" or "addon-rlv" || scene.StartsWith("addon-ao", StringComparison.Ordinal))
                    ExampleAddons(shell, strings, scene);
                if (scene.StartsWith("upload-", StringComparison.Ordinal))
                    riggedShown = ExampleUploads(shell, scene);
                if (scene == "takefolder")
                    takeFolder = ExampleTakeFolder(shell, strings);
                if (scene is "objectcontents" or "buy")
                    ExampleTrade(interactPanels, shell, scene);
                if (scene == "objectinfo")
                    ExampleObjectInfo(noticePanels, shell);
                if (scene is "notice-attach" or "confirm-replace")
                {
                    // "notice-attach": the word when the region did not put an object on; "confirm-replace": Attach To on a point in use
                    var hub = new Viewer.Shell.Notifications.NotificationHub(i => new ActionResult(ActionStatus.Sent, 1), () => 0, () => "Test User");
                    noticePanels.Toasts.Bind(hub);
                    hub.Model.Post(scene == "notice-attach"
                        ? Main.AttachmentNotice(strings, new(Guid.Empty, "Example Jacket with a rather long name", false))
                        : Viewer.Shell.Notifications.Confirmations.ReplaceAttachment(() => { }));
                }
                var prefs = PreferencesFeature.Install(shell, settings, () => 0, () => false);
                if (videoPackState is not null)
                    prefs.VideoPack = new VideoPackPrefs(() => ExampleVideoPack(videoPackState), () => { }, () => true);
                if (scene.StartsWith("preferences", StringComparison.Ordinal))
                {
                    // "preferences" is the Interface page's first tab; then "preferences-<category>" or "preferences-<category>-<tab>"
                    var parts = scene.Split('-');
                    string category = parts.Length == 1 ? "interface" : parts[1];
                    prefs.ShowCategory(category, parts.Length > 2 ? parts[2] : PreferenceTabs.Of(category)[0]);
                }
                if (scene.StartsWith("commandlist", StringComparison.Ordinal))
                    ExampleCommandList(shell, settings, prefs, scene);
                if (scene.StartsWith("hover", StringComparison.Ordinal))
                    hoverShown = HoverHeightFeature.Install(shell);
                if (scene is "camera" or "camera-position")
                    cameraShown = ExampleCameraControls(shell, settings);
                open = scene switch
                {
                    "inworld" => "",
                    "inventory" or "newmenu" or "inventory-notattached" or "inventory-emptytrash" => InventoryFeature.FloaterId,
                    "itemproperties" => ItemPropertiesFeature.FloaterId,
                    "outfits" => OutfitFeature.FloaterId,
                    "people" or "people-nearby" or "people-rows" => PeopleFeature.PeopleId,
                    "hover" or "hover-off" => HoverHeightFeature.FloaterId,
                    "places" or "places-history" or "places-empty" or "places-emptyhistory" => PlacesFeature.FloaterId,
                    "camera" or "camera-position" => CameraControlsFeature.FloaterId,
                    "conversations" => ChatFeature.ConversationsId,
                    "map" => TravelFeature.MapId,
                    "minimap" => TravelFeature.MiniMapId,
                    "teleport" => TravelFeature.TeleportId,
                    "notifications" => NotificationFeature.ListId,
                    "appearance" or "appearance-shape" or "appearance-shirt" => AppearanceFeature.FloaterId,
                    "inspect" => InteractFeature.InspectId,
                    "land" => InteractFeature.LandId,
                    "personal" => PersonalLightingFeature.FloaterId,
                    "media-settings" => MediaSettingsWindow.FloaterId,
                    "build" or "build-look" or "build-media" or "build-placement" or "build-search" or "build-contents" or "build-create" or "build-object" or "build-features" or "build-arrange" => EditPanel.FloaterId,
                    "colourpicker" or "texturepicker" or "gridoptions" or "takefolder" or "objectcontents" or "buy" or "objectinfo" or "addons" or "addon-ao" or "addon-rlv" => "",
                    _ when scene.StartsWith("addon-ao", StringComparison.Ordinal) => "",
                    "upload-image" => BuildFeature.ImageFloaterId,
                    "upload-bulk" => BuildFeature.BulkFloaterId,
                    "upload-model" or "upload-model-textures" or "upload-model-refused" or "upload-model-pictures-over" or "upload-model-parts" => ModelFeature.ModelFloaterId,
                    "upload-model-rig-ok" or "upload-model-rig-warn" or "upload-model-rig-refused" or "upload-model-rig-avatar" => ModelFeature.ModelFloaterId,
                    "upload-bulk-models" => ModelFeature.BulkModelsFloaterId,
                    "about" => ShellController.AboutFloaterId,
                    "licences" => ShellController.LicencesFloaterId,
                    "commandlist" or "commandlist-search" or "commandlist-setting" => "",
                    "notice-attach" or "confirm-replace" => "",
                    _ => PreferencesFeature.FloaterId,
                };
                break;
        }
        if (scene.StartsWith("commandlist", StringComparison.Ordinal))
        {
            shell.ShowWorldRows(true);
            shell.SetConnected(true);
            shell.SetBrand(ExampleBranding().Name);
            shell.SetLocation(new LocationParts(null, "Example Region", "128, 128, 30"));
            await Frames(2);
            shell.PlaceCommandList();
        }
        if (scene == "inworld")
        {
            shell.ShowWorldRows(true);
            shell.SetConnected(true);
            shell.SetBrand(ExampleBranding().Name);
            shell.SetLocation(new LocationParts(null, "Example Region", "128, 128, 30"));
            Dock.PulseEnabled = false;   // the unread notices make the Notices button pulse on the wall clock; a picture must not depend on when it is taken
            shell.SetUnread(3);
            shell.Shell.Floaters.Open(ChatFeature.NearbyId);
            shell.Shell.Floaters.Open(PeopleFeature.PeopleId);
            shell.Shell.Floaters.Open(PreferencesFeature.FloaterId);
        }
        else if (open.Length > 0)
            shell.Shell.Floaters.Open(open);
        if (riggedShown is not null)
            await ExampleRiggedWindow(shell, riggedShown, scene, rig.Texture);
        if (scene == "camera-position")
        {
            await Frames(4);
            cameraShown?.PreciseButton.EmitSignal(BaseButton.SignalName.Pressed);   // the person's click on "Use precise controls"
        }
        await Frames(10);
        if (scene == "inventory-emptytrash")
        {
            var trashPanel = shell.FindChildren("*", "", true, false).OfType<InventoryPanel>().First();
            ExampleEmptyTrash(trashPanel);
            await Frames(4);
            if (!trashPanel.ConfirmBar.Visible || !trashPanel.ConfirmNo.HasFocus())
                _failures.Add($"{scene}@{pct}: the question is not up with Cancel focused: {trashPanel.NoticeLabel.Text}");
        }
        if (hoverShown is not null)
        {
            // an example height in a region that takes it; "hover-off" is a region that does not, where each greyed control says why
            bool takes = scene != "hover-off";
            hoverShown.ShowHeight(takes ? 0.25f : 0f);
            hoverShown.ShowSupport(takes);
            await Frames(4);
            string why = strings.Get("hover.unsupported");
            if (!takes && (hoverShown.Slider.TooltipText != why || hoverShown.Entry.GetLineEdit().TooltipText != why))
                _failures.Add("hover-off: a greyed hover height control has no tooltip saying why");
            // --tr-hover-message: the picture shows a typed word's message, at the left end; its words must all stand inside the window
            if (takes && OS.GetCmdlineUserArgs().Contains("--tr-hover-message"))
            {
                hoverShown.ShowHeight(-2f);
                hoverShown.ShowNotANumber();
                await Frames(4);
                var said = (Label)hoverShown.FindChild("hover_status", true, false);
                if (!said.IsVisibleInTree() || said.GetVisibleLineCount() < said.GetLineCount()
                    || !shell.Frames[HoverHeightFeature.FloaterId].GetGlobalRect().Encloses(said.GetGlobalRect()))
                    _failures.Add("hover: the message does not stand wholly inside the window");
            }
        }
        if (sitesView && shell.FindChild("sites_section", true, false) is Control sitesSection)
        {
            Node? sitesUp = sitesSection;
            while (sitesUp is not null and not ScrollContainer)
                sitesUp = sitesUp.GetParent();
            if (sitesUp is not ScrollContainer sitesScroll)
                _failures.Add("media-settings-sites: the window's scrolling content is not found");
            else
                sitesScroll.ScrollVertical = (int)(sitesSection.GetGlobalRect().Position.Y - sitesScroll.GetGlobalRect().Position.Y + sitesScroll.ScrollVertical - 6);
            await Frames(4);
        }
        if (newMenuOf is not null)
        {
            newMenuOf.ShowNewMenu(clothing: true);   // the + menu with New Clothes open
            await Frames(10);
        }
        if (texturePickers is not null)
        {
            texturePickers.Items.List.Select(2);   // a row chosen once the list has filled
            await Frames(4);
        }
        if (takeFolder is not null)
        {
            takeFolder.List.Select(1);
            await Frames(4);
        }
        if (scene == "build-contents" && contentsPanel is not null)
        {
            contentsPanel.ContentTab.OpenMenuOnRow(1);   // the right-click menu on the second row (the notecard): its entries are read by the layout check
            await Frames(10);
            contentsPanel.ContentTab.CloseMenu();   // the picture shows the list without the menu over the row ends, where a long name must end in an ellipsis
            await Frames(4);
        }
        if (scene == "build-contents")
        {
            CheckBuildLayout(shell, scene, pct, contentsPanel);
        }
        if (scene.StartsWith("build", StringComparison.Ordinal) && scene != "build-contents")
            CheckBuildLayout(shell, scene, pct, contentsPanel);
        if (loginShown is not null && loginShown.ById["password"] is LineEdit field && loginShown.ById["reveal"] is Control eye)
        {
            // the field's text area ends where its face's right margin begins; the show button must start at or after it
            float textEnd = field.GetGlobalRect().End.X - field.GetThemeStylebox("normal").ContentMarginRight;
            float eyeStart = eye.GetGlobalRect().Position.X;
            _result["password_room"] = new { textEnd, eyeStart };
            if (textEnd > eyeStart + 0.5f)
                _failures.Add($"the password field's text runs under its show button: text to {textEnd:F1}, button from {eyeStart:F1}");
        }
        if (notecardShown is not null)
        {
            // every embedded item's link covers its whole name: each run the overlay draws is at least as wide as its text in the editor's font
            var editor = notecardShown.Editor;
            var font = editor.GetThemeFont("font");
            int size = editor.GetThemeFontSize("font_size");
            var runs = editor.LinkRuns();
            var found = new List<object>();
            foreach (var run in runs)
            {
                float textWidth = font.GetStringSize(run.Text, HorizontalAlignment.Left, -1, size).X;
                found.Add(new { text = run.Text, x = run.Row.Position.X, width = run.Row.Size.X, textWidth });
                if (run.Row.Size.X + 0.5f < textWidth)
                    _failures.Add($"the link over \"{run.Text}\" is {run.Row.Size.X:F1} px wide, its text {textWidth:F1} px: the name's end is not covered");
            }
            _result["item_links"] = found;
            if (runs.Count == 0)
                _failures.Add("the notecard shows no embedded item link");
        }
        if (askShown is not null)
            CheckQuestionFits(askShown, $"{scene}@{pct}");
        if (scene == "pack-ask" && askShown is ConfirmationDialog download && !download.GetCancelButton().HasFocus())
            _failures.Add($"{scene}@{pct}: Enter must not start a download: the refusing button does not have the focus");
        if (scene is "upload-model-textures" or "upload-model-refused" or "upload-model-pictures-over" or "upload-model-parts" || riggedShown is not null)
            UploadWindowShowsAll(shell, $"{scene}@{pct}");
        if (scene is "upload-model-pictures-over" or "upload-model-parts")
        {
            string key = scene == "upload-model-parts" ? Viewer.Core.Building.ModelWarnings.PartsLeftOut : Viewer.Core.Building.TextureReasons.OverTotal;
            string words = strings.Get(key).Split('(')[0].TrimEnd();
            string said = string.Join(" / ", shell.FindChildren("*", "", true, false).OfType<ModelUploadPanel>().SelectMany(p => p.Texts()));
            if (!said.Contains(words))
                _failures.Add($"{scene}@{pct}: the window does not say '{words}': {said}");
        }
        if (scene == "inventory-notattached")
        {
            var lines = new List<string>();
            foreach (var tree in shell.FindChildren("*", "", true, false).OfType<Tree>())
                for (var line = tree.GetRoot(); line is not null; line = line.GetNextInTree())
                    lines.Add(line.GetText(0));
            foreach (var key in new[] { "inventory.not_attached", "inventory.worn" })
                if (lines.Count(l => l.EndsWith(strings.Get(key), StringComparison.Ordinal)) != 1)
                    _failures.Add($"{scene}@{pct}: not exactly one line says '{strings.Get(key)}': {string.Join(" / ", lines)}");
        }
        if (scene == "upload-model-textures" && shell.FindChild("include_skin", true, false) is CheckBox { Visible: true })
            _failures.Add("upload-model-textures: an unrigged file offers skin weights");
        if (scene == "preferences-building-surface")
            TextureIdShowsInFull(shell, $"{scene}@{pct}");
        var img = rig.Texture.GetImage();
        img.Convert(Image.Format.Rgba8);
        if (scene.StartsWith("preferences-sound", StringComparison.Ordinal) && !wrongToken)
            SoundPageStandard(shell, scene.Split('-') is { Length: > 2 } soundParts ? soundParts[2] : "volume", pct, img);
        if (loginShown is not null)
            LinkUnderlines(loginShown, img, rig.Viewport.GetVisibleRect().Size);
        Directory.CreateDirectory(_out);
        img.SavePng(Path.Combine(_out, _tag + ".png"));
        if (System.Environment.GetEnvironmentVariable("NV_UI_CONTROLS") == "1")
            File.WriteAllLines(Path.Combine(_out, _tag + ".controls.tsv"), ControlList(shell));
        _result["ui"] = new { scene, look, wrongToken };
        if (golden is not null)
        {
            if (!Path.IsPathFullyQualified(golden) || !File.Exists(golden))
                _failures.Add("golden not found: " + Path.GetFileName(golden));
            else
            {
                var g = Image.LoadFromFile(golden);
                g.Convert(Image.Format.Rgba8);
                var diff = g.GetWidth() != picW || g.GetHeight() != picH
                    ? new DiffResult(false, g.GetWidth(), g.GetHeight(), 0, 0, 0, 0, "golden size differs")
                    : ImageDiff.Compare(img.GetData(), g.GetData(), picW, picH, 4, DiffTolerance.Ui);
                _result["diff"] = new Dictionary<string, object?>
                {
                    ["golden"] = Path.GetFileName(golden), ["pass"] = diff.Pass, ["differing"] = diff.Differing,
                    ["differing_fraction"] = diff.DifferingFraction, ["mean_abs_error"] = Math.Round(diff.MeanAbsError, 4),
                    ["max_channel_error"] = diff.MaxChannelError, ["tolerance"] = DiffTolerance.Ui, ["summary"] = diff.ToString(),
                };
                if (!diff.Pass)
                    _failures.Add("diff " + diff);
            }
        }
        if (hoverShown is not null && !wrongToken)
            await CheckHoverBehaviour(shell, hoverShown, rig.Viewport, strings, scene != "hover-off");   // after the picture: what a person does in the window
        if (scene == "media-settings" && !wrongToken && !sitesView)
            await MediaSettingsFit(shell, pct);   // after the picture: the buttons at the smallest, default and a larger window size
        shell.QueueFree();
        if (scene.StartsWith("upload-model-", StringComparison.Ordinal))
            await Frames(3);   // the model preview's mesh is freed with its window, before the run counts what is left
        Dock.PulseEnabled = true;   // off for the in-world scene only; the scenes after this one have it as the viewer does
        if (scene == "preferences" && !wrongToken)
        {
            await PreferencesFit(strings, tokens);
            await PreferencesLayout(strings, tokens);
        }
        if (scene is "script" or "notecard" or "appearance-shape" && !wrongToken)
            await UnsavedPromptFit(scene, strings, tokens);
        UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), 100);
        return _failures.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// The Preferences window's right margin, checked after the picture is taken (the picture does not change): on every page, at the
    /// interface sizes 100, 150 and 200 % (drawn as the window applies its content scale) and at window widths from the window's minimum
    /// to the widest the main view allows (every 40 px, plus the minimum, the default and the widest; one height), nothing seen in the window comes nearer its right border than the content is to its
    /// left border (the room between the border and the list of pages). What is seen is the control as its scroll areas cut it: a page
    /// wider than its place scrolls sideways inside that margin, while content that runs under the border fails.
    /// </summary>
    /// <summary>The login card's account links are drawn with their underline, on the picture itself: below each shown link's text there is a
    /// row whose pixels differ from the card's background across at least 80 percent of the link's width (a glyph row never covers that much).
    /// A scroll area that clips the underline away fails here.</summary>
    private void LinkUnderlines(LoginScreen login, Image img, Vector2 layoutSize)
    {
        float sx = img.GetWidth() / layoutSize.X, sy = img.GetHeight() / layoutSize.Y;
        var found = new List<object>();
        foreach (var name in new[] { "register", "forgot" })
        {
            if (login.FindChild(name, true, false) is not LinkButton link || !link.IsVisibleInTree())
                continue;
            var r = link.GetGlobalRect();
            int x0 = (int)MathF.Ceiling(r.Position.X * sx), x1 = (int)MathF.Floor(r.End.X * sx) - 1;
            int yTop = (int)MathF.Floor(r.Position.Y * sy), yEnd = Math.Min(img.GetHeight() - 1, (int)MathF.Ceiling(r.End.Y * sy) + 8);
            if (x1 <= x0 || yTop < 0 || yTop >= img.GetHeight())
                continue;
            var bg = img.GetPixel(Math.Max(0, x0 - 3), yTop);   // the card just left of the link, above its text
            var ink = link.GetThemeColor("font_color");
            float span = MathF.Max(0.15f, MathF.Abs(ink.R - bg.R) + MathF.Abs(ink.G - bg.G) + MathF.Abs(ink.B - bg.B));
            int width = x1 - x0 + 1, best = 0, bestRow = -1;
            for (int y = yTop + (int)(r.Size.Y * sy / 2); y <= yEnd; y++)
            {
                int count = 0;
                for (int x = x0; x <= x1; x++)
                {
                    var p = img.GetPixel(x, y);
                    if (MathF.Abs(p.R - bg.R) + MathF.Abs(p.G - bg.G) + MathF.Abs(p.B - bg.B) > span * 0.4f)
                        count++;
                }
                if (count > best) { best = count; bestRow = y; }
            }
            found.Add(new { name, rect = new[] { r.Position.X, r.Position.Y, r.End.X, r.End.Y }, width, best, row = bestRow });
            if (best < width * 0.8f)
                _failures.Add($"the {name} link is drawn without its underline: the fullest row below its text covers {best} of {width} px");
        }
        _result["link_underlines"] = found;
    }

    private async Task PreferencesFit(StringTable strings, ThemeTokens tokens)
    {
        const float slack = 0.5f;
        var problems = new List<string>();
        var table = new List<string>();
        int measured = 0;
        float worst = float.MaxValue;
        foreach (int pct in new[] { 100, 150, 200 })
        {
            float s = pct / 100f;
            UiTheme.Apply(tokens, pct);
            var rig = MakeRig(new Vector2I(UiWidth, UiHeight));
            rig.Viewport.Size2DOverride = new Vector2I((int)MathF.Round(UiWidth / s), (int)MathF.Round(UiHeight / s));
            rig.Viewport.Size2DOverrideStretch = true;
            var shell = new ShellRoot(new ShellController(strings, () => { })) { ScaleSink = _ => { }, FixedClockText = TestClockText };   // the override above stands in for the window's content scale
            rig.Viewport.AddChild(shell);
            var settings = new SettingsService(null);
            ThemeStore.Save(settings, "render", ThemeChoice.Default with { Preset = ThemePresets.Classic });
            var prefs = PreferencesFeature.Install(shell, settings, () => 0, () => false);
            var floaters = shell.Shell.Floaters;
            floaters.Open(PreferencesFeature.FloaterId);
            await Frames(8);
            Node? up = prefs;
            while (up is not null and not FloaterFrame)
                up = up.GetParent();
            if (up is not FloaterFrame frame || prefs.FindChild("categories_scroll", true, false) is not Control nav)
            {
                problems.Add($"at {pct} %: the Preferences window or its list of pages is not shown");
                rig.Viewport.QueueFree();
                continue;
            }
            var spec = floaters.SpecOf(PreferencesFeature.FloaterId)!;
            float minW = Math.Min(spec.MinSize.W, floaters.Bounds.W), maxW = floaters.Bounds.W;
            var widths = new SortedSet<float> { minW, maxW, Math.Clamp(spec.DefaultSize.W, minW, maxW) };
            for (float w = minW; w < maxW; w += 40)
                widths.Add(w);
            float height = floaters.RectOf(PreferencesFeature.FloaterId)?.H ?? spec.DefaultSize.H;
            foreach (float w in widths)
            {
                floaters.Move(PreferencesFeature.FloaterId, floaters.Bounds.X, floaters.Bounds.Y);
                floaters.Resize(PreferencesFeature.FloaterId, w, height);
                foreach (var (category, tab) in PreferencesPanel.Categories.SelectMany(c => PreferenceTabs.Of(c).Select(t => (c, t))))
                {
                    string page = category + "/" + tab;
                    prefs.ShowCategory(category, tab);
                    await Frames(3);
                    var box = frame.GetGlobalRect();
                    float left = nav.GetGlobalRect().Position.X - box.Position.X;
                    var under = new List<Control>();
                    var stack = new Stack<Node>();
                    stack.Push(prefs);
                    if (frame.FindChild("footer_pad", true, false) is { } footer)
                        stack.Push(footer);
                    while (stack.Count > 0)
                    {
                        var node = stack.Pop();
                        foreach (var child in node.GetChildren())
                            stack.Push(child);
                        if (node is Control { } c && c is not Container && c.IsVisibleInTree() && c.Size.X > 0)
                            under.Add(c);
                    }
                    // the control nearest the right border on this page, at this size
                    Control? nearest = null;
                    float nearestRight = float.MaxValue;
                    foreach (var c in under)
                    {
                        // what is seen of the control: a scroll area (or any control that clips) cuts it at its own edge
                        var seen = c.GetGlobalRect();
                        for (var a = c.GetParent() as Control; a is not null && a != frame; a = a.GetParent() as Control)
                            if (a.ClipContents)
                                seen = seen.Intersection(a.GetGlobalRect());
                        if (seen.Size.X <= 0 || seen.Size.Y <= 0)
                            continue;   // scrolled out of view
                        float right = box.End.X - seen.End.X;
                        measured++;
                        if (right < nearestRight)
                            (nearest, nearestRight) = (c, right);
                    }
                    if (nearest is null)
                        continue;
                    worst = Math.Min(worst, nearestRight - left);
                    string line = $"at {pct} %, window {box.Size.X:F0} px wide, page {page}: {nearest.Name} ({nearest.GetClass()}) ends {nearestRight:F1} px from the right border, the content starts {left:F1} px from the left one";
                    table.Add(line);
                    if (nearestRight < left - slack)
                        problems.Add(line);
                }
            }
            rig.Viewport.QueueFree();
            await Frames(2);
        }
        _result["preferences_fit"] = new { measured, worst_right_minus_left = worst, problems = problems.Count, nearest_per_page = table };
        foreach (var line in problems.Take(6))
            _failures.Add("preferences margin: " + line);
        if (problems.Count > 6)
            _failures.Add($"preferences margin: {problems.Count - 6} more (preferences_fit in the result)");
        if (measured == 0)
            _failures.Add("preferences margin: nothing measured");
    }

    /// <summary>
    /// The "Save changes?" question of the script and notecard editors and of the Appearance window (scene "appearance-shape", its Edit tab),
    /// checked after the picture is taken: at the interface sizes 100, 150 and 200 %, with the window at its minimum size and at its default
    /// size, the question is shown and its three buttons (Save, Don't Save, Cancel) are each wholly seen: inside the window, and not cut by
    /// any scroll area or clipping control between them and it.
    /// </summary>
    private async Task UnsavedPromptFit(string scene, StringTable strings, ThemeTokens tokens)
    {
        const float slack = 0.5f;
        var problems = new List<string>();
        var table = new List<string>();
        int measured = 0;
        bool appearance = scene == "appearance-shape";
        string kind = appearance ? "appearance" : scene;
        string[] buttonNames = appearance ? new[] { "unsaved_save", "unsaved_discard", "unsaved_cancel" } : new[] { "prompt_save", "prompt_dont_save", "prompt_cancel" };
        foreach (int pct in new[] { 100, 150, 200 })
        {
            float s = pct / 100f;
            UiTheme.Apply(tokens, pct);
            var rig = MakeRig(new Vector2I(UiWidth, UiHeight));
            rig.Viewport.Size2DOverride = new Vector2I((int)MathF.Round(UiWidth / s), (int)MathF.Round(UiHeight / s));
            rig.Viewport.Size2DOverrideStretch = true;
            var shell = new ShellRoot(new ShellController(strings, () => { })) { ScaleSink = _ => { }, FixedClockText = TestClockText };
            rig.Viewport.AddChild(shell);
            Control panel;
            if (appearance)
            {
                var appearancePanel = AppearanceFeature.Install(shell, redrawGapMs: 0);
                await AppearanceExample.Show(appearancePanel, scene, _ => new ActionResult(ActionStatus.Failed, 0, "failed"));   // the shape open on the Edit tab with a slider moved: unsaved changes; the grid refuses a save
                shell.Shell.Floaters.Open(AppearanceFeature.FloaterId);
                panel = appearancePanel;
            }
            else
                panel = scene == "script" ? ExampleScript(shell, "script") : ExampleNotecard(shell, false)!;
            var floaters = shell.Shell.Floaters;
            string id = floaters.OpenFloaters[0].Id;
            await Frames(8);
            Node? up = panel;
            while (up is not null and not FloaterFrame)
                up = up.GetParent();
            if (up is not FloaterFrame frame || panel.FindChild(appearance ? "unsaved_prompt" : "unsaved", true, false) is not Control question)
            {
                problems.Add($"{kind} at {pct} %: the editor window or its question is not found");
                rig.Viewport.QueueFree();
                continue;
            }
            question.Visible = true;   // what the editors' close guard does when there are unsaved changes
            var spec = floaters.SpecOf(id)!;
            foreach (var (label, w, h) in new[] { ("minimum", spec.MinSize.W, spec.MinSize.H), ("default", spec.DefaultSize.W, spec.DefaultSize.H) })
            {
                floaters.Move(id, floaters.Bounds.X, floaters.Bounds.Y);
                floaters.Resize(id, w, h);
                await Frames(4);
                var box = frame.GetGlobalRect();
                // a save that fails while the question shows: its reason must be seen in the window, and the answers stay whole
                string? reasonWanted = null;
                if (appearance)
                {
                    ((AppearancePanel)panel).PromptSave.EmitSignal(BaseButton.SignalName.Pressed);
                    await Frames(4);   // the window shows the model's state on its next frames
                    reasonWanted = ((AppearancePanel)panel).StatusLabel.Text;
                }
                else if (panel is ScriptEditorPanel scriptPanel)
                {
                    scriptPanel.ShowAnswer(Viewer.Core.Inventory.ScriptSaveResult.Of(Viewer.Core.Inventory.ScriptSaveStatus.Failed, "failed"));
                    reasonWanted = scriptPanel.StatusLabel.Text;
                }
                else if (panel is NotecardPanel notecardPanel)
                {
                    notecardPanel.ShowAnswer(Viewer.Core.Inventory.NotecardSaveResult.Of(Viewer.Core.Inventory.NotecardSaveStatus.Failed, "failed"));
                    reasonWanted = notecardPanel.StatusLabel.Text;
                }
                await Frames(4);
                if (!question.Visible)
                    problems.Add($"{kind} at {pct} %, window {label}: the question went away after the failed save");
                if (string.IsNullOrEmpty(reasonWanted))
                    problems.Add($"{kind} at {pct} %, window {label}: the failed save left no reason text");
                else
                {
                    measured++;
                    var reasonLabel = panel.FindChild("unsaved_reason", true, false) as Label;
                    if (reasonLabel is null || !reasonLabel.IsVisibleInTree() || reasonLabel.Text != reasonWanted)
                        problems.Add($"{kind} at {pct} %, window {label}: the reason \"{reasonWanted}\" is not shown with the question (shown: \"{reasonLabel?.Text}\", visible {reasonLabel?.IsVisibleInTree()})");
                    else
                    {
                        var seenReason = reasonLabel.GetGlobalRect();
                        for (var a = reasonLabel.GetParent() as Control; a is not null && a != frame; a = a.GetParent() as Control)
                            if (a.ClipContents)
                                seenReason = seenReason.Intersection(a.GetGlobalRect());
                        seenReason = seenReason.Intersection(box);
                        if (seenReason.Size.X < reasonLabel.GetGlobalRect().Size.X - slack || seenReason.Size.Y < reasonLabel.GetGlobalRect().Size.Y - slack)
                            problems.Add($"{kind} at {pct} %, window {label}: the reason is cut off ({reasonLabel.GetGlobalRect()} seen as {seenReason})");
                    }
                }
                foreach (var name in buttonNames)
                {
                    if (panel.FindChild(name, true, false) is not Control button || !button.IsVisibleInTree())
                    {
                        problems.Add($"{kind} at {pct} %, window {label}: the button {name} is not shown");
                        continue;
                    }
                    var whole = button.GetGlobalRect();
                    var seen = whole;
                    for (var a = button.GetParent() as Control; a is not null && a != frame; a = a.GetParent() as Control)
                        if (a.ClipContents)
                            seen = seen.Intersection(a.GetGlobalRect());
                    seen = seen.Intersection(box);
                    measured++;
                    string line = $"{kind} at {pct} %, window {label} ({box.Size.X:F0} x {box.Size.Y:F0} px): {name} height {whole.Size.Y:F0} is seen as {seen.Size.Y:F0}; {name} {whole} is seen as {seen}, window {box}";
                    table.Add(line);
                    if (seen.Size.X < whole.Size.X - slack || seen.Size.Y < whole.Size.Y - slack)
                        problems.Add(line);
                }
            }
            rig.Viewport.QueueFree();
            await Frames(2);
        }
        _result["unsaved_prompt_fit_" + kind] = new { measured, problems = problems.Count, buttons = table };
        foreach (var line in problems.Take(6))
            _failures.Add("save-changes question: " + line);
        if (problems.Count > 6)
            _failures.Add($"save-changes question: {problems.Count - 6} more (unsaved_prompt_fit_{kind} in the result)");
        if (measured == 0)
            _failures.Add("save-changes question: nothing measured");
    }

    /// <summary>
    /// The command list in the world frame: "commandlist", the field empty with three recent picks; "commandlist-search", a search for
    /// "about land"; "commandlist-setting", a search for "draw distance" (a setting result). The About Land command is wired as the viewer
    /// wires it in the world.
    /// </summary>
    private static void ExampleCommandList(ShellRoot shell, SettingsService settings, PreferencesPanel prefs, string scene)
    {
        var s = shell.Shell;
        s.Commands.Register("floater.about_land", () => s.Floaters.Open(InteractFeature.LandId));
        settings.SetText(CommandRecents.Key, string.Join('\n', "menu:world.about_land", "pref:draw_distance", "menu:content.inventory"));
        var window = CommandListFeature.Install(shell, settings, prefs);
        window.Open();
        if (scene == "commandlist-search")
            window.Type("about land");
        else if (scene == "commandlist-setting")
            window.Type("draw distance");
    }

    /// <summary>A grid's branding made of reserved example values.</summary>
    private static GridBranding ExampleBranding() => GridBranding.None with
    {
        Name = "Example Grid", Tagline = "A grid for examples",
        News = [new NewsItem("Opening night", "Come to the plaza at noon."), new NewsItem("Maintenance", "A short break on Sunday.")],
        Register = new Uri("https://grid.example.org/register"), ForgotPassword = new Uri("https://grid.example.org/forgot"),
    };

    /// <summary>A script dialog or a permission request, built as the toast view builds it.</summary>
    private static void ScriptPanel(ShellRoot shell, StringTable strings, bool permission)
    {
        var model = new Viewer.Shell.Notifications.NotificationModel(() => 0);
        var prompts = new ScriptPrompts(model, i => new ActionResult(ActionStatus.Sent, 1), () => 0, () => "Test User");
        var task = Guid.Parse("0a1b2c3d-0000-4000-8000-0000000000a1");
        if (permission)
            prompts.Receive(new ScriptPermissionRequested(null, task, Guid.Parse("0a1b2c3d-0000-4000-8000-0000000000a2"), "Example Vendor", "Example Owner", 4 | 16));
        else
            prompts.Receive(new ScriptDialogReceived(null, task, Guid.Empty, "Example Vendor", "Example Owner", false,
                new MessageBody("Choose one of the options below.", MessageChannel.LocalChat), 7, ["Yes", "No", "Maybe"]));
        var panel = NotificationView.Build(model.List[0], strings, UiTheme.Spec, (_, _, _) => { }, id => { });
        panel.Position = new Vector2(240, 160);
        shell.MainView.AddChild(panel);
        ReverieRestyle.Apply(panel);   // as the toast stack restyles every notice it shows
    }

    /// <summary>Every control shown, one line each: its path, engine class, text, disabled and theme variation (the before and after
    /// lists of a restyle: the same lines but for the variation column).</summary>
    private static IEnumerable<string> ControlList(Node root)
    {
        yield return "path\tclass\ttext\tdisabled\tvariation";
        var stack = new Stack<Node>();
        stack.Push(root);
        var lines = new List<string>();
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            foreach (var child in node.GetChildren())
                stack.Push(child);
            if (node is not Control { } c || !c.IsVisibleInTree())
                continue;
            string text = c switch { Button b => b.Text, Label l => l.Text, LineEdit e => e.Text, _ => "" };
            bool disabled = c is BaseButton { Disabled: true } || c is LineEdit { Editable: false };
            lines.Add(string.Join('\t', root.GetPathTo(c).ToString(), c.GetClass(), text.Replace('\t', ' ').Replace('\n', ' '), disabled ? "disabled" : "", c.ThemeTypeVariation.ToString()));
        }
        lines.Sort(StringComparer.Ordinal);
        foreach (var line in lines)
            yield return line;
    }

    /// <summary>A two-colour vertical blend: sky over ground.</summary>
    private static Texture2D Backdrop()
    {
        var gradient = new Gradient();
        gradient.SetColor(0, ShellTheme.C(UiTheme.Tokens.Bar).Lerp(ShellTheme.C(UiTheme.Tokens.Accent), 0.35f));
        gradient.SetColor(1, ShellTheme.C(UiTheme.Tokens.Input));
        return new GradientTexture2D { Gradient = gradient, Width = 4, Height = 64, FillFrom = new Vector2(0, 0), FillTo = new Vector2(0, 1) };
    }
}
