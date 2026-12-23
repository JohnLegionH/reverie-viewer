// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>The widest a Preferences page's content may be, in interface units (UI-STANDARD U1: about 640 at 100 %).</summary>
    private const float PrefsContentMax = 640;

    /// <summary>The most a label's right edge may be from its control (U1: a fixed label column, then the control right next to it).</summary>
    private const float PrefsLabelGap = 16;

    /// <summary>
    /// The layout standard applied to every Preferences page as drawn, at the interface sizes 100, 150 and 200 % and at the window's
    /// default width and at one and a half times it: no row label is clipped or wrapped, every control sits beside its label (gap at most
    /// 16 units), the content is no wider than 640 units from the page's left edge, and every setting asked for is shown. Failures go to the case's failures with the page and size.
    /// </summary>
    private async Task PreferencesLayout(StringTable strings, ThemeTokens tokens)
    {
        var problems = new List<string>();
        var table = new List<string>();
        foreach (int pct in new[] { 100, 150, 200 })
        {
            float s = pct / 100f;
            UiTheme.Apply(tokens, pct);
            var rig = MakeRig(new Vector2I(UiWidth, UiHeight));
            rig.Viewport.Size2DOverride = new Vector2I((int)MathF.Round(UiWidth / s), (int)MathF.Round(UiHeight / s));
            rig.Viewport.Size2DOverrideStretch = true;
            var shell = new ShellRoot(new ShellController(strings, () => { })) { ScaleSink = _ => { }, FixedClockText = TestClockText };
            rig.Viewport.AddChild(shell);
            var settings = new SettingsService(null);
            ThemeStore.Save(settings, "render", ThemeChoice.Default with { Preset = ThemePresets.Classic });
            var prefs = PreferencesFeature.Install(shell, settings, () => 0, () => false);
            prefs.VideoPack = new VideoPackPrefs(() => ExampleVideoPack("installed"), () => { }, () => true);   // the Media tab's row, shown
            var floaters = shell.Shell.Floaters;
            floaters.Open(PreferencesFeature.FloaterId);
            await Frames(8);
            var spec = floaters.SpecOf(PreferencesFeature.FloaterId)!;
            float height = floaters.RectOf(PreferencesFeature.FloaterId)?.H ?? spec.DefaultSize.H;
            foreach (float wanted in new[] { spec.DefaultSize.W, spec.MinSize.W })
            {
                float w = Math.Min(wanted, floaters.Bounds.W);
                floaters.Move(PreferencesFeature.FloaterId, floaters.Bounds.X, floaters.Bounds.Y);
                floaters.Resize(PreferencesFeature.FloaterId, w, height);
                foreach (var (category, tab) in PageTabs())
                {
                    prefs.ShowCategory(category, tab);
                    await Frames(3);
                    if (prefs.FindChild(PageNode(category, tab), true, false) is not Control page || !page.IsVisibleInTree())
                    {
                        problems.Add($"at {pct} %: the page {category}/{tab} is not shown");
                        continue;
                    }
                    var found = PrefsPageProblems(page, category);
                    table.Add($"at {pct} %, width {w:F0}, page {category}: {found.Count} problems");
                    problems.AddRange(found.Select(p => $"at {pct} %, width {w:F0}, page {category}: {p}"));
                }
            }
            // every setting is shown when the command list asks for it, on its own category and tab
            if (pct == 100)
                foreach (var def in PreferenceCatalog.All)
                {
                    prefs.ShowSetting(def.Key);
                    await Frames(6);
                    var at = PreferenceTabs.Find(def.Key);
                    if (prefs.ControlFor(def.Key) is not { } shown || !shown.IsVisibleInTree() || at != (prefs.CurrentCategory, prefs.CurrentTab))
                        problems.Add($"the setting {def.Key} is not shown when asked for ({prefs.CurrentCategory}/{prefs.CurrentTab})");
                }
            rig.Viewport.QueueFree();
            await Frames(2);
        }
        int expected = 3 * 2 * PageTabs().Count();
        if (table.Count != expected)
            problems.Add($"{table.Count} pages were examined, expected {expected}");
        _result["preferences_layout"] = new { pages = table, problems = problems.Count };
        foreach (var line in problems.Take(12))
            _failures.Add("preferences layout: " + line);
        if (problems.Count > 12)
            _failures.Add($"preferences layout: {problems.Count - 12} more (preferences_layout in the result)");
    }

    private static IEnumerable<(string Category, string Tab)> PageTabs() =>
        PreferencesPanel.Categories.Where(c => c != "interface").SelectMany(c => PreferenceTabs.Of(c).Select(t => (c, t)));

    private static string PageNode(string category, string tab) => "page_" + category + (tab == PreferenceTabs.Single ? "" : "_" + tab);

    /// <summary>A sentence under a setting or a section header (a note, a summary, a status): it may take the room it needs and wrap; the checks on row labels leave it.</summary>
    private static bool IsNote(Label label)
    {
        string name = label.Name.ToString();
        return name.StartsWith("note_", StringComparison.Ordinal) || name.StartsWith("account_", StringComparison.Ordinal) || name.StartsWith("backend_", StringComparison.Ordinal)
            || name.EndsWith("_summary", StringComparison.Ordinal) || name.EndsWith("_status", StringComparison.Ordinal) || name.StartsWith("sound_note", StringComparison.Ordinal);
    }

    private static IEnumerable<LineEdit> IdFields(Control page) =>
        page.FindChildren("*", "LineEdit", true, false).OfType<LineEdit>().Where(f => f.IsVisibleInTree() && Guid.TryParse(f.Text, out _));

    private static bool ShowsWhole(LineEdit field, out float room, out float needed)
    {
        var box = field.GetThemeStylebox("normal");
        room = field.Size.X - box.GetMargin(Side.Left) - box.GetMargin(Side.Right);
        needed = field.GetThemeFont("font").GetStringSize(field.Text, HorizontalAlignment.Left, -1, field.GetThemeFontSize("font_size")).X;
        return needed <= room + 0.5f;
    }

    /// <summary>At the window's usual size there is room for the id: the field shows all of it.</summary>
    private void TextureIdShowsInFull(ShellRoot shell, string what)
    {
        if (shell.FindChild("page_building_surface", true, false) is not Control page || IdFields(page).FirstOrDefault() is not { } field)
        {
            _failures.Add($"{what}: the texture id field is not shown");
            return;
        }
        bool whole = ShowsWhole(field, out float room, out float needed);
        _result["texture_id_field"] = new { room, needed };
        if (!whole)
            _failures.Add($"{what}: the texture id is cut off ({room:F0} wide, text {needed:F0})");
        if (!field.TooltipText.Contains(field.Text, StringComparison.Ordinal))
            _failures.Add($"{what}: the texture id field's tooltip does not give the whole id");
    }

    private static List<string> PrefsPageProblems(Control page, string category)
    {
        var found = new List<string>();
        var view = page.GetGlobalRect();
        float rightmost = 0;
        foreach (var node in page.FindChildren("*", "Control", true, false).OfType<Control>())
        {
            if (!node.IsVisibleInTree() || node is Container || node is ScrollBar || node.Size.X <= 0)
                continue;
            if (node is Label label && label.Text.Length > 0 && !IsNote(label))
            {
                var font = label.GetThemeFont("font");
                int size = label.GetThemeFontSize("font_size");
                float textWidth = font.GetStringSize(label.Text, HorizontalAlignment.Left, -1, size).X;
                if (label.AutowrapMode != TextServer.AutowrapMode.Off && label.GetLineCount() > 1)
                    found.Add($"label '{label.Text}' wraps onto {label.GetLineCount()} lines");
                else if (label.Size.X + 0.5f < textWidth)
                    found.Add($"label '{label.Text}' is cut off ({label.Size.X:F0} wide, text {textWidth:F0})");
            }
            rightmost = Math.Max(rightmost, node.GetGlobalRect().End.X);
        }
        // the video pack's status is a sentence, not a row label: it shows in full, and wraps where the row is too narrow for it
        foreach (var status in page.FindChildren("videopack_status", "Label", true, false).OfType<Label>().Where(l => l.IsVisibleInTree()))
        {
            float textWidth = status.GetThemeFont("font").GetStringSize(status.Text, HorizontalAlignment.Left, -1, status.GetThemeFontSize("font_size")).X;
            if (status.AutowrapMode == TextServer.AutowrapMode.Off && status.Size.X + 0.5f < textWidth)
                found.Add($"the video pack status '{status.Text}' is cut off ({status.Size.X:F0} wide, text {textWidth:F0})");
            else if (status.AutowrapMode == TextServer.AutowrapMode.Off || status.ClipText)
                found.Add("the video pack status cannot wrap");
            else if (status.GetVisibleLineCount() < status.GetLineCount())
                found.Add($"the video pack status shows {status.GetVisibleLineCount()} of {status.GetLineCount()} lines");
        }
        // an id in a field shows in full; a field too narrow for it shows its start, with the whole id in the tooltip
        foreach (var field in IdFields(page))
            if (!ShowsWhole(field, out float room, out float needed) && !field.TooltipText.Contains(field.Text, StringComparison.Ordinal))
                found.Add($"the id '{field.Text}' is cut off ({room:F0} wide, text {needed:F0}) and its tooltip does not give it");
        // one setting a row: the control right next to its label
        foreach (var row in page.FindChildren("row_*", "HBoxContainer", true, false).OfType<HBoxContainer>())
        {
            if (!row.IsVisibleInTree() || row.GetChildCount() < 2 || row.GetChild(0) is not Label caption || row.GetChild(1) is not Control control)
                continue;
            float gap = control.GetGlobalRect().Position.X - caption.GetGlobalRect().End.X;
            if (gap > PrefsLabelGap)
                found.Add($"'{caption.Text}' is {gap:F0} units from its control (at most {PrefsLabelGap:F0})");
        }
        if (rightmost - view.Position.X > PrefsContentMax + 24)
            found.Add($"the content is {rightmost - view.Position.X:F0} units wide (at most {PrefsContentMax:F0} plus padding)");
        // a section's rows follow its header and rule closely: a header is never separated from its rows by the layout
        // (one that the page's scroll edge shows alone is only the last visible item of a page that scrolls)
        int gapsMeasured = 0;
        foreach (var rule in page.FindChildren("section_*_rule", "HSeparator", true, false).OfType<HSeparator>())
        {
            var body = rule.GetParent()?.FindChild(rule.Name.ToString().Replace("_rule", "_body"), false, false) as Control;
            if (body is null || !body.IsVisibleInTree() || !rule.IsVisibleInTree())
                continue;
            gapsMeasured++;
            float gap = body.GetGlobalRect().Position.Y - rule.GetGlobalRect().End.Y;
            if (gap > 12 || gap < 0)
                found.Add($"the rows of section '{rule.Name}' start {gap:F0} units from its header rule (expected 0 to 12)");
        }
        if (gapsMeasured == 0)
            found.Add("no section header gap was measured (no section with a shown body found)");
        return found;
    }
}
