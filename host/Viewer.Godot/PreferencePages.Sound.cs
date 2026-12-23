// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Viewer.Core.Media.Packs;
using Viewer.Shell;
using Viewer.Shell.Sound;

namespace Viewer.Godot;

/// <summary>
/// A container that gives its one child the room it asks for but never more than <see cref="MaxWidth"/> across, from the left edge, so a
/// page keeps a readable line length in a wide window (the label and its control stay side by side instead of a gap opening between them).
/// </summary>
public sealed partial class MaxWidthBox : Container
{
    /// <summary>The widest the child is made, in interface units.</summary>
    public float MaxWidth { get; set; } = 500;

    private bool _compact;

    /// <summary>
    /// False (the usual): every page asks for MaxWidth, so the window keeps its width from page to page. True, in a window too narrow for
    /// that: the page asks only for what its content needs, so it is shown whole instead of scrolling sideways.
    /// </summary>
    public bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value)
                return;
            _compact = value;
            UpdateMinimumSize();
        }
    }

    public override Vector2 _GetMinimumSize()
    {
        var min = Vector2.Zero;
        foreach (var node in GetChildren())
            if (node is Control { Visible: true } c)
                min = min.Max(c.GetCombinedMinimumSize());
        // every page asks for the same width, so the window does not change width from page to page (unless compact)
        if (!_compact)
            min.X = Math.Max(min.X, MaxWidth);
        return min;
    }

    public override void _Notification(int what)
    {
        if (what != NotificationSortChildren)
            return;
        foreach (var node in GetChildren())
            if (node is Control { Visible: true } c)
                FitChildInRect(c, new Rect2(0, 0, Math.Min(Size.X, Math.Max(MaxWidth, c.GetCombinedMinimumSize().X)), Size.Y));
    }
}

/// <summary>
/// The Preferences > Sound tabs: Volume (one row a level: name, slider, value, mute; then the option switches), Media (auto-play, own
/// network, video pack), and the interface sounds as compact tables split by subject over three tabs, with the two thresholds beside the
/// money and pain sounds. The settings, their keys and their saved values are the catalogue's; only the layout is here.
/// </summary>
public sealed partial class PrefPageView
{
    private static readonly UiSoundSource[] Sources = [UiSoundSource.Grid, UiSoundSource.Off];
    private const float NameColumn = 150;

    private void BuildSoundPage(VBoxContainer box)
    {
        var page = PageRoot(box, "sound");
        switch (Tab)
        {
            case "volume": BuildVolumeTab(page); break;
            case "media": BuildMediaTab(page); break;
            default: BuildSoundListTab(page); break;
        }
    }

