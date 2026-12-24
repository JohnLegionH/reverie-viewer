// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using Viewer.Core.Media;
using Viewer.Shell;
using Viewer.Shell.Build;

namespace Viewer.Godot;

/// <summary>
/// The media settings window of a face (the official viewer's floater_media_settings.xml and its three panels, read as behaviour): the
/// home address, the current address, auto play, auto loop, auto zoom, first click interacts, auto scale with its size in pixels, the
/// controls kind, who may interact and who may control, and the allowed-sites list. Laid out in the Build window's own style: four
/// sections, each with a one-line summary, in two columns (one under the other where the window is narrow), no tabs. OK and Apply are enabled only where the media may be changed and a field has changed
/// (llfloatermediasettings.cpp draw: haveValuesChanged); a field the person did not touch is not sent, so several faces with different
/// media keep what they differ in. Main thread only; it changes nothing until OK or Apply.
/// </summary>
public sealed partial class MediaSettingsWindow : VBoxContainer
{
    public const string FloaterId = "media_settings";
    private const float LabelColumn = 110, ColumnWidth = 310;

    private readonly StringTable _s;
    private readonly Func<EditController?> _edit;
    private readonly Action<string> _close;
    private readonly LineEdit _home, _siteEntry;
    private readonly Label _current, _notice;
    private readonly CheckBox _autoPlay, _autoLoop, _autoZoom, _firstClick, _autoScale, _whitelistOn;
    private readonly SpinBox _width, _height;
    private readonly OptionButton _controls;
    private readonly CheckBox[] _interact = new CheckBox[3], _control = new CheckBox[3];
    private readonly ItemList _sites;
    private readonly Button _ok, _apply, _siteAdd, _siteDelete;
    private readonly Label _sumAddress, _sumPlay, _sumWho, _sumSites;
    private readonly Label _limit;
    private readonly HashSet<string> _touched = [];
    private bool _filling, _editable, _hasMedia;

