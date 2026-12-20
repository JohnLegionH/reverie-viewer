// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Viewer.Shell.Build;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The Build window laid out as the official floater: a tool area above six tabs (General, Object, Features, Texture, Content, then our
/// Arrange), each control on the tab the official window has it on and in its order; a fixed size that a size saved for the earlier layout
/// does not change; the last tab remembered; and a settings search that finds every control and names its tab. No engine.
/// </summary>
public class BuildTabsTests
{
    private static readonly StringTable S = StringTable.English();

    private sealed class MemoryStore : ISettingsStore
    {
        public string? Text;
        public string? Read() => Text;
        public bool Write(string text) { Text = text; return true; }
    }

    private const string ToolArea = "tool_focus tool_move tool_edit tool_create undo redo manip_move manip_rotate manip_scale manip_face stretch_both stretch_textures snap snap_objects linked link_row create_shapes keep_tool copy_selection copy_centers copy_rotates";
    private const string General = "name description creator_row owner_row share_group click_action for_sale sale_price sale_type anyone_move anyone_copy next_row owned_only";
    private const string Object_ = "locked physical temporary phantom position size rotation object_clipboard prim_type path_cut hollow skew hollow_shape twist taper hole_size top_shear profile_cut dimple slice radius revolutions";
    private const string Features = "flexible softness_row flex_gravity_row drag_row wind_row tension_row force_x_row force_y_row force_z_row light light_colour_row intensity_row fov_row light_radius_row focus_row falloff_row ambiance_row shape_type feat_material physics_gravity_row friction_row density_row restitution_row";
    private const string Texture = "colour fullbright transparency glow texture_row upload_image mapping shininess bumpiness scale_u scale_v per_metre texture_rotation offset_u offset_v align_row face_clipboard material_row pbr_scale_u pbr_scale_v pbr_rotation pbr_offset_u pbr_offset_v media_row";
    private const string Content = "new_script content_buttons contents";
    private const string Arrange = "align_axis align_target align_edge distribute_axis distribute_mode mirror_axis mirror_plane mirror_button mirror_copy_button pivot pivot_offset pivot_unit";

    [Theory]
    [InlineData(null, ToolArea)]
    [InlineData(BuildTab.General, General)]
    [InlineData(BuildTab.Object, Object_)]
    [InlineData(BuildTab.Features, Features)]
    [InlineData(BuildTab.Texture, Texture)]
    [InlineData(BuildTab.Content, Content)]
    [InlineData(BuildTab.Arrange, Arrange)]
    public void Each_tab_holds_its_controls_in_on_screen_order(BuildTab? tab, string expected) =>
        Assert.Equal(expected.Split(' '), BuildWindow.ControlsOf(tab));

    [Fact]
    public void The_tabs_are_the_official_five_then_Arrange() =>
        Assert.Equal(["General", "Object", "Features", "Texture", "Content", "Arrange"], Enum.GetValues<BuildTab>().Select(t => S.Get(BuildLayout.TitleKey(t))).ToArray());

    [Fact]
    public void Every_control_of_the_old_window_is_in_the_new_one()
    {
        // the rows of the one-column window this one replaces
        string old = "tool_focus tool_move tool_edit tool_create manip_move manip_rotate manip_scale manip_face undo redo keep_tool copy_selection copy_centers copy_rotates create_shapes "
            + "position size rotation object_clipboard pivot pivot_offset pivot_unit snap snap_objects stretch_both stretch_textures "
            + "align_axis align_target align_edge distribute_axis distribute_mode mirror_axis mirror_plane mirror_button mirror_copy_button "
            + "prim_type path_cut hollow hollow_shape twist taper top_shear slice dimple profile_cut hole_size radius revolutions skew "
            + "texture_row colour transparency glow fullbright mapping scale_u scale_v per_metre texture_rotation offset_u offset_v align_row face_clipboard material_row pbr_scale_u pbr_scale_v pbr_offset_u pbr_offset_v pbr_rotation "
            + "name description creator_row owner_row share_group anyone_move anyone_copy next_row for_sale sale_price sale_type click_action locked physical temporary phantom linked link_row owned_only "
            + Features + " new_script contents content_buttons";
        var now = BuildLayout.Rows.Select(r => r.Id).ToHashSet();
        Assert.Empty(old.Split(' ').Where(id => !now.Contains(id)));
    }

