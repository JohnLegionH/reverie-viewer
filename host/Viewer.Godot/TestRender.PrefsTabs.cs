// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    private sealed class TextStore : ISettingsStore
    {
        public string? Text;
        public string? Read() => Text;
        public bool Write(string text) { Text = text; return true; }
    }

    /// <summary>
    /// The Preferences window's categories and tabs, run in the engine (--tr-prefstabs): every setting has exactly one control, the control
    /// changes the setting's own key and OK writes it; at 1920x1080 and 2560x1369 at 100 % the window is at most 700x560 and no tab scrolls
    /// or hides anything; in a smaller view the page scrolls while the categories and the bottom buttons stay in view; and the window made
    /// again from the same settings shows the category and tab it was closed on.
    /// </summary>
    private async Task<int> PrefsTabsRun()
    {
        var problems = new List<string>();
        var sizes = new List<string>();
        var strings = StringTable.English();
        foreach (var (w, h, pct) in new[] { (1920, 1080, 100), (2560, 1369, 100), (1920, 1080, 200), (1152, 648, 150) })
        {
            float s = pct / 100f;
            UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), pct);
            var rig = MakeRig(new Vector2I(w, h));
            rig.Viewport.Size2DOverride = new Vector2I((int)MathF.Round(w / s), (int)MathF.Round(h / s));
            rig.Viewport.Size2DOverrideStretch = true;
            var shell = new ShellRoot(new ShellController(strings, () => { })) { ScaleSink = _ => { }, FixedClockText = TestClockText };
            rig.Viewport.AddChild(shell);
            var store = new TextStore();
            var settings = new SettingsService(store);
            var prefs = PreferencesFeature.Install(shell, settings, () => 0, () => false);
            prefs.Bind("render", null);
            var floaters = shell.Shell.Floaters;
            floaters.Open(PreferencesFeature.FloaterId);
            await Frames(8);
            var frame = shell.Frames[PreferencesFeature.FloaterId];
            bool small = pct > 100;
            string where = $"{w}x{h} at {pct} %";
            foreach (var category in PreferencesPanel.Categories)
                foreach (var tab in PreferenceTabs.Of(category))
                {
                    prefs.ShowCategory(category, tab);
                    await Frames(4);
                    var scroll = category == "interface"
                        ? prefs.FindChild("scroll_" + tab, true, false) as ScrollContainer
                        : prefs.PageView(Enum.Parse<PrefPage>(category, true), tab);
                    string at = $"{where}, {category}/{tab}";
                    if (scroll is null || !scroll.IsVisibleInTree())
                    {
                        problems.Add($"{at}: the page is not shown");
                        continue;
                    }
                    var content = scroll.GetChildren().OfType<Control>().First(c => c is not ScrollBar);
                    float need = content.GetCombinedMinimumSize().Y, view = scroll.Size.Y;
                    var r = frame.GetGlobalRect();
                    sizes.Add($"{at}: window {r.Size.X:F0}x{r.Size.Y:F0}, page needs {need:F0} of {view:F0}, needed window {frame.NeededSize().Y:F0}");
                    if (r.Size.X > 700.5f)
                        problems.Add($"{at}: the window is {r.Size.X:F0} wide");
                    if (scroll.GetHScrollBar().Visible)
                        problems.Add($"{at}: a sideways scroll bar is shown");
                    if (!small && (r.Size.Y > 560.5f || need > view + 0.5f || scroll.GetVScrollBar().Visible))
                        problems.Add($"{at}: the page does not fit (window {r.Size.Y:F0} high, content {need:F0} in {view:F0})");
                    if (frame.FindChild("content_scroll", true, false) is ScrollContainer whole && whole.GetVScrollBar().Visible && !small)
                        problems.Add($"{at}: the window scrolls");
                    foreach (var name in new[] { "reset", "cancel", "save", "tabs" })
                        if (frame.FindChild(name, true, false) is not Control c || !c.IsVisibleInTree() || !r.Grow(0.5f).Encloses(c.GetGlobalRect()))
                            problems.Add($"{at}: '{name}' is not in view in the window");
                    var list = prefs.FindChild("categories_scroll", true, false) as ScrollContainer;
                    var drop = frame.FindChild("categories_dropdown", true, false) as OptionButton;
                    if (list is not { Visible: true } && drop is not { Visible: true })
                        problems.Add($"{at}: no category control is shown");
                    if (!small && list is not { Visible: true })
                        problems.Add($"{at}: the categories are not down the left");
                }
            if (w == 1920 && pct == 100)
            {
                await EverySettingOnce(prefs, settings, store, problems);
                // closed on a tab, then made again from the same settings file
                floaters.Open(PreferencesFeature.FloaterId);
                prefs.ShowCategory("moveview", "movement");
                prefs.ShowCategory("sound", "media");
                await Frames(2);
                floaters.Close(PreferencesFeature.FloaterId);
                await Frames(2);
                var again = new ShellRoot(new ShellController(strings, () => { })) { ScaleSink = _ => { } };
                rig.Viewport.AddChild(again);
                var next = PreferencesFeature.Install(again, new SettingsService(new TextStore { Text = store.Text }), () => 0, () => false);
                again.Shell.Floaters.Open(PreferencesFeature.FloaterId);
                await Frames(4);
                if (next.CurrentCategory != "sound" || next.CurrentTab != "media")
                    problems.Add($"the window came back on {next.CurrentCategory}/{next.CurrentTab}, not sound/media");
                next.ShowCategory("moveview");
                if (next.CurrentTab != "movement")
                    problems.Add($"Move & View came back on the {next.CurrentTab} tab, not movement");
            }
            rig.Viewport.QueueFree();
            await Frames(2);
        }
        UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), 100);
        _result["prefs_tabs"] = new { sizes, count = problems.Count, problems };
        foreach (var p in problems.Take(20))
            _failures.Add("preferences tabs: " + p);
        return _failures.Count == 0 ? 0 : 1;
    }

    private async Task EverySettingOnce(PreferencesPanel prefs, SettingsService settings, TextStore store, List<string> problems)
    {
        var all = prefs.FindChildren("*", "Control", true, false).OfType<Control>().ToList();
        int Count(string name) => all.Count(c => c.Name == name);
        foreach (var name in ThemePresets.CardIds.Select(i => "preset_" + i).Concat(ThemeSwatches.Accents.Select(a => "accent_" + a.Key))
                     .Concat(["accent_custom", "grid_accent", "pick_panel", "pick_bar", "pick_text", "pick_text2", "opacity_active", "opacity_inactive", "scale_dropdown", "import", "export"]))
            if (Count(name) != 1)
                problems.Add($"'{name}' is in the window {Count(name)} times");
        var changed = new List<PrefDef>();
        foreach (var def in PreferenceCatalog.All)
        {
            if (Count("pref_" + def.Key) != 1)
            {
                problems.Add($"the setting {def.Key} is in the window {Count("pref_" + def.Key)} times");
                continue;
            }
            prefs.ShowSetting(def.Key);
            await Frames(3);
            string Value() => Convert.ToString(prefs.Model.Value(def), CultureInfo.InvariantCulture) ?? "";
            string before = Value();
            switch (prefs.ControlFor(def.Key))
            {
                case CheckBox check:
                    check.ButtonPressed = !check.ButtonPressed;
                    break;
                case SpinBox spin:
                    spin.Value = spin.Value + 1 <= spin.MaxValue ? spin.Value + 1 : spin.Value - 1;
                    break;
                case HSlider slider:
                    slider.Value = slider.Value + slider.Step <= slider.MaxValue ? slider.Value + slider.Step : slider.Value - slider.Step;
                    break;
                case OptionButton option:
                    int other = option.Selected == 0 ? 1 : 0;
                    option.Select(other);
                    option.EmitSignal(OptionButton.SignalName.ItemSelected, (long)other);
                    break;
                case LineEdit line:
                    line.Text = def.Key == NewPrimSettings.TextureKey ? "0a1b2c3d-0000-4000-8000-0000000000a1" : "Example";
                    line.EmitSignal(LineEdit.SignalName.TextSubmitted, line.Text);
                    break;
                case Button button:
                    button.EmitSignal(BaseButton.SignalName.Pressed);
                    break;
                default:
                    problems.Add($"the setting {def.Key} has no control");
                    continue;
            }
            await Frames(1);
            if (Value() == before)
                problems.Add($"the control of {def.Key} did not change the setting (still {before})");
            else
                changed.Add(def);
        }
        var expected = changed.ToDictionary(d => d.Key, d => Convert.ToString(prefs.Model.Value(d), CultureInfo.InvariantCulture));
        prefs.Ok(confirmed: true);
        var reread = new PreferencesModel(new SettingsService(new TextStore { Text = store.Text }), "render");
        foreach (var def in changed)
            if (Convert.ToString(reread.Value(def), CultureInfo.InvariantCulture) != expected[def.Key])
                problems.Add($"OK did not write {def.Key}");
    }
}
