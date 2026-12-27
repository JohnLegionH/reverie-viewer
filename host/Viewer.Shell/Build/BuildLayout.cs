// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;

namespace Viewer.Shell.Build;

/// <summary>The Build window's tabs, in the official floater's order (floater_tools.xml), then our Arrange.</summary>
public enum BuildTab { General, Object, Features, Texture, Content, Arrange }

/// <summary>The groups of the Texture tab, of which one shows at a time, as the official selector's (panel_tools_texture.xml).</summary>
public enum TextureMode { Textures, Pbr, Media }

/// <summary>The Build window's size: it first opens at the size its contents need, which is also the smallest it can be made; a
/// larger size is remembered. In a main view too small for it, the tab's own area scrolls.</summary>
public static class BuildWindow
{
    public static FloaterSpec Spec { get; } = new("build", "edit.title", new UiSize(360, 660), new UiSize(360, 660), OpensAtDefault: true, GripRow: false, Layout: 2);

    /// <summary>The controls of a tab (null: the tool area above the tabs), in on-screen order.</summary>
    public static IReadOnlyList<string> ControlsOf(BuildTab? tab) => BuildLayout.Rows.Where(r => r.Tab == tab).Select(r => r.Id).ToArray();
}

/// <summary>One row of the Build window: the control's name, the tab it is on (null: the tool area above the tabs), the string key of
/// its label, and other names people search for it by (the official viewer's names where they differ from ours).</summary>
public sealed record BuildRow(string Id, BuildTab? Tab, string LabelKey, IReadOnlyList<string> Aliases);

/// <summary>
/// The Build window's layout as data, so it is tested without the engine: the tool area and every tab's rows with the names they are
/// found by, the hint line, and the settings search. The tool and mode names and their keys follow the official build floater
/// (floater_tools.xml; menu_viewer.xml "Move Tool" is our Grab), read as behaviour.
/// </summary>
public static class BuildLayout
{
    /// <summary>The string key of a tab's title.</summary>
    public static string TitleKey(BuildTab t) => "edit.tab." + t.ToString().ToLowerInvariant();

    /// <summary>The control name of a tab (its button is "tab_&lt;name&gt;", its page "tabpage_&lt;name&gt;").</summary>
    public static string NameOf(BuildTab t) => t.ToString().ToLowerInvariant();

    /// <summary>The tab for a name the live checks use ("tab:texture"), the earlier layout's section names included.</summary>
    public static BuildTab? TabNamed(string name) => name switch
    {
        "look" => BuildTab.Texture,
        "placement" or "shape" => BuildTab.Object,
        "behaviour" => BuildTab.Features,
        "contents" => BuildTab.Content,
        _ => Enum.TryParse<BuildTab>(name, true, out var t) ? t : null,
    };

    /// <summary>The Texture tab's group that holds a row (null: it shows in every group, or is not on that tab).</summary>
    public static TextureMode? TextureModeOf(string id) => id switch
    {
        "texture_row" or "upload_image" or "mapping" or "shininess" or "bumpiness" or "scale_u" or "scale_v" or "per_metre" or "texture_rotation" or "offset_u" or "offset_v" or "align_row" or "face_clipboard" => TextureMode.Textures,
        "material_row" or "pbr_scale_u" or "pbr_scale_v" or "pbr_rotation" or "pbr_offset_u" or "pbr_offset_v" => TextureMode.Pbr,
        "media_row" => TextureMode.Media,
        _ => null,
    };

    private static BuildRow R(string id, BuildTab? t, string key, params string[] aliases) => new(id, t, key, aliases);

