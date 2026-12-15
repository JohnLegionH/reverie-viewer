// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using Viewer.Shell;
using Viewer.Shell.Sound;

namespace Viewer.Godot;

/// <summary>
/// One ordinary Preferences page (General, Graphics, Chat, Move &amp; View, Privacy, Cache), drawn from the settings the catalogue lists for
/// it. Every control sends its change to the <see cref="PreferencesModel"/> (a preview that everything listening sees at once) and
/// shows what the model holds, so Cancel, Reset to defaults and a preset change all come back to the controls through the same path.
/// A setting that needs a restart carries its note under it; a setting kept per account is dimmed with a note until a login.
/// </summary>
public sealed partial class PrefPageView : ScrollContainer
{
    private static readonly int[] TextureSizes = [256, 512, 1024, 2048];
    private static readonly int[] TagModes = [0, 1, 2];

    private readonly StringTable _strings;
    private readonly Func<PreferencesModel> _model;
    private readonly Action<string, bool> _say;
    private readonly Dictionary<string, Action> _sync = new();
    private readonly List<Label> _accountNotes = new();
    private readonly Dictionary<string, Control> _controls = new();
    private readonly Func<UiSounds?> _sounds;
    private readonly Func<VideoPackPrefs?> _videoPack;
    private readonly Dictionary<UiSoundSlot, (Label Note, OptionButton Source)> _soundStatus = new();
    private double _statusAge;
    private bool _syncing;
    private readonly string _sectionsKey;

    /// <summary>The width of the label column on a settings row: the label, then its control right next to it.</summary>
    private const float LabelColumn = 250;

    public PrefPage Page { get; }

    /// <summary>The control for a setting by key (for the render cases and checks).</summary>
    public Control? ControlFor(string key) => _controls.GetValueOrDefault(key);

    /// <summary>The width the page's content needs to be shown whole, in interface units (the window may give it more).</summary>
    private readonly List<MaxWidthBox> _widthBoxes = new();
    private bool _compact;

