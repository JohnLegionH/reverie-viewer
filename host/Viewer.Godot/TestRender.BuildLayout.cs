// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>The Build window's label and control pairs, which sit side by side: label name, control name. A pair on a tab that is not
    /// shown, or whose row is hidden, is not checked.</summary>
    private static readonly (string Label, string Control)[] LabelPairs =
    [
        ("path_cut_label", "path_cut_a"), ("hollow_label", "hollow_a"), ("hollow_shape_label", "hollow_shape"),
        ("twist_label", "twist_a"), ("taper_label", "taper_a"), ("top_shear_label", "top_shear_a"), ("slice_label", "slice_a"), ("dimple_label", "dimple_a"),
        ("profile_cut_label", "profile_cut_a"), ("hole_size_label", "hole_size_a"), ("radius_label", "radius_a"), ("revolutions_label", "revolutions_a"),
        ("skew_label", "skew_a"),
        ("texture_label", "texture_choose"), ("colour_label", "colour"), ("transparency_label", "transparency"), ("glow_label", "glow"),
        ("mapping_label", "mapping"), ("scale_u_label", "scale_u"), ("scale_v_label", "scale_v"), ("per_metre_label", "per_metre"),
        ("texture_rotation_label", "texture_rotation"), ("offset_u_label", "offset_u"), ("offset_v_label", "offset_v"),
        ("name_label", "name"), ("description_label", "description"), ("creator_label", "creator"), ("owner_label", "owner"),
        ("click_action_label", "click_action"),
        ("pivot_label", "pivot_mode"), ("pivot_unit_label", "pivot_unit"),
        ("align_axis_label", "align_axis"), ("align_target_label", "align_target"),
        ("distribute_axis_label", "distribute_axis"), ("mirror_axis_label", "mirror_axis"), ("mirror_plane_label", "mirror_plane"), ("mirror_button_label", "mirror_button"), ("mirror_copy_button_label", "mirror_copy_button"),
        ("next_owner", "next_modify"), ("for_sale_label", "for_sale"), ("sale_type_label", "sale_type"), ("fullbright_label", "fullbright"),
    ];

    /// <summary>Tick boxes whose row has a label in the column, with the box beside it (the label is a separate control, the box has no text).</summary>
    private static readonly (string Label, string Control)[] TickRows = [("for_sale_label", "for_sale"), ("sale_type_label", "sale_type"), ("fullbright_label", "fullbright"), ("next_owner", "next_modify")];

    /// <summary>
    /// Layout checks on the Build window as drawn in a build scene at interface size <paramref name="pct"/> (UI-STANDARD U1, U3 to U5,
    /// U8 to U12, U15): nothing hidden or cut on the shown tab, controls beside their labels, shared tick box styles, and each finding of
    /// the Build window (the Land segment gone, the Contents list and its menu, the Create options, the texture shown by name, the search
    /// line). Failures go into the case's failure list.
    /// </summary>
    private void CheckBuildLayout(Control shell, string scene, int pct, EditPanel? edit)
    {
        string tag = $"{scene}@{pct}";
        FloaterFrame? frame = null;
        for (Node? n = edit?.GetParent(); n is not null && frame is null; n = n.GetParent())
            frame = n as FloaterFrame;
        if (edit is not { } panel || frame is null)
        {
            _failures.Add($"{tag}: the Build window was not found");
            return;
        }
        CheckAllInView(frame, panel, tag, new Dictionary<string, float>());

        bool Shown(Control c) => c.IsVisibleInTree();
        // tick boxes use the shared look: no local styles, colours or icons
        foreach (var c in AllChildren(panel).OfType<CheckBox>().Where(Shown))
            if (c.ThemeTypeVariation.ToString().Length > 0 || c.HasThemeStyleboxOverride("normal") || c.HasThemeStyleboxOverride("disabled") || c.HasThemeColorOverride("font_color")
                || c.HasThemeColorOverride("font_disabled_color") || c.HasThemeIconOverride("unchecked") || c.HasThemeIconOverride("checked"))
                _failures.Add($"{tag}: tick box '{c.Name}' has a local style");
        // each control beside its label: the same row, close
        foreach (var (labelName, controlName) in LabelPairs)
        {
            if (panel.FindChild(labelName, true, false) is not Control label || panel.FindChild(controlName, true, false) is not Control control || !Shown(label) || !Shown(control))
                continue;
            var lr = label.GetGlobalRect();
            var cr = control.GetGlobalRect();
            float gap = cr.Position.X - lr.End.X;
            if (Math.Abs(cr.GetCenter().Y - lr.GetCenter().Y) > Math.Max(lr.Size.Y, cr.Size.Y) / 2f || gap < -0.5f || gap > 16f)
                _failures.Add($"{tag}: '{controlName}' is not beside its label '{labelName}' (label {lr.Position.X:F0},{lr.Position.Y:F0} {lr.Size.X:F0} wide; control {cr.Position.X:F0},{cr.Position.Y:F0})");
        }
        // a tick box row has its label in the column: the label control must exist beside the box
        foreach (var (labelName, controlName) in TickRows)
            if (panel.FindChild(controlName, true, false) is Control tick && Shown(tick) && (panel.FindChild(labelName, true, false) is not Control tl || !Shown(tl)))
                _failures.Add($"{tag}: the tick box '{controlName}' has no label '{labelName}' in the label column");

        // no segment for a tool that is not built
        if (panel.FindChild("tool_land", true, false) is not null)
            _failures.Add($"{tag}: the Build window still has a Land segment for a tool that is not built");
        // the Create tool has nothing to edit, so no selection line
        if (scene == "build-create" && panel.FindChild("selection_card", true, false) is Control selection && Shown(selection))
            _failures.Add($"{tag}: the selection line is shown while Create is the tool");
        if (scene == "build-create")
        {
            // the shape buttons are one size and sit on a grid
            var shapes = panel.FindChildren("shape_*", "Button", true, false).OfType<Button>().Where(Shown).ToList();
            var rows = shapes.GroupBy(b => (int)Math.Round(b.GetGlobalRect().Position.Y)).ToList();
            var columns = shapes.Select(b => (int)Math.Round(b.GetGlobalRect().Position.X)).Distinct().Count();
            if (shapes.Count == 0 || shapes.Max(b => b.Size.X) - shapes.Min(b => b.Size.X) > 3f || columns > Math.Ceiling(shapes.Count / (double)Math.Max(1, rows.Count)))
                _failures.Add($"{tag}: the shape buttons are not on a grid ({shapes.Count} buttons, {rows.Count} rows, {columns} columns, {shapes.Select(b => (int)Math.Round(b.Size.X)).Distinct().Count()} widths)");
        }
        if (scene == "build-look" && panel.FindChild("texture_name", true, false) is Label tex && Guid.TryParse(tex.Text.Replace("…", ""), out _))
            _failures.Add($"{tag}: the texture is shown by its id '{tex.Text}', not its name");
        if (scene == "build-search")
        {
            // a line says what the search found
            if (panel.FindChild("search_status", true, false) is not Label found || !Shown(found) || found.Text.Length == 0)
                _failures.Add($"{tag}: no line names what the search found");
        }
        if (scene == "build-contents")
        {
            // the Contents list (long rows, the menu, the buttons)
            var list = panel.ContentTab.List as ItemList;
            if (list is null || list.ItemCount == 0)
                _failures.Add($"{tag}: the Contents list was not found or is empty");
            else
            {
                if (list.TextOverrunBehavior != TextServer.OverrunBehavior.TrimEllipsis)
                    _failures.Add($"{tag}: the Contents list does not end a long row with an ellipsis");
                // a row's text is cut by the list's own column width: it must end inside the list's border, not run to it
                if (list.FixedColumnWidth <= 0 || list.FixedColumnWidth > list.Size.X - 12)
                    _failures.Add($"{tag}: the Contents rows are {list.FixedColumnWidth} px wide in a list of {list.Size.X:F0} px, so a long name runs to the border instead of ending in an ellipsis");
                for (int i = 0; i < list.ItemCount; i++)
                {
                    float w = list.GetThemeFont("font").GetStringSize(list.GetItemText(i), HorizontalAlignment.Left, -1, list.GetThemeFontSize("font_size")).X;
                    if (w > list.Size.X - 24 && list.GetItemTooltip(i) != list.GetItemText(i))
                        _failures.Add($"{tag}: row {i} is longer than the list and has no tooltip with its whole text");
                }
                // one region scrolls: the list has no scroll bar of its own while the window shows its rows
                if (list.GetVScrollBar().Visible || !list.AutoHeight)
                    _failures.Add($"{tag}: the Contents list has a scroll bar of its own ({list.ItemCount} rows)");
            }
            var texts = StringTable.English();
            string menu = string.Join("|", panel.ContentTab.MenuTexts());
            foreach (var key in new[] { "edit.content.open", "edit.content.properties", "edit.content.rename", "edit.content.delete", "edit.content.copy" })
                if (!menu.Contains(texts.Get(key), StringComparison.Ordinal))
                    _failures.Add($"{tag}: the right-click menu lacks '{texts.Get(key)}' that the button row has: {menu}");
            if (panel.FindChild("content_buttons", true, false) is not Control buttons || buttons.GetChildren().OfType<Button>().Count(Shown) != 5)
                _failures.Add($"{tag}: the Contents button row does not show its five buttons");
        }
    }

    private static IEnumerable<Node> AllChildren(Node root)
    {
        foreach (var c in root.GetChildren())
        {
            yield return c;
            foreach (var d in AllChildren(c))
                yield return d;
        }
    }
}