    /// <summary>Every row of the window, the tool area first (Tab null), then each tab's in on-screen order.</summary>
    public static IReadOnlyList<BuildRow> Rows { get; } =
    [
        // the tool area
        R("tool_focus", null, "edit.tool.focus", "Focus Tool", "camera", "zoom", "orbit", "pan"),
        R("tool_move", null, "edit.tool.move", "Move Tool", "grab", "lift", "spin"),
        R("tool_edit", null, "edit.tool.edit", "Edit Tool", "select"),
        R("tool_create", null, "edit.tool.create", "Create Tool", "rez", "new prim", "make a box"),
        R("undo", null, "edit.undo", "undo"),
        R("redo", null, "edit.redo", "redo"),
        R("manip_move", null, "edit.manip.move", "Position", "arrows"),
        R("manip_rotate", null, "edit.manip.rotate", "rings", "turn"),
        R("manip_scale", null, "edit.manip.scale", "scale", "resize", "size handles"),
        R("manip_face", null, "edit.manip.face", "Select Face", "Select Texture", "face"),
        R("stretch_both", null, "edit.stretch_both", "Stretch Both Sides"),
        R("stretch_textures", null, "edit.stretch_textures", "Stretch Textures"),
        R("snap", null, "edit.snap", "Snap", "Snap to grid", "grid"),
        R("snap_objects", null, "edit.snap_objects", "Snap to objects", "snap", "face", "edge", "flush", "magnet"),
        R("linked", null, "edit.linked", "Edit linked", "Edit linked parts", "link"),
        R("link_row", null, "edit.link", "Link", "Unlink", "linkset"),
        R("create_shapes", null, "edit.shape.cube", "cube", "prism", "pyramid", "tetrahedron", "cylinder", "cone", "sphere", "hemisphere", "torus", "tube", "ring", "tree", "grass", "shapes", "prim shapes"),
        R("keep_tool", null, "edit.keep_tool", "Keep Tool selected", "sticky"),
        R("copy_selection", null, "edit.copy_selection", "Copy selection", "duplicate", "copy"),
        R("copy_centers", null, "edit.copy_centers", "Center Copy"),
        R("copy_rotates", null, "edit.copy_rotates", "Rotate Copy"),
        // General
        R("name", BuildTab.General, "edit.name", "Name"),
        R("description", BuildTab.General, "edit.description", "Description"),
        R("creator_row", BuildTab.General, "edit.creator", "Creator"),
        R("owner_row", BuildTab.General, "edit.owner", "Owner"),
        R("share_group", BuildTab.General, "edit.share_group", "Share with group", "group"),
        R("click_action", BuildTab.General, "edit.click_action", "Click action", "Touch", "Sit", "Buy", "Pay", "Zoom", "Ignore", "left click"),
        R("for_sale", BuildTab.General, "edit.for_sale", "For Sale", "price", "sell"),
        R("sale_price", BuildTab.General, "edit.sale_price", "Cost", "price", "currency"),
        R("sale_type", BuildTab.General, "edit.sale_type", "Original", "Copy", "Contents", "sell"),
        R("anyone_move", BuildTab.General, "edit.anyone_move", "Anyone can move", "permissions"),
        R("anyone_copy", BuildTab.General, "edit.anyone_copy", "Anyone can copy", "permissions"),
        R("next_row", BuildTab.General, "edit.next_owner", "Next owner can", "permissions", "modify", "transfer"),
        R("owned_only", BuildTab.General, "edit.owned_only", "Select Only My Objects"),
        // Object
        R("locked", BuildTab.Object, "edit.locked", "Locked"),
        R("physical", BuildTab.Object, "edit.physical", "Physical"),
        R("temporary", BuildTab.Object, "edit.temporary", "Temporary", "temp"),
        R("phantom", BuildTab.Object, "edit.phantom", "Phantom"),
        R("position", BuildTab.Object, "edit.position", "Position (meters)", "location", "coordinates"),
        R("size", BuildTab.Object, "edit.size", "Size (meters)", "scale", "dimensions"),
        R("rotation", BuildTab.Object, "edit.rotation", "Rotation (degrees)", "angle"),
        R("object_clipboard", BuildTab.Object, "edit.copy_all", "copy", "paste", "clipboard"),
        R("prim_type", BuildTab.Object, "edit.prim_type", "Building Block Type", "prim type", "shape"),
        R("path_cut", BuildTab.Object, "edit.path_cut", "Path Cut", "cut"),
        R("hollow", BuildTab.Object, "edit.hollow", "Hollow"),
        R("skew", BuildTab.Object, "edit.skew", "Skew"),
        R("hollow_shape", BuildTab.Object, "edit.hollow_shape", "Hollow Shape", "hole"),
        R("twist", BuildTab.Object, "edit.twist", "Twist"),
        R("taper", BuildTab.Object, "edit.taper", "Taper"),
        R("hole_size", BuildTab.Object, "edit.hole_size", "Hole Size"),
        R("top_shear", BuildTab.Object, "edit.top_shear", "Top Shear", "shear"),
        R("profile_cut", BuildTab.Object, "edit.profile_cut", "Profile Cut"),
        R("dimple", BuildTab.Object, "edit.dimple", "Dimple"),
        R("slice", BuildTab.Object, "edit.slice", "Slice"),
        R("radius", BuildTab.Object, "edit.radius", "Radius"),
        R("revolutions", BuildTab.Object, "edit.revolutions", "Revolutions"),
        // Features
        R("flexible", BuildTab.Features, "edit.feat.flexible", "Flexible Path", "flexi"),
        R("softness_row", BuildTab.Features, "edit.feat.softness", "Softness", "flexi"),
        R("flex_gravity_row", BuildTab.Features, "edit.feat.gravity", "flexi"),
        R("drag_row", BuildTab.Features, "edit.feat.drag", "flexi"),
        R("wind_row", BuildTab.Features, "edit.feat.wind", "flexi"),
        R("tension_row", BuildTab.Features, "edit.feat.tension", "flexi"),
        R("force_x_row", BuildTab.Features, "edit.feat.force_x", "flexi"),
        R("force_y_row", BuildTab.Features, "edit.feat.force_y", "flexi"),
        R("force_z_row", BuildTab.Features, "edit.feat.force_z", "flexi"),
        R("light", BuildTab.Features, "edit.feat.light", "Light"),
        R("light_colour_row", BuildTab.Features, "edit.feat.light_colour", "light color", "projector", "light texture"),
        R("intensity_row", BuildTab.Features, "edit.feat.intensity", "Intensity", "light"),
        R("fov_row", BuildTab.Features, "edit.feat.fov", "FOV", "projector"),
        R("light_radius_row", BuildTab.Features, "edit.feat.radius", "light radius"),
        R("focus_row", BuildTab.Features, "edit.feat.focus", "projector focus"),
        R("falloff_row", BuildTab.Features, "edit.feat.falloff", "Falloff", "light"),
        R("ambiance_row", BuildTab.Features, "edit.feat.ambiance", "Ambiance", "projector"),
        R("shape_type", BuildTab.Features, "edit.feat.shape_type", "Physics Shape Type", "convex hull"),
        R("feat_material", BuildTab.Features, "edit.feat.material", "Material", "wood", "stone"),
        R("physics_gravity_row", BuildTab.Features, "edit.feat.physics_gravity", "Gravity", "physics"),
        R("friction_row", BuildTab.Features, "edit.feat.friction", "Friction", "physics"),
        R("density_row", BuildTab.Features, "edit.feat.density", "Density", "physics"),
        R("restitution_row", BuildTab.Features, "edit.feat.restitution", "Restitution", "Bounciness", "physics"),
        // Texture
        R("colour", BuildTab.Texture, "edit.tex.colour", "Color", "colour", "tint"),
        R("fullbright", BuildTab.Texture, "edit.tex.fullbright", "Full Bright", "fullbright"),
        R("transparency", BuildTab.Texture, "edit.tex.transparency", "Transparency %", "alpha", "opacity"),
        R("glow", BuildTab.Texture, "edit.tex.glow", "Glow"),
        R("texture_row", BuildTab.Texture, "edit.tex.texture", "Texture", "image", "diffuse"),
        R("upload_image", BuildTab.Texture, "edit.tex.upload", "upload", "upload image", "picture"),
        R("mapping", BuildTab.Texture, "edit.tex.mapping", "Mapping", "planar"),
        R("shininess", BuildTab.Texture, "edit.tex.shininess", "shine", "shiny"),
        R("bumpiness", BuildTab.Texture, "edit.tex.bumpiness", "bump", "bump map"),
        R("scale_u", BuildTab.Texture, "edit.tex.scale_u", "Horizontal scale", "repeats"),
        R("scale_v", BuildTab.Texture, "edit.tex.scale_v", "Vertical scale", "repeats"),
        R("per_metre", BuildTab.Texture, "edit.tex.per_metre", "Repeats per meter"),
        R("texture_rotation", BuildTab.Texture, "edit.tex.rotation", "Rotation degrees", "texture rotation"),
        R("offset_u", BuildTab.Texture, "edit.tex.offset_u", "Horizontal offset"),
        R("offset_v", BuildTab.Texture, "edit.tex.offset_v", "Vertical offset"),
        R("align_row", BuildTab.Texture, "edit.tex.align", "Align planar faces", "align"),
        R("face_clipboard", BuildTab.Texture, "edit.copy", "copy", "paste"),
        R("material_row", BuildTab.Texture, "edit.tex.material", "PBR material", "GLTF material", "material"),
        R("pbr_scale_u", BuildTab.Texture, "edit.tex.pbr_scale_u", "PBR"),
        R("pbr_scale_v", BuildTab.Texture, "edit.tex.pbr_scale_v", "PBR"),
        R("pbr_rotation", BuildTab.Texture, "edit.tex.pbr_rotation", "PBR"),
        R("pbr_offset_u", BuildTab.Texture, "edit.tex.pbr_offset_u", "PBR"),
        R("pbr_offset_v", BuildTab.Texture, "edit.tex.pbr_offset_v", "PBR"),
        R("media_row", BuildTab.Texture, "edit.media.label", "Media", "video", "web page"),
        // Content
        R("new_script", BuildTab.Content, "edit.content.new_script", "New Script", "script"),
        R("content_buttons", BuildTab.Content, "edit.content.open", "delete", "copy", "open"),
        R("contents", BuildTab.Content, "edit.content.list", "Contents", "inventory", "items"),
        // Arrange
        R("align_axis", BuildTab.Arrange, "edit.align", "Align", "line up", "arrange", "axis"),
        R("align_target", BuildTab.Arrange, "edit.align.to", "Align", "key object", "last selected", "selection box"),
        R("align_edge", BuildTab.Arrange, "edit.align.edge", "Align", "min", "centre", "center", "max", "flush"),
        R("distribute_axis", BuildTab.Arrange, "edit.distribute", "Distribute", "axis", "space evenly"),
        R("distribute_mode", BuildTab.Arrange, "edit.distribute.mode", "Distribute", "even", "equal", "spacing", "centres", "centers", "gaps"),
        R("mirror_axis", BuildTab.Arrange, "edit.mirror", "Mirror", "reflect", "flip", "symmetric", "axis"),
        R("mirror_plane", BuildTab.Arrange, "edit.mirror.plane", "Mirror", "plane", "selection center", "selection centre", "pivot"),
        R("mirror_button", BuildTab.Arrange, "edit.mirror.apply", "Mirror", "reflect", "flip", "symmetric"),
        R("mirror_copy_button", BuildTab.Arrange, "edit.mirror.copy.apply", "Mirror a copy", "copy", "duplicate", "reflect", "symmetric"),
        R("pivot", BuildTab.Arrange, "edit.pivot", "Pivot point", "Root", "Custom pivot", "Actual root"),
        R("pivot_offset", BuildTab.Arrange, "edit.pivot.custom", "Pivot point", "Pivot X Y Z"),
        R("pivot_unit", BuildTab.Arrange, "edit.pivot.unit", "Pivot point", "Percent", "Meters", "Metres"),
    ];

