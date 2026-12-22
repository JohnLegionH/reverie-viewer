// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Shell;
using Viewer.Shell.Build;

namespace Viewer.Godot;

public partial class TestRender
{
    private static readonly string[] BuildTabNames = ["general", "object", "features", "texture", "content", "arrange"];

    /// <summary>The controls the Build window had as one column of sections: every one must still exist.</summary>
    private static readonly string[] OldBuildControls =
    [
        "build_search", "selection_counts", "search_status", "tool_focus", "tool_move", "tool_edit", "tool_create", "manip_move", "manip_rotate", "manip_scale", "manip_face", "undo", "redo",
        "keep_tool", "copy_selection", "copy_centers", "copy_rotates", "create_shapes", "hint", "card_name", "card_picked", "card_owner", "land_impact", "status",
        "position_x", "position_y", "position_z", "size_x", "size_y", "size_z", "rotation_x", "rotation_y", "rotation_z",
        "copy_position", "paste_position", "copy_size", "paste_size", "copy_rotation", "paste_rotation", "copy_all", "paste_all", "copy_params", "paste_params",
        "snap", "snap_objects", "stretch_both", "stretch_textures", "pivot_mode", "pivot_offset_x", "pivot_offset_y", "pivot_offset_z", "pivot_unit",
        "align_axis", "align_target", "align_min", "align_centre", "align_max", "distribute_axis", "distribute_centres", "distribute_gaps", "mirror_axis", "mirror_plane", "mirror", "mirror_copy", "mirror_notice_ok",
        "prim_type", "hollow_shape", "path_cut_a", "path_cut_b", "hollow_a", "twist_a", "twist_b", "taper_a", "taper_b", "top_shear_a", "top_shear_b", "slice_a", "slice_b", "dimple_a", "dimple_b",
        "profile_cut_a", "profile_cut_b", "hole_size_a", "hole_size_b", "radius_a", "revolutions_a", "skew_a",
        "texture_name", "texture_choose", "colour", "transparency", "glow", "fullbright", "mapping", "scale_u", "scale_v", "per_metre", "texture_rotation", "offset_u", "offset_v", "faces_refusal", "align",
        "face_copy", "face_paste", "media_name", "media_add", "media_edit", "media_remove", "media_note", "material_name", "material_choose", "material_remove",
        "pbr_scale_u", "pbr_scale_v", "pbr_offset_u", "pbr_offset_v", "pbr_rotation",
        "name", "description", "creator", "owner", "share_group", "anyone_move", "anyone_copy", "next_modify", "next_copy", "next_transfer", "for_sale", "sale_price", "sale_type", "click_action",
        "locked", "physical", "temporary", "phantom", "linked", "link", "unlink", "owned_only",
        "flexible", "softness", "flex_gravity", "drag", "wind", "tension", "force_x", "force_y", "force_z", "light", "light_colour", "light_texture", "light_texture_choose", "light_texture_none",
        "intensity", "fov", "light_radius", "focus", "falloff", "ambiance", "shape_type", "feat_material", "physics_gravity", "friction", "density", "restitution",
        "new_script", "contents", "content_buttons", "content_status", "content_hint",
    ];