    [Fact]
    public void The_search_finds_each_control_and_names_its_tab()
    {
        foreach (var row in BuildLayout.Rows.Where(r => r.Tab is not null))
        {
            var hits = BuildLayout.Search(S.Get(row.LabelKey), S);
            Assert.Contains(hits, h => h.Id == row.Id);
            Assert.Contains(row.Tab!.Value, BuildLayout.TabsOf(hits));
        }
        Assert.Contains(BuildLayout.Rows, r => r.Tab is not null);
    }

    [Theory]
    [InlineData("tab:general", BuildTab.General)]
    [InlineData("tab:object", BuildTab.Object)]
    [InlineData("tab:features", BuildTab.Features)]
    [InlineData("tab:texture", BuildTab.Texture)]
    [InlineData("tab:content", BuildTab.Content)]
    [InlineData("section:look", BuildTab.Texture)]
    public void The_live_checks_names_open_their_tabs(string name, BuildTab tab) => Assert.Equal(tab, BuildLayout.TabNamed(name[(name.IndexOf(':') + 1)..]));

    [Fact]
    public void The_window_is_resizable_and_its_smallest_size_is_what_its_contents_need()
    {
        Assert.True(BuildWindow.Spec.Resizable);
        Assert.Equal((360f, 660f), (BuildWindow.Spec.DefaultSize.W, BuildWindow.Spec.DefaultSize.H));
        Assert.Equal(BuildWindow.Spec.DefaultSize, BuildWindow.Spec.MinSize);
    }

    private static UiRect Opened(MemoryFloaterPlaces places, float w, float h)
    {
        var floaters = new FloaterManager(places);
        floaters.SetBounds(new UiRect(0, 0, w, h));
        floaters.Register(BuildWindow.Spec);
        floaters.Open("build");
        return floaters.OpenFloaters.Single(f => f.Id == "build").Rect;
    }

    [Theory]
    [InlineData(1920, 1009)]
    [InlineData(2560, 1369)]
    [InlineData(1200, 660)]
    public void It_first_opens_at_its_own_size(float w, float h)
    {
        var rect = Opened(new MemoryFloaterPlaces(), w, h);
        Assert.Equal((360f, 660f), (rect.W, rect.H));
    }

    [Fact]
    public void A_larger_size_is_remembered()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("build", new UiRect(21, 0, 752, 900));
        Assert.Equal(new UiRect(21, 0, 752, 900), Opened(places, 1920, 1009));
    }

    [Fact]
    public void A_remembered_size_smaller_than_the_contents_need_is_ignored()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("build", new UiRect(21, 0, 300, 400));
        Assert.Equal(new UiRect(21, 0, 360, 660), Opened(places, 1920, 1009));
    }

    [Fact]
    public void Dragging_its_edge_makes_it_larger_and_never_smaller_than_its_contents()
    {
        var floaters = new FloaterManager(new MemoryFloaterPlaces());
        floaters.SetBounds(new UiRect(0, 0, 1920, 1009));
        floaters.Register(BuildWindow.Spec);
        floaters.Open("build");
        floaters.Resize("build", 500, 800);
        var rect = floaters.OpenFloaters.Single().Rect;
        Assert.Equal((500f, 800f), (rect.W, rect.H));
        floaters.Resize("build", 100, 100);
        rect = floaters.OpenFloaters.Single().Rect;
        Assert.Equal((360f, 660f), (rect.W, rect.H));
    }

    [Fact]
    public void The_last_tab_is_remembered()
    {
        var store = new MemoryStore();
        Assert.Equal(BuildTab.General, new BuildTabMemory(new SettingsService(store)).Tab);
        new BuildTabMemory(new SettingsService(store)).Tab = BuildTab.Texture;
        Assert.Equal(BuildTab.Texture, new BuildTabMemory(new SettingsService(store)).Tab);
    }
}