    private void BuildVolumeTab(VBoxContainer page)
    {
        // Volume: one row each (name, slider, value, mute), as the official viewer's Sound & Media tab
        Section(page, "volume", out var volume);
        var rows = new GridContainer { Name = "sound_volumes", Columns = 4, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("h_separation", 10);
        rows.AddThemeConstantOverride("v_separation", 4);
        volume.AddChild(rows);
        AddVolumeRow(rows, "master", AudioLevels.Master.Key, AudioLevels.MuteMaster.Key);
        AddVolumeRow(rows, "sounds", AudioLevels.Sounds.Key, AudioLevels.MuteSounds.Key);
        AddVolumeRow(rows, "ambient", AudioLevels.Ambient.Key, AudioLevels.MuteAmbient.Key);
        AddVolumeRow(rows, "music", AudioLevels.Music.Key, AudioLevels.MuteMusic.Key);
        AddVolumeRow(rows, "interface", UiSoundSettings.Volume.Key, UiSoundSettings.MuteAll.Key);

        // Options: plain tick boxes, one to a line (two to a line is wider than the window has room for)
        Section(page, "options", out var options);
        foreach (var key in new[] { AudioLevels.CollisionSounds.Key, AudioLevels.GestureSounds.Key, AudioLevels.Mono.Key, UiSoundSettings.MuteWhenMinimized.Key })
            AddSetting(options, PreferenceCatalog.Find(key)!);
        if (_controls.GetValueOrDefault(AudioLevels.Mono.Key) is { } mono)
            mono.TooltipText = _strings.Get("prefs.sound.mono.tip");
    }

    private void BuildMediaTab(VBoxContainer page)
    {
        Section(page, "media", out var media);
        AddSetting(media, PreferenceCatalog.Find(AudioLevels.MediaAutoPlay.Key)!);
        AddSetting(media, PreferenceCatalog.Find(AudioLevels.MediaLocalNetwork.Key)!);
        if (_controls.GetValueOrDefault(AudioLevels.MediaAutoPlay.Key) is { } autoPlay)
            autoPlay.TooltipText = _strings.Get("prefs.sound.autoplay.tip");
        if (_controls.GetValueOrDefault(AudioLevels.MediaLocalNetwork.Key) is { } localNetwork)
            localNetwork.TooltipText = _strings.Get("prefs.sound.local_network.tip");
        AddVideoPackRow(media);
    }

    private void BuildSoundListTab(VBoxContainer page)
    {
        Section(page, "interface", out var list);
        if (Tab == "viewer")
        {
            // over all three lists: how many play, and the one button that sets every sound to the grid's
            var head = new HBoxContainer { Name = "sound_head" };
            head.AddThemeConstantOverride("separation", 10);
            var summary = new Label { Name = "sound_summary", ThemeTypeVariation = UiTheme.CaptionLabel, SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
            var all = new Button { Name = "sound_all_" + UiSoundSettings.IdOf(UiSoundSource.Grid), Text = _strings.Get("prefs.sound.all_grid") };
            all.AccessibilityName = all.Text;
            all.Pressed += () =>
            {
                _model().EditAllSlotSources(UiSoundSource.Grid);
                _sounds()?.Preload();
                Sync();
                RefreshSoundStatus();
            };
            head.AddChild(summary);
            head.AddChild(all);
            list.AddChild(head);
            _sync["sound_summary"] = () =>
            {
                summary.Text = _strings.Get("prefs.sound.summary", _model().InterfaceSoundsOn, PreferencesModel.InterfaceSoundCount);
                summary.AccessibilityName = summary.Text;
                summary.TooltipText = summary.Text;
            };
            list.AddChild(Caption(_strings.Get("prefs.sound.note.grid"), "sound_note"));
        }
        AddInterfaceTable(list, PreferenceTabs.SoundSlots(Tab));
        if (Tab == "chat")
        {
            AddLabeledSetting(list, PreferenceCatalog.Find(UiSoundSettings.MoneyThreshold.Key)!);
            AddLabeledSetting(list, PreferenceCatalog.Find(UiSoundSettings.HealthThreshold.Key)!);
        }
        RefreshSoundStatus();
    }

    private HBoxContainer? _videoPackRow;
    private Label? _videoPackStatus;
    private Button? _videoPackButton;
    private VideoPackRowInfo? _videoPackShown;
    private double _videoPackAge;

    /// <summary>
    /// The video pack beside "Allow media to auto-play": how it stands (version and size, "Not installed", or that a download runs) and the button
    /// for the next step, Download (raises the usual offer) or Remove. The row is not there while the viewer's list names no video pack for any
    /// system, and is read again about twice a second while the page shows, since a download ends by itself.
    /// </summary>
    private void AddVideoPackRow(VBoxContainer box)
    {
        string label = _strings.Get("prefs.sound.videopack.label");
        var row = new HBoxContainer { Name = "row_videopack", Visible = false, TooltipText = _strings.Get("prefs.sound.videopack.tip") };
        row.AddThemeConstantOverride("separation", 10);
        // the caption takes only its own width, not the settings' label column, so that the status has the rest of the row
        var caption = new Label { Name = "videopack_label", Text = label, AutowrapMode = TextServer.AutowrapMode.Off };
        caption.AccessibilityName = label;
        var status = new Label { Name = "videopack_status", AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };   // wraps in a narrow window
        var button = new Button { Name = "videopack_button", Visible = false };
        button.AccessibilityName = _strings.Get("prefs.sound.videopack.download") + " " + label;   // a name while the row is hidden too
        button.Pressed += VideoPackButtonPressed;
        row.AddChild(caption);
        row.AddChild(status);
        row.AddChild(button);
        box.AddChild(row);
        (_videoPackRow, _videoPackStatus, _videoPackButton) = (row, status, button);
        ShowVideoPack(null);
        _sync["videopack"] = () => ReadVideoPack();
    }

    private void ReadVideoPack() => ShowVideoPack(_videoPack()?.State());

    private void RefreshVideoPackRow(double delta)
    {
        if (_videoPackRow is null)
            return;
        _videoPackAge += delta;
        if (_videoPackAge < 0.5)
            return;
        _videoPackAge = 0;
        ReadVideoPack();
    }

    private void ShowVideoPack(VideoPackRowInfo? info)
    {
        if (_videoPackRow is not { } row || _videoPackStatus is not { } status || _videoPackButton is not { } button)
            return;
        if (info is null || info == _videoPackShown)
        {
            if (info is null)
                row.Visible = false;
            return;
        }
        _videoPackShown = info;
        row.Visible = info.State != VideoPackRowState.Hidden;
        (status.Text, button.Text, button.Visible) = info.State switch
        {
            VideoPackRowState.Installed when info.RemoveFailed => (_strings.Get("prefs.sound.videopack.removefailed"), _strings.Get("prefs.sound.videopack.remove"), true),
            VideoPackRowState.Installed => (_strings.Get("prefs.sound.videopack.installed", info.Version ?? "", PackSize.Text(info.Bytes)), _strings.Get("prefs.sound.videopack.remove"), true),
            VideoPackRowState.Removing => (_strings.Get("prefs.sound.videopack.removing"), "", false),
            VideoPackRowState.NotInstalled => (_strings.Get("prefs.sound.videopack.none"), _strings.Get("prefs.sound.videopack.download"), true),
            VideoPackRowState.Downloading => (_strings.Get("prefs.sound.videopack.downloading"), "", false),
            VideoPackRowState.NotAvailableHere => (_strings.Get("prefs.sound.videopack.unavailable"), "", false),
            _ => ("", "", false),
        };
        status.AccessibilityName = status.Text;
        status.TooltipText = status.Text;
        button.AccessibilityName = button.Text + " " + _strings.Get("prefs.sound.videopack.label");
    }

    private void VideoPackButtonPressed()
    {
        if (_videoPack() is not { } pack)
            return;
        if (_videoPackShown?.State == VideoPackRowState.Installed)
            pack.Remove();
        else
            pack.Download();
        _videoPackShown = null;
        ReadVideoPack();
    }

    /// <summary>One section: a flat header with a rule under it.</summary>
    private void Section(VBoxContainer parent, string id, out VBoxContainer body, string? titleKey = null)
    {
        string title = _strings.Get(titleKey ?? (id == "interface" ? "prefs.sound.heading" : "prefs.sound.section." + id));
        var holder = new VBoxContainer { Name = "section_" + id };
        holder.AddThemeConstantOverride("separation", 6);
        var content = new VBoxContainer { Name = "section_" + id + "_body" };
        content.AddThemeConstantOverride("separation", 6);
        var heading = new Label { Name = "section_" + id + "_title", Text = title, ThemeTypeVariation = UiTheme.TitleLabel };
        heading.AccessibilityName = title;
        holder.AddChild(heading);
        holder.AddChild(new HSeparator { Name = "section_" + id + "_rule", ThemeTypeVariation = ReverieStyle.SectionDivider, MouseFilter = MouseFilterEnum.Ignore });
        holder.AddChild(content);
        parent.AddChild(holder);
        body = content;
    }

    private static string Percent(double level) => Math.Round(level * 100).ToString("0", System.Globalization.CultureInfo.CurrentCulture) + "%";

    /// <summary>One volume: the name, the slider, the value and the mute button, on one row.</summary>
    private void AddVolumeRow(GridContainer grid, string row, string levelKey, string muteKey)
    {
        var level = PreferenceCatalog.Find(levelKey)!;
        var mute = PreferenceCatalog.Find(muteKey)!;
        string title = _strings.Get("prefs.sound.row." + row);
        var name = new Label { Name = "volume_" + row + "_name", Text = title, CustomMinimumSize = new Vector2(NameColumn, 0), TooltipText = _strings.Get("prefs.sound.row." + row + ".tip") };
        name.AccessibilityName = title;
        name.MouseFilter = MouseFilterEnum.Pass;
        grid.AddChild(name);

        var slider = Slider("pref_" + levelKey, title, () => (double)_model().Value(level)!, v => Edit(level, v), levelKey);
        slider.CustomMinimumSize = new Vector2(120, 20);   // the narrowest the row may be squeezed to in a small window at a large interface size; it grows with the window
        slider.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        grid.AddChild(slider);

        var value = new Label { Name = "volume_" + row + "_value", HorizontalAlignment = HorizontalAlignment.Right, CustomMinimumSize = new Vector2(48, 0) };
        value.AccessibilityName = title;
        grid.AddChild(value);

        // the speaker icon, as the official viewer's Sound & Media tab has it: crossed out while muted, with the action as its tooltip
        var button = new Button { Name = "pref_" + muteKey, CustomMinimumSize = new Vector2(36, 0), Icon = ReverieIcons.Get(LucideIcons.Volume) };
        button.Pressed += () => Edit(mute, _model().Value(mute) is not true);
        grid.AddChild(button);

        _controls[levelKey] = slider;
        _controls[muteKey] = button;
        _sync["volume_text_" + levelKey] = () => value.Text = Percent((double)_model().Value(level)!);
        _sync[muteKey] = () =>
        {
            bool muted = _model().Value(mute) is true;
            button.Icon = ReverieIcons.Get(muted ? LucideIcons.Muted : LucideIcons.Volume);
            button.TooltipText = _strings.Get(muted ? "prefs.sound.unmute.tip" : "prefs.sound.mute.tip");
            button.AccessibilityName = _strings.Get(muted ? "prefs.sound.unmute" : "prefs.sound.mute") + " " + title;
            var shade = slider.Modulate;   // a muted level is shown dimmed: the same colour at half strength
            shade.A = muted ? 0.5f : 1f;
            slider.Modulate = shade;
        };
    }

    /// <summary>A setting beside its label: the label in a fixed column, the control right after it.</summary>
    private void AddLabeledSetting(VBoxContainer box, PrefDef def)
    {
        string label = _strings.Get(def.LabelKey);
        var row = new HBoxContainer { Name = "row_" + def.Key };
        row.AddThemeConstantOverride("separation", 10);
        var caption = new Label { Text = label, CustomMinimumSize = new Vector2(LabelColumn, 0), AutowrapMode = TextServer.AutowrapMode.Off };
        caption.AccessibilityName = label;
        row.AddChild(caption);
        var control = MakeValueControl(def, label);
        row.AddChild(control);
        box.AddChild(row);
        _controls[def.Key] = control;
    }

    /// <summary>The interface sounds, one line each: name, source, On, volume and value, Play. A sound the grid has nothing for shows a dim
    /// note in the source column.</summary>
    private void AddInterfaceTable(VBoxContainer box, IReadOnlyList<string> slots)
    {
        var table = new GridContainer { Name = "sound_list", Columns = 6, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        table.AddThemeConstantOverride("h_separation", 8);
        table.AddThemeConstantOverride("v_separation", 4);
        foreach (var column in new[] { "sound", "source", "on", "volume", "", "" })
        {
            var head = new Label { Name = "sound_col_" + (column.Length == 0 ? "x" : column), Text = column.Length == 0 ? "" : _strings.Get("prefs.sound.col." + column), ThemeTypeVariation = UiTheme.CaptionLabel };
            head.AccessibilityName = head.Text;
            table.AddChild(head);
        }
        string[] sourceTexts = Sources.Select(s => _strings.Get("prefs.sound.source." + UiSoundSettings.IdOf(s))).ToArray();
        foreach (var info in slots.Select(name => UiSoundCatalog.All.Single(i => i.KeyName == name)))
        {
            var slot = info.Slot;
            string key = info.KeyName;
            string title = _strings.Get("prefs.sound.slot." + key);
            var name = new Label { Name = "sound_" + key + "_name", Text = title, CustomMinimumSize = new Vector2(130, 0), ClipText = true, TooltipText = title };
            name.AccessibilityName = title;
            name.MouseFilter = MouseFilterEnum.Pass;
            table.AddChild(name);

            var cell = new HBoxContainer { Name = "sound_" + key + "_cell" };
            var source = new OptionButton { Name = "sound_" + key + "_source", CustomMinimumSize = new Vector2(100, 0) };
            source.AccessibilityName = title;
            foreach (var text in sourceTexts)
                source.AddItem(text);
            source.ItemSelected += i =>
            {
                if (_syncing)
                    return;
                _model().EditSlotSource(slot, Sources[(int)i]);
                if (Sources[(int)i] == UiSoundSource.Grid)
                    _sounds()?.Preload();
                Sync();
                RefreshSoundStatus();
            };
            _sync["slot_source_" + key] = () => source.Select(Array.IndexOf(Sources, _model().SlotSource(slot)));
            var note = new Label { Name = "sound_" + key + "_status", ThemeTypeVariation = UiTheme.CaptionLabel, CustomMinimumSize = new Vector2(100, 0), ClipText = true, Visible = false };
            note.MouseFilter = MouseFilterEnum.Pass;
            _soundStatus[slot] = (note, source);
            cell.AddChild(source);
            cell.AddChild(note);
            table.AddChild(cell);

            var on = new CheckBox { Name = "sound_" + key + "_on" };
            on.AccessibilityName = title + " " + _strings.Get("prefs.sound.enabled");
            on.TooltipText = _strings.Get("prefs.sound.enabled");
            on.Toggled += v =>
            {
                if (_syncing)
                    return;
                _model().EditSlotEnabled(slot, v);
                Sync();
            };
            _sync["slot_on_" + key] = () => on.SetPressedNoSignal(_model().SlotEnabled(slot));
            table.AddChild(on);

            var volume = Slider("sound_" + key + "_volume", title + " " + _strings.Get("prefs.sound.volume"),
                () => _model().SlotVolume(slot), v => { _model().EditSlotVolume(slot, v); Sync(); }, "slot_volume_" + key);
            volume.CustomMinimumSize = new Vector2(80, 20);
            volume.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            table.AddChild(volume);

            var value = new Label { Name = "sound_" + key + "_value", HorizontalAlignment = HorizontalAlignment.Right, CustomMinimumSize = new Vector2(44, 0) };
            value.AccessibilityName = title + " " + _strings.Get("prefs.sound.volume");
            _sync["slot_value_" + key] = () => value.Text = Percent(_model().SlotVolume(slot));
            table.AddChild(value);

            var play = new Button { Name = "sound_" + key + "_play", Text = _strings.Get("prefs.sound.play") };
            play.AccessibilityName = title + " " + play.Text;
            play.SetMeta(UiSoundClicks.SilentMeta, "silent");   // the button plays the sound itself, without a click over it
            play.Pressed += () =>
            {
                _sounds()?.Audition(slot);
                RefreshSoundStatus();
            };
            table.AddChild(play);
        }
        box.AddChild(table);
    }

    /// <summary>What the grid said about each sound set to it: not on this grid, silent on the grid (no official sound), or being fetched. The
    /// note takes the place of the source choice while the grid has nothing to play.</summary>
    private void RefreshSoundStatus()
    {
        var sounds = _sounds();
        foreach (var (slot, (note, source)) in _soundStatus)
        {
            string text = sounds?.StatusOf(slot) switch
            {
                UiSoundStatus.NotOnGrid => _strings.Get("prefs.sound.status.not_on_grid"),
                UiSoundStatus.NoGridSound => _strings.Get("prefs.sound.status.no_grid_sound"),
                UiSoundStatus.Fetching => _strings.Get("prefs.sound.status.fetching"),
                _ => "",
            };
            if (note.Text != text)
            {
                note.Text = text;
                note.TooltipText = text;
                note.AccessibilityName = text;
            }
            note.Visible = text.Length > 0;
            source.Visible = text.Length == 0;
        }
    }
}