    /// <summary>
    /// --tr-buildtabs: the Build window opened in views of 1920x1009, 2560x1369 and 1200x660 units, for a box, a sphere and a torus and
    /// with the Create tool: every control of the earlier window exists; on every tab (and each of the Texture tab's three groups) every
    /// shown control is wholly in view with nothing to scroll; and a search for each row's name shows its tab with the row on it.
    /// </summary>
    private async Task<int> BuildTabsRun()
    {
        var strings = StringTable.English();
        var heights = new Dictionary<string, float>();
        UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), 100);
        var unfound = BuildLayout.Rows.ToDictionary(r => r.Id);
        foreach (var (w, h) in new[] { (1920, 1009), (2560, 1369), (1200, 660) })
            foreach (var scene in new[] { "build", "build-sphere", "build-torus", "build-create", "build-contents" })
            {
                string tag = $"{scene}@{w}x{h}";
                var rig = MakeRig(new Vector2I(w, h));
                var shell = new ShellRoot(new ShellController(strings, () => { })) { FixedClockText = TestClockText };
                rig.Viewport.AddChild(shell);
                EditPanel? panel = null;
                ExampleBuild(shell, strings, scene, p => panel = p);
                shell.Shell.Floaters.Open(EditPanel.FloaterId);
                await Frames(8);
                FloaterFrame? frame = null;
                for (Node? n = panel!.GetParent(); n is not null && frame is null; n = n.GetParent())
                    frame = n as FloaterFrame;
                if (frame!.Size.X > 360.5f)
                    _failures.Add($"{tag}: the window is {frame.Size.X:F0} units wide");
                foreach (var name in OldBuildControls)
                    if (panel.FindChild(name, true, false) is null)
                        _failures.Add($"{tag}: the control '{name}' of the earlier window does not exist");
                foreach (var tab in BuildTabNames)
                {
                    if (panel.FindChild("tab_" + tab, true, false) is not Button button)
                    {
                        _failures.Add($"{tag}: no tab button '{tab}'");
                        continue;
                    }
                    button.EmitSignal(BaseButton.SignalName.Pressed);
                    foreach (var mode in tab == "texture" ? new[] { "textures", "pbr", "media" } : [""])
                    {
                        if (mode.Length > 0)
                            (panel.FindChild("texmode_" + mode, true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
                        await Frames(6);
                        CheckAllInView(frame, panel, $"{tag} {tab} {mode}".TrimEnd(), heights);
                    }
                }
                if (scene == "build")
                    await CheckSwatch(panel, tag);
                if (h == 1009)
                    await CheckBuildSearch(panel, strings, unfound);
                if (h == 1009 && scene == "build-contents")
                    await CheckBuildResize(shell, frame, panel, tag, heights);
                shell.QueueFree();
                rig.Viewport.QueueFree();
                await Frames(2);
            }
        foreach (var row in unfound.Values)
            _failures.Add($"search '{strings.Get(row.LabelKey)}': the control of '{row.Id}' is not shown");
        _result["build_tab_heights"] = heights;
        GD.Print("build tab heights: " + string.Join(", ", heights.Select(kv => $"{kv.Key}={kv.Value:F0}")));
        foreach (var f in _failures)
            GD.Print("FAIL " + f);
        GD.Print($"build tabs: {_failures.Count} failures");
        return _failures.Count == 0 ? 0 : 1;
    }

    /// <summary>The face's picture is shown, and takes a texture dragged from the inventory and nothing else.</summary>
    private async Task CheckSwatch(EditPanel panel, string tag)
    {
        (panel.FindChild("tab_texture", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        (panel.FindChild("texmode_textures", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(6);
        static Variant Drag(int n) => Variant.From($"00000000-0000-4000-8000-{n:D12}");
        var texture = panel.FindChild("texture_choose", true, false) as AssetSwatch;
        var material = panel.FindChild("material_choose", true, false) as AssetSwatch;
        if (texture is null || material is null)
        {
            _failures.Add($"{tag}: the Texture tab has no picture for the texture or the material");
            return;
        }
        if (!texture.HasPicture)
            _failures.Add($"{tag}: the face's texture shows no picture");
        var taken = Guid.Empty;
        void Took(Guid asset) => taken = asset;
        texture.Dropped += Took;
        if (!texture._CanDropData(Vector2.Zero, Drag(20)))
            _failures.Add($"{tag}: the texture picture refuses a dragged texture");
        else
            texture._DropData(Vector2.Zero, Drag(20));
        texture.Dropped -= Took;
        if (taken != new Guid("00000000-0000-4000-8000-000000000030"))
            _failures.Add($"{tag}: the dropped texture's asset was {taken}");
        if (texture._CanDropData(Vector2.Zero, Drag(10)) || material._CanDropData(Vector2.Zero, Drag(20)))
            _failures.Add($"{tag}: a picture takes a drag that is not of its kind");
    }

    /// <summary>The window made larger: the fields get wider and the Contents list taller, and everything stays in view.</summary>
    private async Task CheckBuildResize(ShellRoot shell, FloaterFrame frame, EditPanel panel, string tag, Dictionary<string, float> heights)
    {
        async Task<(float Field, float List)> Measure()
        {
            (panel.FindChild("tab_general", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
            await Frames(6);
            float field = (panel.FindChild("name", true, false) as Control)!.Size.X;
            (panel.FindChild("tab_content", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
            await Frames(6);
            return (field, (panel.FindChild("contents", true, false) as Control)!.Size.Y);
        }
        var small = await Measure();
        shell.Shell.Floaters.Resize(EditPanel.FloaterId, 700, 900);
        await Frames(8);
        var large = await Measure();
        if (frame.Size.X < 699 || frame.Size.Y < 899)
            _failures.Add($"{tag}: resized to 700x900 the window is {frame.Size.X:F0}x{frame.Size.Y:F0}");
        if (large.Field < small.Field + 300)
            _failures.Add($"{tag}: the name field grew from {small.Field:F0} to {large.Field:F0} units");
        if (large.List < small.List + 200)
            _failures.Add($"{tag}: the Contents list grew from {small.List:F0} to {large.List:F0} units");
        foreach (var tab in BuildTabNames)
        {
            (panel.FindChild("tab_" + tab, true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
            await Frames(6);
            CheckAllInView(frame, panel, $"{tag} large {tab}", heights);
        }
    }

    private void CheckAllInView(FloaterFrame frame, EditPanel panel, string tag, Dictionary<string, float> heights)
    {
        var outer = frame.GetGlobalRect();
        foreach (var scroll in frame.FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>().Where(s => s.IsVisibleInTree()))
        {
            if (scroll.GetChildCount() == 0 || scroll.GetChildren().OfType<Control>().FirstOrDefault(c => c is not ScrollBar) is not { } content)
                continue;
            float need = content.GetCombinedMinimumSize().Y;
            if (scroll.Name.ToString().StartsWith("tabpage_", StringComparison.Ordinal))
                heights[tag] = Math.Max(heights.GetValueOrDefault(tag), need);
            if (need > scroll.Size.Y + 0.5f)
                _failures.Add($"{tag}: '{scroll.Name}' hides {need - scroll.Size.Y:F0} units ({need:F0} in {scroll.Size.Y:F0})");
        }
        foreach (var c in AllChildren(panel).OfType<Control>().Where(c => c.IsVisibleInTree() && c.Size.X > 0 && c.Size.Y > 0))
        {
            var r = c.GetGlobalRect();
            var view = outer;
            for (Node? n = c.GetParent(); n is not null && n != frame; n = n.GetParent())
                if (n is ScrollContainer sc)
                    view = view.Intersection(sc.GetGlobalRect());
            if (r.Position.Y < view.Position.Y - 0.5f || r.End.Y > view.End.Y + 0.5f || r.End.X > view.End.X + 0.5f || r.Position.X < view.Position.X - 0.5f)
                _failures.Add($"{tag}: '{c.Name}' is hidden ({r.Position.X:F0},{r.Position.Y:F0} {r.Size.X:F0}x{r.Size.Y:F0} in {view.Position.X:F0},{view.Position.Y:F0} {view.Size.X:F0}x{view.Size.Y:F0})");
            if (c is Button b && b.GetMinimumSize().X > b.Size.X + 0.5f)
                _failures.Add($"{tag}: button '{b.Name}' is shrunk: needs {b.GetMinimumSize().X:F0}, has {b.Size.X:F0}");
            if (c is Label l && l.Text.Length > 0 && l.AutowrapMode == TextServer.AutowrapMode.Off && l.TextOverrunBehavior == TextServer.OverrunBehavior.NoTrimming
                && l.GetThemeFont("font").GetStringSize(l.Text, HorizontalAlignment.Left, -1, l.GetThemeFontSize("font_size")).X > l.Size.X + 1f)
                _failures.Add($"{tag}: label '{l.Name}' is cut ('{l.Text}')");
        }
    }

    /// <summary>Searches for each row not found yet, then does what a person would: presses the row's tab (and the Texture tab's group).
    /// A row that only shows for some shapes or with the Create tool is found in one of the other scenes.</summary>
    private async Task CheckBuildSearch(EditPanel panel, StringTable strings, Dictionary<string, BuildRow> unfound)
    {
        foreach (var row in unfound.Values.ToList())
        {
            panel.SearchText = strings.Get(row.LabelKey);
            await Frames(1);
            if (row.Tab is { } tab)
            {
                (panel.FindChild("tab_" + BuildLayout.NameOf(tab), true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
                if (BuildLayout.TextureModeOf(row.Id) is { } mode)
                    (panel.FindChild("texmode_" + mode.ToString().ToLowerInvariant(), true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
                await Frames(1);
            }
            if (panel.SearchFinds(row.Id))
                unfound.Remove(row.Id);
        }
        panel.SearchText = "";
        await Frames(2);
    }
}
