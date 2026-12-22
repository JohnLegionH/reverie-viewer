// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    private const float RememberedW = 300, RememberedH = 200;

    // Content of each scroll area minus the area's own size: what the window hides, measured directly (a window's own "needed size"
    // adds side-by-side scroll areas together, so it is not used here)
    private static (float X, float Y) FitHidden(FloaterFrame frame)
    {
        float outerX = 0, outerY = 0, innerX = 0, innerY = 0;
        foreach (var s in frame.FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>().Where(s => s.IsVisibleInTree()))
        {
            float x = 0, y = 0;
            foreach (var c in s.GetChildren().OfType<Control>().Where(c => c.Visible && c is not ScrollBar))
            {
                x = Math.Max(x, Math.Max(c.Size.X, c.GetCombinedMinimumSize().X) - s.Size.X);
                y = Math.Max(y, Math.Max(c.Size.Y, c.GetCombinedMinimumSize().Y) - s.Size.Y);
            }
            x = Math.Max(0, x); y = Math.Max(0, y);
            if (s.Name == "content_scroll") { outerX = x; outerY = y; }
            else { innerX = Math.Max(innerX, x); innerY = Math.Max(innerY, y); }
        }
        return (outerX + innerX, outerY + innerY);
    }

    /// <summary>
    /// Every window and every Preferences page in ten setups (three common screens at 100, 125 and 150 percent interface size, a
    /// large 150 percent view, and a small window, the large and small ones also with every window remembered at a small size), opened
    /// as a person opens them: where the main view has room for what a window holds, nothing may be hidden in its scroll areas, also
    /// when the window is opened a second time after being made small. Where the content cannot fit the view, the window must say it
    /// scrolls. The table of results goes to the file the argument names.
    /// </summary>
    private async Task<int> WindowFitRun(string outFile)
    {
        var rows = new StringBuilder("setup\twindow\tw\th\tneed_w\tneed_h\tview_w\tview_h\thid_w\thid_h\troom\thint\n");
        var problems = new List<string>();
        var overs = new List<string>();
        var args = OS.GetCmdlineUserArgs();
        // name, view width, view height (interface units), interface size percent, remembered (0/1)
        var configs = (Arg(args, "--tr-fit-configs=") ?? "view-1920x1009-100:1920:1009:100:0;view-2560x1369-150:2560:1369:150:0;view-2560x1369-150-remembered:2560:1369:150:1;view-683x492-150:683:492:150:0;view-683x492-150-remembered:683:492:150:1;view-1536x793-125:1536:793:125:0;view-1280x649-150:1280:649:150:0;view-1366x697-100:1366:697:100:0;view-1093x543-125:1093:543:125:0;view-911x441-150:911:441:150:0").Split(';');
        var strings = StringTable.English();
        ReverieRestyle.Enabled = true;
        foreach (var config in configs)
        {
            var parts = config.Split(':');
            string name = parts[0];
            int w = int.Parse(parts[1]), h = int.Parse(parts[2]), pct = int.Parse(parts[3]);
            bool remembered = parts[4] == "1";
            UiTheme.Apply(ThemePresets.Get(ThemePresets.Classic), pct);
            var rig = MakeRig(new Vector2I(w, h));   // interface units: the content scale only magnifies them
            var places = new FitPlaces();
            var controller = new ShellController(strings, () => { }, places);
            var shell = new ShellRoot(controller) { FixedClockText = TestClockText, ScaleSink = _ => { } };
            rig.Viewport.AddChild(shell);
            var settings = new SettingsService(null);
            var failed = new List<string>();
            void Try(string what, Action a) { try { a(); } catch (Exception e) { failed.Add(what + ": " + e.GetType().Name + " " + e.Message); } }
            var chat = ChatFeature.Install(shell, settings);
            PeopleFeature.Install(shell, settings, chat.Conversations);
            InventoryPanel inventory = InventoryFeature.Install(shell);
            Try("inventory", () => ExampleInventoryDrag(inventory, false));
            OutfitFeature.Install(shell);
            Try("itemprops", () => ExampleItemProperties(shell));
            var appearance = AppearanceFeature.Install(shell, redrawGapMs: 0);
            try { await ExampleAppearance(appearance, "appearance"); } catch (Exception e) { failed.Add("appearance: " + e.Message); }
            TravelFeature.Install(shell, settings);
            var notices = NotificationFeature.Install(shell);
            var interact = InteractFeature.Install(shell);
            PersonalLightingFeature.Install(shell, new Viewer.Core.World.PersonalLighting(), () => null);
            EditPanel? edit = null;
            Viewer.Shell.Build.EditController? controllerEdit = null;
            Try("build", () => controllerEdit = ExampleBuild(shell, strings, "build", p => edit = p));
            Try("pickers", () => edit!.TextureTab.AttachPickers(shell));
            Try("colour", () => ColourPickerWindow.Install(shell).Open(new ColourRequest("edit.picker.colour.title", new UiColour(0.8f, 0.3f, 0.2f), false, _ => { })));
            Try("grid", () => ExampleGridOptions(shell, strings, controllerEdit!));
            Try("addons", () => ExampleAddons(shell, strings, "addons"));
            Try("addon-ao", () => ExampleAddons(shell, strings, "addon-ao"));
            Try("addon-rlv", () => ExampleAddons(shell, strings, "addon-rlv"));
            Try("uploads", () => ExampleUploads(shell));
            Try("takefolder", () => ExampleTakeFolder(shell, strings));
            Try("trade-contents", () => ExampleTrade(interact, shell, "objectcontents"));
            Try("trade-buy", () => ExampleTrade(interact, shell, "buy"));
            Try("objectinfo", () => ExampleObjectInfo(notices, shell));
            Try("script", () => ExampleScript(shell, "script"));
            Try("notecard", () => ExampleNotecard(shell, false));
            Try("gesture", () => ExampleGesture(shell, strings));
            Try("gestures", () => ExampleGestureList(shell));
            Try("snapshot", () => { var sw = SnapshotFeature.Install(shell, settings); shell.Shell.Floaters.Open(SnapshotFeature.FloaterId); sw.ShowPreview(Backdrop()); });
            Try("queue", () => ExampleScriptQueue(shell, strings));
            var prefs = PreferencesFeature.Install(shell, settings, () => 0, () => false);
            HoverHeightFeature.Install(shell);
            Try("camera", () => ExampleCameraControls(shell, settings));
            shell.ShowWorldRows(true);
            shell.SetConnected(true);
            shell.SetBrand(ExampleBranding().Name);
            shell.SetLocation(new LocationParts(null, "Example Region", "128, 128, 30"));
            await Frames(8);
            var floaters = shell.Shell.Floaters;
            foreach (var spec in floaters.Specs.ToArray())
                floaters.Close(spec.Id, force: true);
            // the setup's own opens saved places: forget them, then (in a "remembered" setup) remember every window at a small size
            foreach (var spec in floaters.Specs)
            {
                if (remembered) places.Set(spec.Id, new UiRect(20, 20, RememberedW, RememberedH));
                else places.Remove(spec.Id);
            }
            interact.Land.Set(new[] { "name", "description", "owner", "area", "access_list", "ban_list", "group_only", "payment_required", "age_required", "pass_list", "pass_price", "pass_hours" }.Select(k => ("land." + k, k == "description" ? "An example parcel with a two line description of what is here." : "Example value")).ToArray());
            interact.Inspect.Set(new[] { ("inspect.name", "Example"), ("inspect.description", "An example object"), ("inspect.owner", "Test User"), ("inspect.creator", "Test User") });
            var screen = new Vector2(w, h);

            async Task Measure(string label, string id)
            {
                var frame = shell.Frames[id];
                var r = frame.GetGlobalRect();
                var hid = FitHidden(frame);
                if (shell.Dock.IsVisibleInTree() && r.Intersects(shell.Dock.GetGlobalRect()))
                    problems.Add($"{name} {label}: the window {r} lies over the dock {shell.Dock.GetGlobalRect()}");
                // what the contents need is measured from them, not taken from the window's own figure: a window that overstated its
                // need would then be allowed to hide content
                var need = r.Size + new Vector2(hid.X, hid.Y);
                // the room the view has: the largest a window can be is the main view itself
                // a window that hides nothing has shown that its contents fit, wherever it stands
                bool room = (hid.X <= 1 && hid.Y <= 1) || (need.X <= floaters.Bounds.W + 0.5f && need.Y <= floaters.FitHeight + 0.5f);
                string hint = frame.ScrollHintText();
                rows.AppendLine(string.Join('\t', name, label, F(r.Size.X), F(r.Size.Y), F(need.X), F(need.Y), F(floaters.Bounds.W), F(floaters.FitHeight), F(hid.X), F(hid.Y), room ? 1 : 0, hint.Length > 0 ? 1 : 0));
                if (room && (hid.X > 1 || hid.Y > 1))
                    problems.Add($"{name} {label}: the view has room ({need.X:0}x{need.Y:0} needed, {floaters.Bounds.W:0}x{floaters.FitHeight:0} view) but {hid.X:0} wide and {hid.Y:0} high is hidden in a window of {r.Size.X:0}x{r.Size.Y:0}");
                if (!room)
                    overs.Add($"{name} {label}: needs {need.X:0}x{need.Y:0}, view {floaters.Bounds.W:0}x{floaters.FitHeight:0}");
                if ((hid.X > 1 || hid.Y > 1) && hint.Length == 0)
                    problems.Add($"{name} {label}: content scrolls ({hid.X:0} wide, {hid.Y:0} high hidden) and the window does not say so");
            }
            // the words are those of the layout on the screen, and they start where the window's other text starts
            void Words(string label, FloaterFrame frame, string when)
            {
                string shown = frame.ShownScrollHint(), due = frame.ScrollHintText();
                if (shown != due)
                    problems.Add($"{name} {label}: {when} the window shows \"{shown}\" where its layout calls for \"{due}\"");
                if (shown.Length == 0 || frame.FindChild("scroll_hint", true, false) is not Label hint || frame.FindChild("content_scroll", true, false) is not ScrollContainer area)
                    return;
                float at = hint.GlobalPosition.X - area.GlobalPosition.X;
                if (Math.Abs(at - PanelPadding.Inner) > 0.5f)
                    problems.Add($"{name} {label}: the scroll words start {at:0.#} from the left, the window's text at {PanelPadding.Inner}");
            }
            // at the end of every scroll area and back at the top, one frame after each move
            async Task Scrolled(string label, FloaterFrame frame)
            {
                var areas = frame.FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>().Where(s => s.IsVisibleInTree()).ToArray();
                foreach (var s in areas) s.ScrollVertical = 1_000_000;
                await Frames(1);
                Words(label, frame, "scrolled to the end");
                foreach (var s in areas) s.ScrollVertical = 0;
                await Frames(1);
                Words(label, frame, "scrolled back to the top");
            }
            static string F(float v) => ((int)MathF.Round(v)).ToString();

            foreach (var spec in floaters.Specs.ToArray())
            {
                if (!floaters.Open(spec.Id)) continue;
                await Frames(1);
                Words(spec.Id, shell.Frames[spec.Id], "in its first frame");
                await Frames(8);
                Words(spec.Id, shell.Frames[spec.Id], "once fitted");
                await Scrolled(spec.Id, shell.Frames[spec.Id]);
                if (spec.Id == PreferencesFeature.FloaterId)
                {
                    await Measure(spec.Id, spec.Id);
                    foreach (var (category, tab) in PreferencesPanel.Categories.SelectMany(c => PreferenceTabs.Of(c).Select(t => (c, t))))
                    {
                        string page = category + "/" + tab;
                        prefs.ShowCategory(category, tab);
                        await Frames(1);
                        Words("preferences/" + page, shell.Frames[spec.Id], "in its first frame");
                        await Frames(4);
                        await Scrolled("preferences/" + page, shell.Frames[spec.Id]);
                        await Measure("preferences/" + page, spec.Id);
                    }
                    prefs.ShowCategory(PreferencesPanel.Categories[0], PreferenceTabs.Of(PreferencesPanel.Categories[0])[0]);
                }
                else
                    await Measure(spec.Id, spec.Id);
                if (remembered)
                {
                    // opened again after the person made it small: fitted again, not only at its first opening
                    floaters.Resize(spec.Id, RememberedW, RememberedH);
                    floaters.Close(spec.Id, force: true);
                    places.Set(spec.Id, new UiRect(20, 20, RememberedW, RememberedH));
                    floaters.Open(spec.Id);
                    await Frames(9);
                    await Measure(spec.Id + "#again", spec.Id);
                }
                floaters.Close(spec.Id, force: true);
                await Frames(1);
            }
            foreach (var f in failed)
                GD.Print("WINDOWFIT setup failed " + name + " " + f);
            if (failed.Count > 0)
                problems.Add($"{name}: setup failed for {string.Join("; ", failed)}");
            rig.Viewport.QueueFree();
            await Frames(3);
        }
        File.WriteAllText(outFile, rows.ToString());
        File.WriteAllLines(outFile + ".over.txt", overs);
        _result["windowfit"] = new { rows = rows.ToString().Split('\n').Length - 2, cannot_fit = overs.Count };
        _failures.AddRange(problems);
        return _failures.Count == 0 ? 0 : 1;
    }
}

internal sealed class FitPlaces : IFloaterPlaces
{
    private readonly Dictionary<string, UiRect> _p = new();
    public UiRect? Get(string id) => _p.TryGetValue(id, out var r) ? r : null;
    public void Set(string id, UiRect rect) => _p[id] = rect;
    public void Remove(string id) => _p.Remove(id);
}