    /// <summary>The rows a search finds: every word of the query appears in the row's label, its other names or its section's title
    /// (case and accents of the query ignored). An empty query finds nothing.</summary>
    public static IReadOnlyList<BuildRow> Search(string? query, StringTable strings)
    {
        var words = (query ?? "").Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return [];
        var hits = new List<BuildRow>();
        foreach (var row in Rows)
        {
            string hay = (strings.Get(row.LabelKey) + " " + string.Join(" ", row.Aliases)
                + (row.Tab is { } t ? " " + strings.Get(TitleKey(t)) : "")).ToLowerInvariant();
            if (words.All(w => hay.Contains(w, StringComparison.Ordinal)))
                hits.Add(row);
        }
        return hits;
    }

    /// <summary>The tabs holding a row a search found, in tab order.</summary>
    public static IReadOnlyList<BuildTab> TabsOf(IEnumerable<BuildRow> hits) =>
        hits.Where(r => r.Tab is not null).Select(r => r.Tab!.Value).Distinct().OrderBy(t => t).ToArray();

    /// <summary>The count of selected linksets and parts that the window shows whatever is open or closed.</summary>
    public static string SelectionCountLine(int linksets, int parts, StringTable strings) =>
        strings.Get("edit.counts", new Counted("edit.counts.linksets", linksets), new Counted("edit.counts.parts", parts));

