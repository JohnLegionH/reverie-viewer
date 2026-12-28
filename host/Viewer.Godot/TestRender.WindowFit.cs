// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Building;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    private const float RememberedW = 300, RememberedH = 200;
    // the empty height a window that was just opened may have: the larger of these
    private const float EmptyAllowed = 32, EmptyShare = 0.1f;

    // Content of each scroll area minus the area's own size: what the window hides, measured directly (a window's own "needed size"
    // adds side-by-side scroll areas together, so it is not used here)
    private static (float X, float Y) FitHidden(FloaterFrame frame)
    {
        float outerX = 0, outerY = 0, innerX = 0, innerY = 0;
        foreach (var s in frame.FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>().Where(s => s.IsVisibleInTree()))
        {
            if (s.HasMeta(FloaterFrame.ScrollingList))
                continue;   // a long list scrolls inside itself: checked for its rows instead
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

    // the controls a person reads or uses that are cut off by the window or by a scroll area, a list's rows aside
    private static List<string> FitCutOff(FloaterFrame frame)
    {
        var cut = new List<string>();
        foreach (var node in frame.FindChildren("*", "Control", true, false))
        {
            if (node is not Control c || node is ScrollBar || node is not (BaseButton or LineEdit or global::Godot.Label or Slider or SpinBox) || !c.IsVisibleInTree() || c.Size.Y < 1)
                continue;
            var clip = frame.GetGlobalRect();
            bool listed = false;
            for (Node? up = c.GetParent(); up is not null && up != frame && !listed; up = up.GetParent())
            {
                if (up is not ScrollContainer area)
                    continue;
                listed = area.HasMeta(FloaterFrame.ScrollingList);
                clip = clip.Intersection(area.GetGlobalRect());
            }
            if (!listed && !clip.Grow(1).Encloses(c.GetGlobalRect()))
                cut.Add(c.Name.ToString());
        }
        return cut;
    }

    // the height under the last thing drawn in the window's content: measured from what is there, not from the window's own
    // figure, which was once too tall itself. Wrapped text counts the lines it has, not the box it was given.
    private static float FitEmptyBelow(FloaterFrame frame)
    {
        if (frame.FindChild("content_scroll", true, false) is not ScrollContainer scroll || !scroll.IsVisibleInTree())
            return 0;
        float top = scroll.GetGlobalRect().Position.Y, lowest = top;
        void Visit(Node node)
        {
            foreach (var child in node.GetChildren())
            {
                if (child is not Control { Visible: true } c || c is ScrollBar)
                    continue;
                var r = c.GetGlobalRect();
                if (c is global::Godot.Label { VerticalAlignment: VerticalAlignment.Top } label)
                {
                    int lines = label.Text.Length == 0 ? 0 : label.GetLineCount();
                    float text = Enumerable.Range(0, lines).Sum(i => (float)label.GetLineHeight(i)) + Math.Max(0, lines - 1) * label.GetThemeConstant("line_spacing");
                    lowest = Math.Max(lowest, r.Position.Y + Math.Min(text, r.Size.Y));
                }
                else if (c is global::Godot.Label or BaseButton or LineEdit or TextEdit or ItemList or Tree or Slider or SpinBox or TextureRect or SubViewportContainer
                    or RichTextLabel or ProgressBar or Separator || c is ScrollContainer || c.GetChildren().OfType<Control>().All(k => !k.Visible) && c.GetType() != typeof(Control))
                    lowest = Math.Max(lowest, r.End.Y);
                else
                    Visit(c);
            }
        }
        Visit(scroll);
        return Math.Max(0, scroll.GetGlobalRect().End.Y - PanelPadding.Inner - lowest);
    }

    private const int ShortRows = 2;

    // the height of the first rows of a list, rows not there yet counted as one button each
    private static float FitRows(ScrollContainer area, Container body, int count)
    {
        var rows = body.GetChildren().OfType<Control>().Where(c => c.Visible && !c.IsQueuedForDeletion()).Take(FloaterFrame.ListRows).Select(r => r.GetCombinedMinimumSize().Y).ToArray();
        float row = rows.Length > 0 ? rows.Max()
            : area.GetThemeStylebox("normal", "Button").GetMinimumSize().Y + area.GetThemeFont("font", "Button").GetHeight(area.GetThemeFontSize("font_size", "Button"));
        return rows.Take(count).Sum() + row * Math.Max(0, count - rows.Length) + body.GetThemeConstant("separation") * (count - 1);
    }

    // a list keeps six rows; only a view too short for everything takes rows from it, never under two, and before any page scrolls.
    // Where it or any area holds more than it shows, an ordinary scroll bar is there
    private static IEnumerable<string> FitScrollFaults(FloaterFrame frame, bool viewShort = false, bool pageHides = false)
    {
        foreach (var s in frame.FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>().Where(s => s.IsVisibleInTree()))
        {
            var body = s.GetChildren().OfType<Control>().FirstOrDefault(c => c.Visible && c is not ScrollBar);
            if (body is null)
                continue;
            if (s.VerticalScrollMode != ScrollContainer.ScrollMode.Disabled && body.Size.Y - s.Size.Y > 1 && !s.GetVScrollBar().Visible)
                yield return $"'{s.Name}' holds more than it shows and has no scroll bar";
            if (!s.HasMeta(FloaterFrame.ScrollingList) || body is not Container list)
                continue;
            float full = FitRows(s, list, FloaterFrame.ListRows), least = FitRows(s, list, ShortRows);
            if (s.Size.Y < least - 1)
                yield return $"the list '{s.Name}' is {s.Size.Y:0} high, under its {ShortRows} rows of {least:0}";
            else if (!viewShort && s.Size.Y < full - 1)
                yield return $"the list '{s.Name}' is {s.Size.Y:0} high, under its {FloaterFrame.ListRows} rows of {full:0}";
            if (pageHides && s.Size.Y > least + 1)
                yield return $"a page scrolls while the list '{s.Name}' still has rows to give ({s.Size.Y:0} high, {least:0} at {ShortRows} rows)";
        }
    }

    // what arrives in a window after it has opened: a row under its contents, and rows in a list that was empty
    private static Control? FitLateRow(FloaterFrame frame)
    {
        Node? at = frame.FindChild("content_pad", true, false)?.GetChildOrNull<Node>(0);
        while (at is ScrollContainer area)
            at = area.GetChildren().OfType<Control>().FirstOrDefault(c => c is not ScrollBar);
        if (at is not BoxContainer { Vertical: true } box)
            return null;
        var late = new Button { Name = "late_row", CustomMinimumSize = new Vector2(0, 80) };
        box.AddChild(late);
        return late;
    }

    // the height the long lists of a window have given up
    private static float FitGiven(FloaterFrame frame) => frame.FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>()
        .Where(a => a.HasMeta(FloaterFrame.ScrollingList) && a.IsVisibleInTree()).Sum(a => Math.Max(0, FitRows(a, a.GetChildren().OfType<Container>().First(), FloaterFrame.ListRows) - a.Size.Y));

    // every other page of a window with tabs, chosen as a person chooses it
    private async Task FitEachTab(FloaterFrame frame, Func<string, Task> measure)
    {
        var buttons = frame.FindChildren("tab_*", "Button", true, false).OfType<Button>().Where(b => b.IsVisibleInTree()).Select(b => b.Name.ToString()).ToArray();
        var pressed = buttons.FirstOrDefault(n => frame.FindChild(n, true, false) is Button { ButtonPressed: true });
        foreach (var name in buttons)
        {
            (frame.FindChild(name, true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
            await Frames(4);
            await measure(name);
        }
        if (pressed is not null)
            (frame.FindChild(pressed, true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        foreach (var tabs in frame.FindChildren("*", "TabContainer", true, false).OfType<TabContainer>().Where(t => t.IsVisibleInTree()).ToArray())
        {
            int was = tabs.CurrentTab;
            for (int i = 0; i < tabs.GetTabCount(); i++)
            {
                tabs.CurrentTab = i;
                await Frames(4);
                await measure("page" + i);
            }
            tabs.CurrentTab = was;
        }
        await Frames(2);
    }

    private sealed record FitSetup(SubViewport Viewport, ShellRoot Shell, FitPlaces Places, PreferencesPanel Preferences, FloaterManager Floaters, List<string> Failed);

    /// <summary>The viewer's shell with every window installed and none open, in a view of this size at this interface size.</summary>
    private async Task<FitSetup> FitShell(StringTable strings, int w, int h, int pct, bool remembered)
    {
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
        var travel = TravelFeature.Install(shell, settings);
        Try("places", () => ExamplePlaces(travel.Places, full: true));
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
        Try("addon-ao", () => ExampleAddons(shell, strings, "addon-ao-full"));
        Try("addon-rlv", () => ExampleAddons(shell, strings, "addon-rlv"));
        Try("uploads", () => ExampleUploads(shell, "upload-model-rig-warn"));   // a rigged file with a long list of warnings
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
            if (remembered) { places.Remove(spec.Id); places.Set(spec.Id, new UiRect(20, 20, RememberedW, RememberedH)); }
            else places.Remove(spec.Id);
        }
        interact.Land.Set(new[] { "name", "description", "owner", "area", "access_list", "ban_list", "group_only", "payment_required", "age_required", "pass_list", "pass_price", "pass_hours" }.Select(k => ("land." + k, k == "description" ? "An example parcel with a two line description of what is here." : "Example value")).ToArray());
        interact.Inspect.Set(new[] { ("inspect.name", "Example"), ("inspect.description", "An example object"), ("inspect.owner", "Test User"), ("inspect.creator", "Test User") });
        return new FitSetup(rig.Viewport, shell, places, prefs, floaters, failed);
    }

    /// <summary>
    /// Every window and every Preferences page in ten setups (three common screens at 100, 125 and 150 percent interface size, a
    /// large 150 percent view, and a small window, the large and small ones also with every window remembered at a small size), opened
    /// as a person opens them: where the main view has room for what a window holds, nothing may be hidden in its scroll areas, also
    /// on every tab; a window the person then makes small opens at that size again. Wherever more is held than shown, an ordinary scroll
    /// bar is there, and a long list shows its rows. The table of results goes to the file the argument names.
    /// </summary>
    private async Task<int> WindowFitRun(string outFile)
    {
        var rows = new StringBuilder("setup\twindow\tw\th\tneed_w\tneed_h\tview_w\tview_h\thid_w\thid_h\troom\n");
        var problems = new List<string>();
        var overs = new List<string>();
        var opened = new StringBuilder("setup\twindow\tw\th\tneed_w\tneed_h\tempty_h\troomy\n");
        var args = CaseArgs ?? OS.GetCmdlineUserArgs();   // a served case has arguments of its own
        // name, view width, view height (interface units), interface size percent, remembered (0/1)
        var configs = (Arg(args, "--tr-fit-configs=") ?? "view-1920x1009-100:1920:1009:100:0;view-1920x1080-100:1920:1080:100:0;view-2560x1369-100:2560:1369:100:0;view-2560x1369-100-remembered:2560:1369:100:1;view-2560x1369-150:2560:1369:150:0;view-2560x1369-150-remembered:2560:1369:150:1;view-683x492-150:683:492:150:0;view-683x492-150-remembered:683:492:150:1;view-1536x793-125:1536:793:125:0;view-1280x649-150:1280:649:150:0;view-1366x697-100:1366:697:100:0;view-1093x543-125:1093:543:125:0;view-911x441-150:911:441:150:0").Split(';');
        var strings = StringTable.English();
        ReverieRestyle.Enabled = true;
        // --tr-fit-part=i/n runs every nth setup from the ith on, so that the whole set fits the case's time limit in n runs
        var share = (Arg(args, "--tr-fit-part=") ?? "0/1").Split('/');
        int part = int.Parse(share[0]), of = int.Parse(share[1]);
        var mine = configs.Where((_, i) => i % of == part).ToArray();
        foreach (var config in mine)
        {
            var parts = config.Split(':');
            string name = parts[0];
            int w = int.Parse(parts[1]), h = int.Parse(parts[2]), pct = int.Parse(parts[3]);
            bool remembered = parts[4] == "1";
            var (viewport, shell, places, prefs, floaters, failed) = await FitShell(strings, w, h, pct, remembered);
            var screen = new Vector2(w, h);

            async Task Measure(string label, string id)
            {
                var frame = shell.Frames[id];
                var r = frame.GetGlobalRect();
                var hid = FitHidden(frame);
                bool theirs = label.EndsWith("#oldmark") && r.Size.Y <= floaters.SpecOf(id)!.MinSize.H;   // their own place, not grown: it stays
                if (!theirs && shell.Dock.IsVisibleInTree() && r.Intersects(shell.Dock.GetGlobalRect()))
                    problems.Add($"{name} {label}: the window {r} lies over the dock {shell.Dock.GetGlobalRect()}");
                // what the contents need is measured from them, not taken from the window's own figure: a window that overstated its
                // need would then be allowed to hide content
                var need = r.Size + new Vector2(hid.X, hid.Y);
                // the room the view has: the largest a window can be is the main view itself
                // a window that hides nothing has shown that its contents fit, wherever it stands
                var cut = FitCutOff(frame);
                bool room = (hid.X <= 1 && hid.Y <= 1) || (need.X <= floaters.Bounds.W + 0.5f && need.Y <= floaters.FitHeight + 0.5f);
                rows.AppendLine(string.Join('\t', name, label, F(r.Size.X), F(r.Size.Y), F(need.X), F(need.Y), F(floaters.Bounds.W), F(floaters.FitHeight), F(hid.X), F(hid.Y), room ? 1 : 0));
                if (room && (hid.X > 1 || hid.Y > 1))
                    problems.Add($"{name} {label}: the view has room ({need.X:0}x{need.Y:0} needed, {floaters.Bounds.W:0}x{floaters.FitHeight:0} view) but {hid.X:0} wide and {hid.Y:0} high is hidden in a window of {r.Size.X:0}x{r.Size.Y:0}");
                if (room && cut.Count > 0)
                    problems.Add($"{name} {label}: the view has room but {cut.Count} controls are cut off in a window of {r.Size.X:0}x{r.Size.Y:0}: {string.Join(", ", cut.Take(5))}");
                if (!room)
                    overs.Add($"{name} {label}: needs {need.X:0}x{need.Y:0}, view {floaters.Bounds.W:0}x{floaters.FitHeight:0}");
                bool viewShort = need.Y + FitGiven(frame) > floaters.FitHeight + 0.5f || r.Size.Y >= floaters.FitHeight - 0.5f;
                foreach (var fault in FitScrollFaults(frame, viewShort, viewShort && hid.Y > 1))
                    problems.Add($"{name} {label}: {fault}");
            }
            static string F(float v) => ((int)MathF.Round(v)).ToString();

            // a window the person has not sized opens just big enough for what it holds (RoomyWindows aside)
            void Opened(string label, string id)
            {
                var frame = shell.Frames[id];
                var r = frame.GetGlobalRect();
                var need = frame.NeededSize();
                float empty = FitEmptyBelow(frame);
                string? roomy = RoomyWindows.ReasonFor(id);
                opened.AppendLine(string.Join('\t', name, label, F(r.Size.X), F(r.Size.Y), F(need.X), F(need.Y), F(empty), roomy is null ? "" : "yes"));
                if (roomy is null && empty > Math.Max(EmptyAllowed, r.Size.Y * EmptyShare))
                    problems.Add($"{name} {label}: the window opened {r.Size.Y:0} high for {need.Y:0} of content, {empty:0} of it empty");
            }

            foreach (var spec in floaters.Specs.ToArray())
            {
                if (!floaters.Open(spec.Id)) continue;
                // measured before the engine has laid it out, a window must not ask for more height than it does afterwards:
                // wrapped text has no width yet and would be counted a few words to a line
                float early = shell.Frames[spec.Id].NeededSize().Y;
                await Frames(9);
                float settled = shell.Frames[spec.Id].NeededSize().Y;
                if (spec.Id != PreferencesFeature.FloaterId && early > settled + EmptyAllowed)
                    problems.Add($"{name} {spec.Id}: measured before layout it asks for {early:0} high, laid out for {settled:0}");
                if (!remembered)
                    Opened(spec.Id, spec.Id);
                // measuring a window moves nothing the person has scrolled
                var areas = shell.Frames[spec.Id].FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>().Where(a => a.IsVisibleInTree()).ToArray();
                foreach (var area in areas)
                    area.ScrollVertical = int.MaxValue / 2;
                var at = areas.Select(a => a.ScrollVertical).ToArray();
                shell.Frames[spec.Id].NeededSize(shortLists: true);
                shell.Frames[spec.Id].NeededSize();
                for (int i = 0; i < areas.Length; i++)
                    if (areas[i].ScrollVertical != at[i])
                        problems.Add($"{name} {spec.Id}: measuring moved '{areas[i].Name}' from {at[i]} to {areas[i].ScrollVertical}");
                foreach (var area in areas)
                    area.ScrollVertical = 0;
                if (spec.Id == PreferencesFeature.FloaterId)
                {
                    await Measure(spec.Id, spec.Id);
                    foreach (var (category, tab) in PreferencesPanel.Categories.SelectMany(c => PreferenceTabs.Of(c).Select(t => (c, t))))
                    {
                        string page = category + "/" + tab;
                        prefs.ShowCategory(category, tab);
                        await Frames(5);
                        await Measure("preferences/" + page, spec.Id);
                        // and a row that arrives on the tab after it was shown
                        var shown = category == "interface"
                            ? prefs.FindChild("scroll_" + tab, true, false) as ScrollContainer
                            : prefs.PageView(Enum.Parse<PrefPage>(category, true), tab);
                        if (shown?.GetChildren().OfType<VBoxContainer>().FirstOrDefault() is { } box)
                        {
                            var late = new Button { Name = "late_row", CustomMinimumSize = new Vector2(0, 80) };
                            box.AddChild(late);
                            await Frames(12);
                            await Measure("preferences/" + page + "#late", spec.Id);
                            box.RemoveChild(late);
                            late.QueueFree();
                            await Frames(2);
                        }
                        else
                            problems.Add($"{name} preferences/{page}: no tab page to add a late row to");
                    }
                    prefs.ShowCategory(PreferencesPanel.Categories[0], PreferenceTabs.Of(PreferencesPanel.Categories[0])[0]);
                }
                else
                {
                    await Measure(spec.Id, spec.Id);
                    await FitEachTab(shell.Frames[spec.Id], tab => Measure(spec.Id + "/" + tab, spec.Id));
                }
                // a size the viewer saved by itself, too tall for the contents, is put right at the next opening
                if (name == "view-1920x1009-100" && floaters.RectOf(spec.Id) is { } asOpened)
                {
                    floaters.Close(spec.Id, force: true);
                    places.Remove(spec.Id);
                    places.Set(spec.Id, asOpened with { H = Math.Min(asOpened.H + 200, floaters.FitHeight) });
                    floaters.Open(spec.Id);
                    await Frames(9);
                    Opened(spec.Id + "#saved", spec.Id);
                }
                // contents that arrive after the window opened: it is sized for them, and an empty list keeps its rows
                if (spec.Id != PreferencesFeature.FloaterId)
                {
                    floaters.Close(spec.Id, force: true);
                    places.Remove(spec.Id);
                    var emptied = shell.Frames[spec.Id].FindChildren("*", "ScrollContainer", true, false).OfType<ScrollContainer>()
                        .Where(a => a.HasMeta(FloaterFrame.ScrollingList)).SelectMany(a => a.GetChildren().OfType<Container>())
                        .Select(body => (Body: body, Rows: body.GetChildren().ToArray())).ToList();
                    foreach (var (body, held) in emptied)
                        foreach (var row in held)
                            body.RemoveChild(row);
                    floaters.Open(spec.Id);
                    await Frames(9);
                    if (emptied.Count > 0)
                        await Measure(spec.Id + "#empty", spec.Id);
                    foreach (var (body, held) in emptied)
                        foreach (var row in held)
                            body.AddChild(row);
                    var late = FitLateRow(shell.Frames[spec.Id]);
                    await Frames(12);
                    if (late is not null || emptied.Count > 0)
                        await Measure(spec.Id + "#late", spec.Id);
                    late?.GetParent().RemoveChild(late);
                    late?.QueueFree();
                    await Frames(2);
                }
                // a size saved by an earlier version, with no note of what showed, opens with everything showing
                if (remembered && spec.Resizable)
                {
                    floaters.Close(spec.Id, force: true);
                    places.Remove(spec.Id);
                    places.Set(spec.Id, new UiRect(20, 20, RememberedW, RememberedH));
                    places.SetChosen(spec.Id, true);
                    floaters.Open(spec.Id);
                    await Frames(9);
                    await Measure(spec.Id + "#oldmark", spec.Id);
                }
                if (remembered && spec.Resizable)
                {
                    // the person drags it small: it opens as they left it, with its scroll bars
                    floaters.Resize(spec.Id, RememberedW, RememberedH);
                    var left = floaters.RectOf(spec.Id);
                    floaters.Close(spec.Id, force: true);
                    floaters.Open(spec.Id);
                    await Frames(9);
                    var now = floaters.RectOf(spec.Id);
                    if (now is null || left is null || now.Value.W != left.Value.W || now.Value.H != left.Value.H)
                        problems.Add($"{name} {spec.Id}#again: dragged to {left?.W:0}x{left?.H:0}, reopened at {now?.W:0}x{now?.H:0}");
                    foreach (var fault in FitScrollFaults(shell.Frames[spec.Id]).Where(f => f.Contains("scroll bar")))
                        problems.Add($"{name} {spec.Id}#again: {fault}");
                }
                floaters.Close(spec.Id, force: true);
                await Frames(1);
            }
            if (name == "view-1920x1009-100")
                await FitLateDetails(shell, floaters, places, name, problems);
            foreach (var f in failed)
                GD.Print("WINDOWFIT setup failed " + name + " " + f);
            if (failed.Count > 0)
                problems.Add($"{name}: setup failed for {string.Join("; ", failed)}");
            viewport.QueueFree();
            await Frames(3);
        }
        if (part == 0)
            await UploadWindowReviewChecks(strings, problems);
        File.WriteAllText(outFile, rows.ToString());
        File.WriteAllText(outFile + ".opened.tsv", opened.ToString());
        File.WriteAllLines(outFile + ".over.txt", overs);
        _result["windowfit"] = new { rows = rows.ToString().Split('\n').Length - 2, cannot_fit = overs.Count, part = $"{part}/{of}", setups = mine.Length, all_setups = configs.Length };
        _failures.AddRange(problems);
        return _failures.Count == 0 ? 0 : 1;
    }
}

public partial class TestRender
{
    /// <summary>What the upload window must also do, which no picture shows: a window made larger is not made smaller by a rigged file;
    /// a mesh with no skin weights is drawn at the size it is uploaded at; an avatar view that cannot draw says so.</summary>
    private async Task UploadWindowReviewChecks(StringTable strings, List<string> problems)
    {
        var (viewport, shell, _, _, floaters, _) = await FitShell(strings, 1920, 1080, 100, remembered: false);
        var panel = (ModelUploadPanel)shell.FindChild("upload_model_panel", true, false);
        floaters.Open(ModelFeature.ModelFloaterId);
        await Frames(6);
        floaters.Resize(ModelFeature.ModelFloaterId, 1100, 900);
        var large = floaters.RectOf(ModelFeature.ModelFloaterId)!.Value;
        ModelFeature.OpenWindow(shell, panel);
        await Frames(9);
        if (floaters.RectOf(ModelFeature.ModelFloaterId) is not { } now || now.W < large.W || now.H < large.H)
            problems.Add($"upload: opening a rigged file made the window smaller than the person's {large.W:0}x{large.H:0}");

        var box = ExampleTexturedModel(false);
        var skin = new ModelSkin([], [], System.Numerics.Matrix4x4.CreateScale(10));
        var bound = box with { Meshes = box.Meshes.Select(m => m with { Skin = skin }).ToArray() };
        var plain = new ModelPreview(box, 96, _ => null);
        var scaled = new ModelPreview(bound, 96, _ => null);
        shell.AddChild(plain); shell.AddChild(scaled);
        if (!(Math.Abs(scaled.Radius - plain.Radius * 10) < 0.01f * plain.Radius))
            problems.Add($"upload: a mesh bound at ten times its size is framed at {scaled.Radius:0.##}, not {plain.Radius * 10:0.##}");
        plain.QueueFree(); scaled.QueueFree();

        var avatar = new ModelAvatarPreview(box, Task.FromResult<Viewer.Godot.Presentation.AvatarPresenter.LoadedBody?>(null), 96);
        int told = 0;
        avatar.Unavailable += () => told++;
        shell.AddChild(avatar);
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (!avatar.Failed && wait.Elapsed < TimeSpan.FromSeconds(30))
            await Frames(1);
        await Frames(3);
        if (!avatar.Failed || told != 1) problems.Add($"upload: an avatar view with no avatar failed {avatar.Failed} and said so {told} times");
        avatar.QueueFree();
        viewport.QueueFree();
        await Frames(3);
    }
}

internal sealed class FitPlaces : IFloaterPlaces
{
    private readonly Dictionary<string, UiRect> _p = new();
    public UiRect? Get(string id) => _p.TryGetValue(id, out var r) ? r : null;
    public void Set(string id, UiRect rect) => _p[id] = rect;
    public void Remove(string id) { _p.Remove(id); _chosen.Remove(id); _part.Remove(id); _sized.Remove(id); }
    private readonly HashSet<string> _part = new();
    public bool ShowedAll(string id) => !_part.Contains(id);
    public void SetShowedAll(string id, bool all) { if (all) _part.Remove(id); else _part.Add(id); }
    private readonly HashSet<string> _chosen = new();
    public bool IsChosen(string id) => _chosen.Contains(id);
    public void SetChosen(string id, bool chosen) { if (chosen) _chosen.Add(id); else _chosen.Remove(id); }
    private readonly HashSet<string> _sized = new();
    public bool IsSized(string id) => _chosen.Contains(id) && _sized.Contains(id);
    public void SetSized(string id, bool sized) { if (sized) _sized.Add(id); else _sized.Remove(id); }
}