    public MediaSettingsWindow(StringTable strings, Func<EditController?> edit, Action<string> close)
    {
        _s = strings;
        _edit = edit;
        _close = close;
        Name = "media_settings";

        _notice = new Label { Name = "notice", AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        AddChild(_notice);
        _limit = new Label { Name = "limit_notice", AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        AddChild(_limit);

        // address and playing on the left, who may use it and the allowed sites on the right
        var columns = new HFlowContainer { Name = "columns", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("h_separation", 12);
        var left = new VBoxContainer { Name = "col_left", CustomMinimumSize = new Vector2(ColumnWidth, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var right = new VBoxContainer { Name = "col_right", CustomMinimumSize = new Vector2(ColumnWidth, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        columns.AddChild(left);
        columns.AddChild(right);
        AddChild(columns);

        // ---- address and size ----
        var address = Section(left, "address", "edit.media.s.address", out _sumAddress);
        _home = new LineEdit { Name = "home_url", AccessibilityName = strings.Get("edit.media.home") };
        _home.PlaceholderText = strings.Get("edit.media.home_hint");
        _home.TextChanged += _ => Touch("home");
        address.AddChild(Line("home", "edit.media.home", _home));
        _current = new Label { Name = "current_url", ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, AccessibilityName = strings.Get("edit.media.current") };
        address.AddChild(Line("current", "edit.media.current", _current));
        _autoScale = Check(address, "auto_scale", "edit.media.auto_scale", "auto_scale");
        _width = Spin(address, "width", "edit.media.width", "width");
        _height = Spin(address, "height", "edit.media.height", "height");

        // ---- playing ----
        var play = Section(left, "play", "edit.media.s.play", out _sumPlay);
        _autoPlay = Check(play, "auto_play", "edit.media.auto_play", "auto_play");
        _autoLoop = Check(play, "auto_loop", "edit.media.auto_loop", "auto_loop");
        _autoZoom = Check(play, "auto_zoom", "edit.media.auto_zoom", "auto_zoom");
        _firstClick = Check(play, "first_click", "edit.media.first_click", "first_click");

        // ---- who can use it ----
        var who = Section(right, "who", "edit.media.s.who", out _sumWho);
        _controls = new OptionButton { Name = "controls", AccessibilityName = strings.Get("edit.media.controls") };
        _controls.AddItem(strings.Get("edit.media.controls.standard"), MediaControlsKind.Standard);
        _controls.AddItem(strings.Get("edit.media.controls.mini"), MediaControlsKind.Mini);
        _controls.ItemSelected += _ => Touch("controls");
        who.AddChild(Line("controls", "edit.media.controls", _controls));
        BuildWho(who, "interact", "edit.media.interact", _interact);
        BuildWho(who, "control", "edit.media.control", _control);

        // ---- allowed sites ----
        var sites = Section(right, "sites", "edit.media.s.sites", out _sumSites);
        _whitelistOn = Check(sites, "whitelist_on", "edit.media.whitelist", "whitelist_on");
        _sites = new ItemList { Name = "sites", CustomMinimumSize = new Vector2(0, 90), SizeFlagsHorizontal = SizeFlags.ExpandFill, AccessibilityName = strings.Get("edit.media.s.sites") };
        _sites.ItemSelected += _ => UpdateEnabled();
        sites.AddChild(_sites);
        _siteEntry = new LineEdit { Name = "site_entry", PlaceholderText = strings.Get("edit.media.site_entry"), AccessibilityName = strings.Get("edit.media.site_entry") };
        _siteEntry.TextSubmitted += _ => AddSite();
        sites.AddChild(_siteEntry);
        var siteButtons = new HFlowContainer { Name = "site_buttons" };
        _siteAdd = Btn("site_add", "edit.media.site_add", AddSite);
        _siteDelete = Btn("site_delete", "edit.media.site_delete", DeleteSite);
        siteButtons.AddChild(_siteAdd);
        siteButtons.AddChild(_siteDelete);
        sites.AddChild(siteButtons);

        // OK, Apply and Cancel are not part of the scrolling content: the window gives them to the floater as its footer (Footer), so they
        // stay in view at any window size and interface scale, as the official floater keeps them on the floater itself
        var buttons = new HBoxContainer { Name = "buttons", Alignment = BoxContainer.AlignmentMode.End };
        _ok = Btn("ok", "edit.media.ok", () => { if (Apply()) _close(FloaterId); });
        _apply = Btn("apply", "edit.media.apply", () => Apply());
        var cancel = Btn("cancel", "edit.media.cancel", () => _close(FloaterId));
        buttons.AddChild(_ok);
        buttons.AddChild(_apply);
        buttons.AddChild(cancel);
        Footer = buttons;
    }

    /// <summary>The OK, Apply and Cancel row, to be put under the scrolling content (<c>ShellRoot.AddFloater</c>'s footer): it is not a child of this window.</summary>
    public Control Footer { get; }

    // ---- building blocks ----

    private VBoxContainer Section(VBoxContainer column, string name, string titleKey, out Label summary)
    {
        column.AddChild(new HSeparator());
        var box = new VBoxContainer { Name = name + "_section" };
        box.AddChild(new Label { Name = name + "_title", Text = _s.Get(titleKey) });
        summary = new Label { Name = name + "_summary", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        box.AddChild(summary);
        column.AddChild(box);
        return box;
    }

    private HBoxContainer Line(string name, string key, Control control)
    {
        var line = new HBoxContainer { Name = name + "_line" };
        line.AddChild(new Label { Name = name + "_label", Text = _s.Get(key), CustomMinimumSize = new Vector2(LabelColumn, 0), VerticalAlignment = VerticalAlignment.Center });
        control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(control);
        return line;
    }

    private Button Btn(string name, string key, Action pressed)
    {
        var b = new Button { Name = name, Text = _s.Get(key) };
        b.AccessibilityName = b.Text;
        b.Pressed += pressed;
        return b;
    }

    private CheckBox Check(Container into, string name, string key, string field)
    {
        var c = new CheckBox { Name = name, Text = _s.Get(key), AccessibilityName = _s.Get(key) };
        c.Toggled += _ => Touch(field);
        into.AddChild(c);
        return c;
    }

    private SpinBox Spin(Container into, string name, string key, string field)
    {
        var sb = new SpinBox { Name = name, MinValue = 0, MaxValue = Viewer.Core.Media.PrimMediaEdit.MaxPixels, Step = 1, AllowGreater = false, AccessibilityName = _s.Get(key) };
        sb.ValueChanged += _ => Touch(field);
        into.AddChild(Line(name, key, sb));
        return sb;
    }

    private void BuildWho(Container into, string name, string key, CheckBox[] boxes)
    {
        var row = new HBoxContainer { Name = name + "_row" };
        row.AddChild(new Label { Text = _s.Get(key), CustomMinimumSize = new Vector2(LabelColumn, 0), VerticalAlignment = VerticalAlignment.Center });
        string[] who = ["edit.media.who.owner", "edit.media.who.group", "edit.media.who.anyone"];
        for (int i = 0; i < 3; i++)
        {
            var c = new CheckBox { Name = name + "_" + i, Text = _s.Get(who[i]), AccessibilityName = _s.Get(key) + ": " + _s.Get(who[i]) };
            c.Toggled += _ => Touch(name);
            boxes[i] = c;
            row.AddChild(c);
        }
        into.AddChild(row);
    }

    // ---- state ----

    private void Touch(string field)
    {
        if (_filling)
            return;
        _touched.Add(field);
        UpdateEnabled();
        UpdateSummaries();
    }

    /// <summary>Fills the window from the selected faces' media: the shared entry, the official defaults for faces with none, and the home
    /// address left empty (said as "Multiple media") where the faces differ. Called when the window opens.</summary>
    public void Load()
    {
        _touched.Clear();
        Fill();
    }

    /// <summary>Follows the region's answer (another person changing the face's media, or the region confirming this window's own change)
    /// while the window is open, unless the person is in the middle of a change.</summary>
    public void Follow()
    {
        if (_touched.Count == 0)
            Fill();
    }

    private void Fill()
    {
        var e = _edit();
        var view = e?.MediaState();
        var entry = e?.MediaDraft() ?? PrimMediaEdit.Default(0);
        _editable = view?.Editable ?? false;
        _hasMedia = view?.Row.AnyHasMedia ?? false;
        bool mixed = view?.Row.Kind == MediaRowKind.Mixed;
        _filling = true;
        try
        {
            _home.Text = mixed ? "" : entry.HomeUrl;
            _home.PlaceholderText = mixed ? _s.Get("edit.media.multiple") : "https://";
            _current.Text = mixed ? _s.Get("edit.media.multiple") : entry.CurrentUrl.Length > 0 ? entry.CurrentUrl : _s.Get("edit.media.current.none");
            _autoPlay.ButtonPressed = entry.AutoPlay;
            _autoLoop.ButtonPressed = entry.AutoLoop;
            _autoZoom.ButtonPressed = entry.AutoZoom;
            _firstClick.ButtonPressed = entry.FirstClickInteract;
            _autoScale.ButtonPressed = entry.AutoScale;
            _width.Value = entry.Width;
            _height.Value = entry.Height;
            _controls.Select(_controls.GetItemIndex(Math.Clamp(entry.Controls, 0, 1)));
            for (int i = 0; i < 3; i++)
            {
                _interact[i].ButtonPressed = (entry.InteractPermissions & (1 << i)) != 0;
                _control[i].ButtonPressed = (entry.ControlPermissions & (1 << i)) != 0;
            }
            _whitelistOn.ButtonPressed = entry.WhitelistEnabled;
            _sites.Clear();
            foreach (var site in entry.Whitelist ?? [])
                _sites.AddItem(site);
        }
        finally { _filling = false; }
        _notice.Text = view is { Available: true, Editable: false } ? _s.Get("edit.media.readonly") : view is { Available: false } ? _s.Get("edit.media.no_service") : "";
        _notice.Visible = _notice.Text.Length > 0;
        UpdateEnabled();
        UpdateSummaries();
    }

    private void UpdateEnabled()
    {
        bool on = _editable;
        foreach (var c in new Control[] { _home, _autoPlay, _autoLoop, _autoZoom, _firstClick, _autoScale, _controls, _whitelistOn, _siteEntry })
            SetDisabled(c, !on);
        foreach (var c in _interact.Concat(_control))
            c.Disabled = !on;
        // the size is held by the face when the media is scaled to it (llpanelmediasettingsgeneral.cpp draw)
        _width.Editable = on && !_autoScale.ButtonPressed;
        _height.Editable = on && !_autoScale.ButtonPressed;
        _siteAdd.Disabled = !on || !_whitelistOn.ButtonPressed;
        _siteDelete.Disabled = !on || _sites.GetSelectedItems().Length == 0;
        _sites.MouseFilter = on ? MouseFilterEnum.Stop : MouseFilterEnum.Pass;
        // a face without media needs an address first: that is what puts media on it (selectionSetMedia)
        bool needsAddress = !_hasMedia && string.IsNullOrWhiteSpace(_home.Text);
        bool changed = _touched.Count > 0;
        // the region counts bytes: an address that is short in characters can still be too long (llmediaentry.cpp setStringFieldWithLimit)
        bool homeFits = PrimMediaEdit.UrlFits(_home.Text.Trim());
        if (!homeFits)
            ShowLimit(_s.Get("edit.media.home_too_long", PrimMediaEdit.Bytes(_home.Text.Trim()).ToString(CultureInfo.InvariantCulture)));
        else if (_limitFromHome)
            ShowLimit("");
        _limitFromHome = !homeFits;
        _apply.Disabled = !on || !changed || needsAddress || !homeFits;
        _ok.Disabled = _apply.Disabled;
    }

    private static void SetDisabled(Control c, bool disabled)
    {
        switch (c)
        {
            case BaseButton b: b.Disabled = disabled; break;
            case LineEdit l: l.Editable = !disabled; break;
        }
    }

    private void AddSite()
    {
        string text = _siteEntry.Text.Trim();
        if (!_editable)
            return;
        var have = Enumerable.Range(0, _sites.ItemCount).Select(_sites.GetItemText).ToList();
        switch (PrimMediaEdit.CheckSite(have, text))
        {
            case SiteAdd.Ok:
                break;
            case SiteAdd.TooMany:
                _limitFromHome = false;
                ShowLimit(_s.Get("edit.media.site_too_many", PrimMediaEdit.MaxSites.ToString(CultureInfo.InvariantCulture)));
                return;
            case SiteAdd.TooBig:
                _limitFromHome = false;
                ShowLimit(_s.Get("edit.media.site_too_big", PrimMediaEdit.MaxSiteChars.ToString(CultureInfo.InvariantCulture),
                    (PrimMediaEdit.MaxSiteChars - PrimMediaEdit.SitesSize(have)).ToString(CultureInfo.InvariantCulture)));
                return;
            default:
                return;
        }
        _sites.AddItem(text);
        _siteEntry.Clear();
        ShowLimit("");
        Touch("sites");
    }

    private bool _limitFromHome;

    private void ShowLimit(string text)
    {
        _limit.Text = text;
        _limit.Visible = text.Length > 0;
    }

    private void DeleteSite()
    {
        foreach (int i in _sites.GetSelectedItems().OrderByDescending(x => x))
            _sites.RemoveItem(i);
        Touch("sites");
    }

    private int Bits(CheckBox[] boxes) => (boxes[0].ButtonPressed ? MediaPerm.Owner : 0) | (boxes[1].ButtonPressed ? MediaPerm.Group : 0) | (boxes[2].ButtonPressed ? MediaPerm.Anyone : 0);

    private string WhoText(int bits) => bits == MediaPerm.None ? _s.Get("edit.media.who.nobody") : bits == MediaPerm.All ? _s.Get("edit.media.who.all")
        : string.Join(", ", new[] { (MediaPerm.Owner, "edit.media.who.owner"), (MediaPerm.Group, "edit.media.who.group"), (MediaPerm.Anyone, "edit.media.who.anyone") }
            .Where(p => (bits & p.Item1) != 0).Select(p => _s.Get(p.Item2)));

    private void UpdateSummaries()
    {
        string home = _home.Text.Trim();
        string size = _autoScale.ButtonPressed ? _s.Get("edit.media.sum.size.auto")
            : _s.Get("edit.media.sum.size", ((int)_width.Value).ToString(CultureInfo.InvariantCulture), ((int)_height.Value).ToString(CultureInfo.InvariantCulture));
        _sumAddress.Text = (home.Length > 0 ? home : _home.PlaceholderText != "https://" ? _home.PlaceholderText : _s.Get("edit.media.sum.address.none")) + "; " + size;
        var on = new List<string>();
        if (_autoPlay.ButtonPressed) on.Add(_s.Get("edit.media.auto_play").ToLowerInvariant());
        if (_autoLoop.ButtonPressed) on.Add(_s.Get("edit.media.auto_loop").ToLowerInvariant());
        if (_autoZoom.ButtonPressed) on.Add(_s.Get("edit.media.auto_zoom").ToLowerInvariant());
        _sumPlay.Text = on.Count == 0 ? _s.Get("edit.media.sum.play.none") : _s.Get("edit.media.sum.play.on", string.Join(", ", on));
        _sumWho.Text = _s.Get("edit.media.sum.who", _controls.GetItemText(_controls.Selected).ToLowerInvariant(), WhoText(Bits(_interact)), WhoText(Bits(_control)));
        _sumSites.Text = _whitelistOn.ButtonPressed ? _s.Get("edit.media.sum.sites.on", _sites.ItemCount.ToString(CultureInfo.InvariantCulture)) : _s.Get("edit.media.sum.sites.off");
    }

    /// <summary>The fields the person changed, as the patch that goes to the faces. Null when nothing was changed.</summary>
    public MediaPatch? Patch()
    {
        if (_touched.Count == 0)
            return null;
        bool T(string f) => _touched.Contains(f);
        return new MediaPatch(
            HomeUrl: T("home") ? _home.Text.Trim() : null,
            AutoPlay: T("auto_play") ? _autoPlay.ButtonPressed : null,
            AutoLoop: T("auto_loop") ? _autoLoop.ButtonPressed : null,
            AutoScale: T("auto_scale") ? _autoScale.ButtonPressed : null,
            AutoZoom: T("auto_zoom") ? _autoZoom.ButtonPressed : null,
            FirstClickInteract: T("first_click") ? _firstClick.ButtonPressed : null,
            Width: T("width") ? (int)_width.Value : null,
            Height: T("height") ? (int)_height.Value : null,
            Controls: T("controls") ? _controls.GetSelectedId() : null,
            InteractPermissions: T("interact") ? Bits(_interact) : null,
            ControlPermissions: T("control") ? Bits(_control) : null,
            WhitelistEnabled: T("whitelist_on") ? _whitelistOn.ButtonPressed : null,
            Whitelist: T("sites") ? Enumerable.Range(0, _sites.ItemCount).Select(_sites.GetItemText).ToList() : null);
    }

    private bool Apply()
    {
        if (!_editable || Patch() is not { } patch || _edit() is not { } e)
            return false;
        bool sent = e.SetMedia(patch);
        if (sent)
        {
            _touched.Clear();
            UpdateEnabled();
        }
        else if (e.MediaRefusal is { } why && _s.Has(why))
        {
            _notice.Text = _s.Get(why);
            _notice.Visible = true;
        }
        return sent;
    }

    // ---- for the automation and the tests ----

    /// <summary>Sets a field as a person would and applies it with OK (the automation's stand-in for typing and pressing OK).</summary>
    public bool Set(string field, string value)
    {
        switch (field)
        {
            case "home": _home.Text = value; Touch("home"); break;
            case "site_add": _siteEntry.Text = value; AddSite(); break;
            case "whitelist_on": _whitelistOn.ButtonPressed = value == "true"; break;
            case "auto_play": _autoPlay.ButtonPressed = value == "true"; break;
            case "auto_loop": _autoLoop.ButtonPressed = value == "true"; break;
            case "auto_zoom": _autoZoom.ButtonPressed = value == "true"; break;
            case "first_click": _firstClick.ButtonPressed = value == "true"; break;
            case "auto_scale": _autoScale.ButtonPressed = value == "true"; break;
            case "width": _width.Value = double.Parse(value, CultureInfo.InvariantCulture); break;
            case "height": _height.Value = double.Parse(value, CultureInfo.InvariantCulture); break;
            default: return false;
        }
        return true;
    }

    public bool PressOk()
    {
        if (_ok.Disabled)
            return false;
        _ok.EmitSignal(BaseButton.SignalName.Pressed);
        return true;
    }

    public object Texts() => new
    {
        home = _home.Text, current = _current.Text, auto_play = _autoPlay.ButtonPressed, auto_loop = _autoLoop.ButtonPressed, auto_zoom = _autoZoom.ButtonPressed,
        first_click = _firstClick.ButtonPressed, auto_scale = _autoScale.ButtonPressed, width = _width.Value, height = _height.Value,
        controls = _controls.GetSelectedId(), interact = Bits(_interact), control = Bits(_control), whitelist_on = _whitelistOn.ButtonPressed,
        sites = Enumerable.Range(0, _sites.ItemCount).Select(_sites.GetItemText).ToArray(), editable = _editable, ok_enabled = !_ok.Disabled,
        limit = _limit.Text, summary = new { address = _sumAddress.Text, play = _sumPlay.Text, who = _sumWho.Text, sites = _sumSites.Text },
    };
}