    /// <summary>True in a window too narrow for the usual page width (see <see cref="MaxWidthBox.Compact"/>): the page asks only for what it needs.</summary>
    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            foreach (var box in _widthBoxes)
                box.Compact = value;
            FitOptions?.Invoke();
        }
    }

    private Action? FitOptions;

    public float NeededWidth => FindChild("page", false, false) is Control box ? box.GetCombinedMinimumSize().X : 0;

    public PrefPageView(StringTable strings, PrefPage page, Func<PreferencesModel> model, Action<string, bool> say,
        Func<int>? clearCache, Func<bool>? clearNames, Func<UiSounds?>? sounds = null, Func<VideoPackPrefs?>? videoPack = null)
    {
        _strings = strings;
        _sounds = sounds ?? (() => null);
        _videoPack = videoPack ?? (() => null);
        _model = model;
        _say = say;
        Page = page;
        Name = "page_" + page.ToString().ToLowerInvariant();
        SizeFlagsVertical = SizeFlags.ExpandFill;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        // a page wider than its place (a narrow window at a large interface size) scrolls sideways inside the window's margin, rather
        // than widening the window's content so that its right side runs under the border
        HorizontalScrollMode = ScrollMode.Auto;
        var box = new VBoxContainer { Name = "page", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        AddChild(box);
        _sectionsKey = page == PrefPage.Sound ? SoundSectionsKey : "prefs_" + page.ToString().ToLowerInvariant() + "_sections_open";
        Dictionary<string, VBoxContainer>? bodies = null;
        if (page == PrefPage.Sound)
            BuildSoundPage(box);
        else
            bodies = BuildStandardPage(box, page);
        if (page == PrefPage.Privacy && clearNames is not null)
            (bodies?.GetValueOrDefault("login") ?? box).AddChild(ConfirmedAction("clear_names", "prefs.privacy.clear", "prefs.privacy.clear.ask", "prefs.privacy.clear.yes", "prefs.privacy.clear.no",
                () => _strings.Get(clearNames() ? "prefs.privacy.cleared" : "prefs.privacy.none")));
        if (page == PrefPage.Cache && clearCache is not null)
            (bodies?.GetValueOrDefault("cache") ?? box).AddChild(ConfirmedAction("clear_cache", "prefs.cache.clear", "prefs.cache.clear.ask", "prefs.cache.clear.yes", "prefs.cache.clear.no",
                () => _strings.Get("prefs.cache.cleared", new Counted("count.entries", clearCache()))));
        Sync();
    }


    /// <summary>Shows what the model holds in every control (after any change, Cancel or Reset).</summary>
    public void Sync()
    {
        _syncing = true;
        foreach (var refresh in _sync.Values)
            refresh();
        bool account = !string.IsNullOrEmpty(_model().Account);
        foreach (var note in _accountNotes)
            note.Visible = !account;
        _syncing = false;
    }

    private void Edit(PrefDef def, object value)
    {
        if (_syncing)
            return;
        _model().Edit(def, value);
        Sync();
    }

    /// <summary>The note a setting carries under it, as a string key, or null: the backend's own notice, or that a change needs a restart or the next login.</summary>
    private static string? NoteKeyOf(PrefDef def) =>
        def.Key == Settings.GraphicsBackendKey ? "prefs.backend.notice"
        : def.Apply == PrefApply.Restart ? "prefs.note.restart"
        : def.Apply == PrefApply.NextUse ? "prefs.note.nextuse" : null;

    /// <summary>
    /// A page of the ordinary kind: its content kept to a readable width from the left edge, the settings under flat headers as
    /// <see cref="PreferencePageLayout"/> groups them, and the rarely used ones in a closed "More" that says what it holds. Returns each
    /// section's body by id, for the actions that belong in one.
    /// </summary>
    private Dictionary<string, VBoxContainer> BuildStandardPage(VBoxContainer box, PrefPage page)
    {
        var bodies = new Dictionary<string, VBoxContainer>();
        var content = PageRoot(box, page.ToString().ToLowerInvariant() + "_layout");
        foreach (var section in PreferencePageLayout.For(page))
        {
            var defs = section.Keys.Select(k => PreferenceCatalog.Find(k)!).ToList();
            Func<string>? summary = section.Collapsed
                ? () => _strings.Get(section.SummaryKey(page), defs.Select(ValueText).Cast<object>().ToArray())
                : null;
            Section(content, section.Id, section.Collapsed, summary, null, out var body, section.TitleKey(page));
            bodies[section.Id] = body;
            if (section.Scrolls)
                body.GetParent().SetMeta(FloaterFrame.ScrollsInsteadOfSizing, true);
            // one note for a section whose settings all need the same thing (a restart), rather than the same line under each
            var shared = defs.Select(NoteKeyOf).Where(n => n is not null && n != "prefs.backend.notice").GroupBy(n => n).FirstOrDefault(g => g.Count() >= 2)?.Key;
            if (shared is not null)
                body.AddChild(Caption(_strings.Get(shared), "note_" + defs.First(d => NoteKeyOf(d) == shared).Key));
            var inRow = section.InRowOfAnother;
            foreach (var def in defs.Where(d => !inRow.Contains(d.Key)))
                AddSetting(body, def, noteSuppressed: shared is not null && NoteKeyOf(def) == shared,
                    beside: section.Beside is { } pairs && pairs.TryGetValue(def.Key, out var other) ? PreferenceCatalog.Find(other) : null);
        }
        return bodies;
    }

    /// <summary>The page's content holder: kept to a readable width, with the shared inner padding all round. Returns the column the sections go in.</summary>
    private VBoxContainer PageRoot(VBoxContainer box, string name)
    {
        var width = new MaxWidthBox { Name = name + "_width", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddChild(width);
        _widthBoxes.Add(width);
        var margin = new MarginContainer { Name = name + "_margin" };
        foreach (var side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
            margin.AddThemeConstantOverride(side, (int)PanelPadding.Inner);
        width.AddChild(margin);
        var content = new VBoxContainer { Name = name + "_content", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", 6);
        margin.AddChild(content);
        return content;
    }

    /// <summary>Opens the closed section a setting is in (its "More"), so the row can be shown, scrolled to and focused.</summary>
    public void RevealSetting(string key)
    {
        foreach (var section in PreferencePageLayout.For(Page))
            if (section.Collapsed && section.Keys.Contains(key) && FindChild("section_" + section.Id + "_toggle", true, false) is Button { ButtonPressed: false } toggle)
                toggle.ButtonPressed = true;
    }

    /// <summary>A setting's value in words, for a closed section's summary line.</summary>
    private string ValueText(PrefDef def)
    {
        object? value = _model().Value(def);
        return def.Kind switch
        {
            PrefKind.Switch => _strings.Get(value is true ? "prefs.value.on" : "prefs.value.off"),
            PrefKind.Choice => _strings.Get("prefs.c." + def.Key + "." + value),
            PrefKind.Folder or PrefKind.Text => value as string ?? "",
            _ => Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("0.##", CultureInfo.CurrentCulture),
        };
    }

    /// <summary>A tick box for a switch setting: it follows the model and writes to it.</summary>
    private CheckBox MakeSwitch(PrefDef def, string label)
    {
        var check = new CheckBox { Name = "pref_" + def.Key, Text = label };
        check.AccessibilityName = label;
        check.Toggled += on => Edit(def, on);
        _sync[def.Key] = () =>
        {
            check.SetPressedNoSignal(_model().Value(def) is true);
            DisabledTip.Set(check, !_model().Enabled(def), def.Scope == PrefScope.PerAccount ? _strings.Get("prefs.note.account") : null);
        };
        return check;
    }

    /// <summary>One setting's row. <paramref name="beside"/> is a tick box drawn at the end of the same row (the official Move page puts
    /// the mouse-look sensitivity and Invert on one row, panel_preferences_move.xml).</summary>
    private void AddSetting(Node box, PrefDef def, bool noteSuppressed = false, PrefDef? beside = null)
    {
        string label = _strings.Get(def.LabelKey);
        Control control;
        if (def.Kind == PrefKind.Switch)
        {
            var check = MakeSwitch(def, label);
            if (beside is null)
                box.AddChild(check);
            else
            {
                // two tick boxes on one row
                var pair = new HBoxContainer { Name = "pair_" + def.Key };
                pair.AddThemeConstantOverride("separation", 24);
                pair.AddChild(check);
                var extra = MakeSwitch(beside, _strings.Get(beside.LabelKey));
                pair.AddChild(extra);
                _controls[beside.Key] = extra;
                box.AddChild(pair);
            }
            control = check;
        }
        else
        {
            var row = new HBoxContainer { Name = "row_" + def.Key };
            row.AddThemeConstantOverride("separation", 10);
            // a fixed label column on one line, the control right next to it; a hint that does not fit the label is the tooltip of both
            var caption = new Label { Text = label, CustomMinimumSize = new Vector2(LabelColumn, 0), AutowrapMode = TextServer.AutowrapMode.Off };
            caption.AccessibilityName = label;
            row.AddChild(caption);
            control = MakeValueControl(def, label);
            if (_strings.Has(def.LabelKey + ".tip"))
            {
                caption.TooltipText = _strings.Get(def.LabelKey + ".tip");
                caption.MouseFilter = MouseFilterEnum.Pass;
                control.TooltipText = caption.TooltipText;
            }
            row.AddChild(control);
            if (beside is not null)
            {
                // the tick box in a shared row may carry a shorter text (the official Move panel's is "Invert"); its accessible name stays whole
                string besideLabel = _strings.Get(beside.LabelKey);
                var extra = MakeSwitch(beside, besideLabel);
                if (_strings.Has(beside.LabelKey + ".beside"))
                    extra.Text = _strings.Get(beside.LabelKey + ".beside");
                row.AddChild(extra);
                _controls[beside.Key] = extra;
            }
            if (def.Kind == PrefKind.Folder)
                AddChooseFolder(row, def);
            box.AddChild(row);
        }
        _controls[def.Key] = control;
        string? note = noteSuppressed ? null : NoteKeyOf(def);
        if (note is not null)
            box.AddChild(Caption(_strings.Get(note), "note_" + def.Key));
        if (def.Key == Settings.GraphicsBackendKey && GraphicsBackendInfo.Status is { } backend)
        {
            // which backend is really running, and why it is not the one wanted when the wanted one could not start
            box.AddChild(Caption(backend.InUseText(_strings), "backend_inuse"));
            if (backend.NoticeText(_strings) is { } why)
                box.AddChild(Caption(why, "backend_why"));
        }
        if (def.Scope == PrefScope.PerAccount)
        {
            var account = Caption(_strings.Get("prefs.note.account"), "account_" + def.Key);
            _accountNotes.Add(account);
            box.AddChild(account);
        }
    }

    private Control MakeValueControl(PrefDef def, string label)
    {
        switch (def.Kind)
        {
            case PrefKind.Real when def.Key == UiSoundSettings.Volume.Key || def.Key == AudioLevels.Master.Key || def.Key == AudioLevels.Sounds.Key || def.Key == AudioLevels.Ambient.Key || def.Key == AudioLevels.Music.Key:
                return Slider("pref_" + def.Key, label, () => (double)_model().Value(def)!, v => Edit(def, v), def.Key);
            case PrefKind.Real when def.SliderStep > 0:
            {
                // an official slider with no number beside it; its horizontal slider does not answer the wheel. A value outside the
                // row's range (set in another window) shows at the end and stays as stored until the slider is moved.
                var slider = new HSlider { Name = "pref_" + def.Key, MinValue = def.Min, MaxValue = def.Max, Step = def.SliderStep, Scrollable = false,
                    CustomMinimumSize = new Vector2(140, 20), SizeFlagsVertical = SizeFlags.ShrinkCenter };
                slider.AccessibilityName = label;
                slider.ValueChanged += v => Edit(def, Math.Round(v, 3));
                _sync[def.Key] = () =>
                {
                    slider.SetValueNoSignal(Convert.ToDouble(_model().Value(def), CultureInfo.InvariantCulture));
                    slider.Editable = _model().Enabled(def);
                };
                return slider;
            }
            case PrefKind.Whole when def.Key == Settings.MaxTextureResolution.Key:
                return Options(def, label, TextureSizes.Select(s => s.ToString(CultureInfo.InvariantCulture)).ToList(),
                    () => Array.IndexOf(TextureSizes, (int)_model().Value(def)!), i => TextureSizes[i]);
            case PrefKind.Whole when def.Key == Settings.NameTagMode.Key:
                return Options(def, label, TagModes.Select(m => _strings.Get("prefs.c.avatar_name_tag_mode." + m)).ToList(),
                    () => Array.IndexOf(TagModes, (int)_model().Value(def)!), i => TagModes[i]);
            case PrefKind.Whole:
            case PrefKind.Real:
            {
                bool whole = def.Kind == PrefKind.Whole;
                // a real number keeps the two decimals it is stored with: the engine snaps a value to its step counted from the minimum,
                // so a step of 0.1 above a minimum of 0.01 made a typed 1.5 into 1.51; the arrows still move by 0.1
                // the two sound thresholds are shown and stepped in whole units (an amount of money, a percentage of health); they stay real numbers in the file
                bool wholeShown = whole || def.Key == Viewer.Shell.Sound.UiSoundSettings.MoneyThreshold.Key || def.Key == Viewer.Shell.Sound.UiSoundSettings.HealthThreshold.Key;
                var spin = new SpinBox { Name = "pref_" + def.Key, MinValue = def.Min, MaxValue = def.Max, Step = wholeShown ? 1 : 0.01, CustomArrowStep = wholeShown ? 0 : 0.1,
                    Rounded = wholeShown, CustomMinimumSize = new Vector2(110, 0) };
                spin.AccessibilityName = label;
                spin.ValueChanged += v => Edit(def, whole ? (object)(int)Math.Round(v) : wholeShown ? Math.Round(v) : Math.Round(v, 2));
                _sync[def.Key] = () =>
                {
                    spin.SetValueNoSignal(Convert.ToDouble(_model().Value(def), CultureInfo.InvariantCulture));
                    spin.Editable = _model().Enabled(def);
                };
                return spin;
            }
            case PrefKind.Choice:
            {
                var ids = def.Choices.ToList();
                var labels = ids.Select(id => _strings.Get("prefs.c." + def.Key + "." + id)).ToList();
                var option = Options(def, label, labels, () => ids.IndexOf((string)_model().Value(def)!), i => ids[i]);
                if (def.Key == Settings.GraphicsPresetKey)
                    option.SetItemDisabled(ids.IndexOf(GraphicsPresets.Custom), true);   // Custom is shown when the values stand for no preset; it is not chosen
                return option;
            }
            default:
            {
                var line = new LineEdit { Name = "pref_" + def.Key, CustomMinimumSize = new Vector2(160, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
                line.AccessibilityName = label;
                if (def.Kind == PrefKind.Folder)
                    line.PlaceholderText = _strings.Get("prefs.cache.placeholder");   // empty means the default folder
                line.TextSubmitted += text => Edit(def, text.Trim());
                line.FocusExited += () => Edit(def, line.Text.Trim());
                _sync[def.Key] = () => line.Text = _model().Value(def) as string ?? "";
                return line;
            }
        }
    }

    /// <summary>A Choose... button beside a folder setting's field: it opens the system's folder picker and puts the chosen folder in the field.</summary>
    private void AddChooseFolder(HBoxContainer row, PrefDef def)
    {
        var choose = new Button { Name = "choose_" + def.Key, Text = _strings.Get("prefs.cache.choose") };
        choose.AccessibilityName = choose.Text;
        var dialog = new FileDialog
        {
            Name = "choose_" + def.Key + "_dialog", FileMode = FileDialog.FileModeEnum.OpenDir, Access = FileDialog.AccessEnum.Filesystem,
            UseNativeDialog = true, Title = _strings.Get("prefs.cache.choose.title"),
        };
        dialog.DirSelected += dir => { Edit(def, dir.Trim()); Sync(); };
        choose.Pressed += () => dialog.PopupCentered(new Vector2I(700, 450));
        row.AddChild(choose);
        row.AddChild(dialog);
    }

    private OptionButton Options(PrefDef def, string label, List<string> texts, Func<int> selected, Func<int, object> valueAt)
    {
        var option = new OptionButton { Name = "pref_" + def.Key, CustomMinimumSize = new Vector2(160, 0) };
        option.AccessibilityName = label;
        foreach (var text in texts)
            option.AddItem(text);
        option.ItemSelected += i => Edit(def, valueAt((int)i));
        _sync[def.Key] = () =>
        {
            int i = selected();
            if (i >= 0)
                option.Select(i);
            option.Disabled = !_model().Enabled(def);
        };
        return option;
    }

    private Label Caption(string text, string name)
    {
        var l = new Label { Name = name, Text = text, ThemeTypeVariation = UiTheme.CaptionLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(120, 0) };
        l.AccessibilityName = text;
        return l;
    }

    /// <summary>A button that asks before it acts: pressing it shows the question with a yes and a no; the yes runs the action and reports its answer.</summary>
    private VBoxContainer ConfirmedAction(string name, string buttonKey, string askKey, string yesKey, string noKey, Func<string> run)
    {
        var holder = new VBoxContainer { Name = name };
        var button = new Button { Name = name + "_button", Text = _strings.Get(buttonKey) };
        button.AccessibilityName = button.Text;
        var ask = new HBoxContainer { Name = name + "_ask", Visible = false };
        var question = new Label { Text = _strings.Get(askKey), AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(120, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        question.AccessibilityName = question.Text;
        var yes = new Button { Name = name + "_yes", Text = _strings.Get(yesKey), ThemeTypeVariation = UiTheme.DangerButton };
        yes.AccessibilityName = yes.Text;
        var no = new Button { Name = name + "_no", Text = _strings.Get(noKey) };
        no.AccessibilityName = no.Text;
        ask.AddChild(question);
        ask.AddChild(yes);
        ask.AddChild(no);
        button.Pressed += () => ask.Visible = true;
        no.Pressed += () => ask.Visible = false;
        yes.Pressed += () =>
        {
            ask.Visible = false;
            _say(run(), false);
        };
        holder.AddChild(button);
        holder.AddChild(ask);
        return holder;
    }

    // ---------------- Sound: every interface sound, to hear and to choose ----------------

    /// <summary>A 0 to 1 level slider kept in step with the model under <paramref name="syncKey"/>.</summary>
    private HSlider Slider(string name, string label, Func<double> read, Action<double> write, string syncKey)
    {
        var slider = new HSlider { Name = name, MinValue = 0, MaxValue = 1, Step = 0.05, CustomMinimumSize = new Vector2(120, 20), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        slider.AccessibilityName = label;
        slider.ValueChanged += v =>
        {
            if (!_syncing)
                write(Math.Round(v, 2));
        };
        _sync[syncKey] = () => slider.SetValueNoSignal(read());
        return slider;
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
            return;
        RefreshVideoPackRow(delta);
        // a grid sound's answer arrives later than the edit that asked for it
        if (_soundStatus.Count == 0)
            return;
        _statusAge += delta;
        if (_statusAge < 0.5)
            return;
        _statusAge = 0;
        RefreshSoundStatus();
    }
}