    /// <summary>The line under the search field: the tools a search found, else the tabs and rows it found, or that nothing matched; empty
    /// for an empty search.</summary>
    public static string SearchLine(string? query, IReadOnlyList<BuildRow> hits, StringTable s)
    {
        string q = (query ?? "").Trim();
        if (q.Length == 0)
            return "";
        if (hits.Count == 0)
            return s.Get("edit.search.none", q);
        var tools = hits.Where(h => h.Tab is null).ToList();
        if (tools.Count > 0)
            return s.Get("edit.search.tools", string.Join(", ", tools.Select(h => s.Get(h.LabelKey))));
        return s.Get("edit.search.found", string.Join(", ", TabsOf(hits).Select(x => s.Get(TitleKey(x)))), string.Join(", ", hits.Select(h => s.Get(h.LabelKey))));
    }

    /// <summary>The hint line under the tools: what the mouse does with the current tool, and what Ctrl and Ctrl+Shift change. A held
    /// modifier switches the Grab and Edit tools' mode while it is held, as in the official viewer, and the line follows it.</summary>
    public static string Hint(BuildTool tool, ManipMode manip, bool selectFaces, bool ctrl, bool shift, StringTable s)
    {
        switch (tool)
        {
            case BuildTool.Focus: return s.Get(ctrl ? (shift ? "edit.hint.focus.pan" : "edit.hint.focus.orbit") : "edit.hint.focus");
            case BuildTool.Move: return s.Get(ctrl ? (shift ? "edit.hint.grab.spin" : "edit.hint.grab.lift") : "edit.hint.grab");
            case BuildTool.Create: return s.Get("edit.hint.create");
            case BuildTool.Land: return s.Get("edit.hint.land");
        }
        if (selectFaces && !ctrl)
            return s.Get("edit.hint.face");
        var shown = ctrl ? (shift ? ManipMode.Scale : ManipMode.Rotate) : manip;
        return s.Get(shown switch { ManipMode.Rotate => "edit.hint.rotate", ManipMode.Scale => "edit.hint.stretch", _ => "edit.hint.move" });
    }
}

/// <summary>The Build window's tab last shown, kept in the user's settings so the window opens on it again.</summary>
public sealed class BuildTabMemory(SettingsService settings)
{
    /// <summary>The settings key holding the tab's name.</summary>
    public const string Key = "build_tab";

    public BuildTab Tab
    {
        get => settings.GetText(Key) is { } text && Enum.TryParse<BuildTab>(text, true, out var t) && Enum.IsDefined(t) ? t : BuildTab.General;
        set
        {
            if (value != Tab)
                settings.SetText(Key, BuildLayout.NameOf(value));
        }
    }
}
