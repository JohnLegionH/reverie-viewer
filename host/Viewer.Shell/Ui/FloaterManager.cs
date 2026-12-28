// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>The edges of a window a resize drag moves (a corner is two of them).</summary>
[Flags]
public enum ResizeEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

/// <summary>A floating panel the shell can open and close: its id, the string-table key of its title, and its sizes.
/// <see cref="OpensTopLeft"/>: with no remembered place it opens in the main view's top-left corner, as an official floater whose XML
/// names no place does (LLFloater::initFloaterXML, indra/llui/llfloater.cpp, puts left and top at 0), not in the cascade.
/// <see cref="FromBottomRight"/>: with no remembered place its right and bottom edges stand that far in from the main view's, as an
/// official floater with positioning "specified" and negative right and bottom values does (LLView::applyXUILayout, indra/llui/llview.cpp);
/// while the dock shows, the bottom distance is measured from its top (<see cref="FloaterManager.SetDockTop"/>).
/// <see cref="Layout"/> counts the layouts the window has had: raise it when the window is laid out anew, and a size saved for an earlier
/// layout is dropped once, the place kept, so that everything in the new layout shows.
/// <see cref="MaxWidth"/> above 0 is the widest the window is ever made: a wider remembered size, content or drag stops there.</summary>
public sealed record FloaterSpec(string Id, string TitleKey, UiSize DefaultSize, UiSize MinSize, bool Resizable = true, bool OpensTopLeft = false, CornerGap? FromBottomRight = null, bool OpensAtDefault = false, bool GripRow = true, float MaxWidth = 0, int Layout = 1);

/// <summary>How far a window's right and bottom edges stand from the main view's, as an official floater XML's negative right and
/// bottom values give them.</summary>
public sealed record CornerGap(float Right, float Bottom);

/// <summary>One open floater: where it is, its place in the stacking order (higher is nearer), and whether it has the focus.</summary>
public sealed record FloaterState(string Id, UiRect Rect, int Z, bool Focused);

/// <summary>Where floaters were last placed. The shell keeps them in memory; a settings service can keep them between runs.</summary>
public interface IFloaterPlaces
{
    UiRect? Get(string id);
    void Set(string id, UiRect rect);
    /// <summary>Writes the places changed since the last call where they are kept between runs (nothing for places kept in memory).</summary>
    void Flush() { }
    /// <summary>True only the first time it is asked for a window, ever (kept between runs where places are): the one look at
    /// whether a remembered place still holds the window's old default size, which is then dropped so the new size shows.</summary>
    bool TakeSizeCheck(string id) => false;
    /// <summary>True when the place kept for a window was saved under an earlier layout than <paramref name="layout"/>; the layout is
    /// noted, so it is true only once.</summary>
    bool TakeLayoutChange(string id, int layout) => false;
    /// <summary>True when the place kept for a window is the person's: saved after they moved or resized it. A place with no such mark
    /// is one the viewer chose, or one saved before places were marked.</summary>
    bool IsChosen(string id) => false;
    /// <summary>Marks or unmarks the place just <see cref="Set"/> for a window as the person's.</summary>
    void SetChosen(string id, bool chosen) { }
    /// <summary>True when the size kept for a window is recorded as the person's: they set it by dragging. A marked place that does
    /// not say, as one saved by an earlier version, does not count: its height is taken as the viewer's.</summary>
    bool IsSized(string id) => false;
    /// <summary>Says whether the marked place just <see cref="Set"/> for a window holds a size the person dragged, or only where
    /// they moved it.</summary>
    void SetSized(string id, bool sized) { }
    /// <summary>True when everything in the window showed at the moment the person set its size. A size saved with no such
    /// note counts as one where everything showed.</summary>
    bool ShowedAll(string id) => true;
    /// <summary>Says, for the size just <see cref="Set"/> for a window, whether everything showed when the person set it.</summary>
    void SetShowedAll(string id, bool all) { }
}

/// <summary>Places kept in the settings file between runs, one text value per window ("x,y,w,h"), as the official viewer keeps each
/// floater's rectangle in a setting of its own.</summary>
public sealed class SettingsFloaterPlaces(SettingsService settings) : IFloaterPlaces
{
    private readonly Dictionary<string, UiRect> _changed = new();

    /// <summary>The settings key of a window's place.</summary>
    public static string KeyOf(string id) => "floater_" + id + "_rect";

    public UiRect? Get(string id)
    {
        if (_changed.TryGetValue(id, out var held))
            return held;
        return Parse(settings.GetText(KeyOf(id)));
    }

    /// <summary>Held in memory until <see cref="Flush"/>, so a drag does not write the settings file on every step.</summary>
    public void Set(string id, UiRect rect) => _changed[id] = rect;

    private readonly Dictionary<string, bool> _marks = new();

    // the mark is a copy of the place it was made for, so a place written later without one (by an earlier version) is not the person's
    private static string MarkKeyOf(string id) => KeyOf(id) + "_own";

    public bool IsChosen(string id)
    {
        if (_marks.TryGetValue(id, out var held))
            return held;
        return Get(id) is { } place && settings.GetText(MarkKeyOf(id)) == Format(place);
    }

    public void SetChosen(string id, bool chosen) => _marks[id] = chosen;

    private readonly Dictionary<string, bool> _sizeMarks = new();

    // a copy of a place whose size the person dragged; no copy means nothing says they did
    private static string SizedKeyOf(string id) => KeyOf(id) + "_sized";

    // written by the builds before the note above: a copy of a place the person only moved, emptied when they then resized it
    private static string MovedKeyOf(string id) => KeyOf(id) + "_moved";

    public bool IsSized(string id)
    {
        if (!IsChosen(id))
            return false;
        if (_sizeMarks.TryGetValue(id, out var held))
            return held;
        // a note that something did not show was only ever written for a size the person dragged
        return Get(id) is { } place && (settings.GetText(SizedKeyOf(id)) == Format(place) || settings.GetText(PartKeyOf(id)) == Format(place)
            || settings.GetText(MovedKeyOf(id)) is { Length: 0 });
    }

    public void SetSized(string id, bool sized) => _sizeMarks[id] = sized;

    private readonly Dictionary<string, bool> _showedAll = new();

    // a copy of a place whose size left something out; no copy means everything showed
    private static string PartKeyOf(string id) => KeyOf(id) + "_part";

    public bool ShowedAll(string id)
    {
        if (_showedAll.TryGetValue(id, out var held))
            return held;
        return Get(id) is not { } place || settings.GetText(PartKeyOf(id)) != Format(place);
    }

    public void SetShowedAll(string id, bool all) => _showedAll[id] = all;

    public void Flush()
    {
        foreach (var (id, rect) in _changed)
            settings.SetText(KeyOf(id), Format(rect));
        foreach (var (id, chosen) in _marks)
        {
            if (chosen && Get(id) is { } place)
                settings.SetText(MarkKeyOf(id), Format(place));
            else if (settings.GetText(MarkKeyOf(id)) is { Length: > 0 })
                settings.SetText(MarkKeyOf(id), "");
        }
        foreach (var (id, sized) in _sizeMarks)
        {
            if (sized && _marks.GetValueOrDefault(id) && Get(id) is { } place)
                settings.SetText(SizedKeyOf(id), Format(place));
            else if (settings.GetText(SizedKeyOf(id)) is { Length: > 0 })
                settings.SetText(SizedKeyOf(id), "");
            // the emptied note of an earlier build has been read: from here the note above says it
            if (settings.GetText(MovedKeyOf(id)) is { Length: 0 })
                settings.SetText(MovedKeyOf(id), "0");
        }
        foreach (var (id, all) in _showedAll)
        {
            if (!all && Get(id) is { } place)
                settings.SetText(PartKeyOf(id), Format(place));
            else if (settings.GetText(PartKeyOf(id)) is { Length: > 0 })
                settings.SetText(PartKeyOf(id), "");
        }
        _changed.Clear();
        _showedAll.Clear();
        _marks.Clear();
        _sizeMarks.Clear();
    }

    /// <summary>The windows already given the one-time size check, kept as one comma-separated setting.</summary>
    public const string SizeCheckKey = "floater_sizes_checked";

    public bool TakeSizeCheck(string id)
    {
        var done = (settings.GetText(SizeCheckKey) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (Array.IndexOf(done, id) >= 0)
            return false;
        settings.SetText(SizeCheckKey, string.Join(",", done.Append(id)));
        return true;
    }

    public bool TakeLayoutChange(string id, int layout)
    {
        if (layout <= 1)
            return false;   // the first layout: nothing was saved under an earlier one
        var key = KeyOf(id) + "_layout";
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        int saved = int.TryParse(settings.GetText(key), System.Globalization.NumberStyles.Integer, culture, out var noted) ? noted : 1;
        if (saved >= layout)
            return false;
        settings.SetText(key, layout.ToString(culture));
        return Get(id) is not null;
    }

    private static string Format(UiRect r) => string.Join(",", new[] { r.X, r.Y, r.W, r.H }.Select(v => MathF.Round(v).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>"x,y,w,h" with finite numbers, else null (a damaged value is ignored and the window opens at its default place).</summary>
    private static UiRect? Parse(string? text)
    {
        var parts = text?.Split(',');
        if (parts is not { Length: 4 })
            return null;
        var v = new float[4];
        for (int i = 0; i < 4; i++)
            if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v[i]) || !float.IsFinite(v[i]))
                return null;
        return new UiRect(v[0], v[1], v[2], v[3]);
    }
}

/// <summary>Places kept for the life of the object.</summary>
public sealed class MemoryFloaterPlaces : IFloaterPlaces
{
    private readonly Dictionary<string, UiRect> _places = new();

    public UiRect? Get(string id)
    {
        lock (_places) return _places.TryGetValue(id, out var r) ? r : null;
    }

    public void Set(string id, UiRect rect)
    {
        lock (_places) _places[id] = rect;
    }

    private readonly HashSet<string> _chosen = new();

    public bool IsChosen(string id)
    {
        lock (_places) return _chosen.Contains(id);
    }

    public void SetChosen(string id, bool chosen)
    {
        lock (_places)
        {
            if (chosen) _chosen.Add(id);
            else _chosen.Remove(id);
        }
    }

    private readonly HashSet<string> _sized = new();

    public bool IsSized(string id)
    {
        lock (_places) return _chosen.Contains(id) && _sized.Contains(id);
    }

    public void SetSized(string id, bool sized)
    {
        lock (_places)
        {
            if (sized) _sized.Add(id);
            else _sized.Remove(id);
        }
    }

    private readonly HashSet<string> _part = new();

    public bool ShowedAll(string id)
    {
        lock (_places) return !_part.Contains(id);
    }

    public void SetShowedAll(string id, bool all)
    {
        lock (_places)
        {
            if (all) _part.Remove(id);
            else _part.Add(id);
        }
    }
}

/// <summary>
/// How panels open and close: a registry of floaters, which are open, their stacking order and focus, where each sits,
/// and keeping every one inside the main view. Behaviour: opening raises and focuses; a floater opens where it was last
/// put, else at the main view's top-left corner for a window the official viewer places there (<see cref="FloaterSpec.OpensTopLeft"/>),
/// or at the official distances from its bottom-right corner (<see cref="FloaterSpec.FromBottomRight"/>),
/// else cascaded from the top-left of the main view so each title bar shows; it never leaves the main view or goes
/// below its minimum size (a main view smaller than the minimum wins); closing hands the focus to the next one down.
/// Used from the engine's main thread only.
/// </summary>
public sealed class FloaterManager
{
    private const float FirstOffset = 40, CascadeStep = 28;

    private readonly IFloaterPlaces _places;
    private readonly Dictionary<string, FloaterSpec> _specs = new();
    private readonly List<FloaterSpec> _specOrder = new();
    private readonly List<(string Id, UiRect Rect)> _open = new();   // bottom to top
    private readonly Dictionary<string, UiRect> _wanted = new();      // where the user put each open window, before it was fitted to the main view
    private UiRect _bounds = new(0, 0, 1280, 720);

    /// <summary>A main view with no size is a minimised window; floaters are not fitted to it.</summary>
    private const float SmallestBounds = 1;

    public FloaterManager(IFloaterPlaces? places = null) => _places = places ?? new MemoryFloaterPlaces();

    /// <summary>The largest share of the main view a window takes when it opens for the first time (its own size or its content's).</summary>
    public const float FirstOpenShare = 0.85f;

    /// <summary>
    /// The size a window opens at when it has no remembered place: the larger of its own default and the official viewer's window it
    /// stands for (<see cref="OfficialFloaterSizes"/>) in each direction, no more than <see cref="FirstOpenShare"/> of the main view,
    /// and never below the window's minimum (a main view smaller than that minimum wins, as everywhere).
    /// </summary>
    public UiSize FirstOpenSize(FloaterSpec spec)
    {
        if (spec.OpensAtDefault)
            return new UiSize(Math.Min(spec.DefaultSize.W, _bounds.W), Math.Min(spec.DefaultSize.H, _bounds.H));
        var official = OfficialFloaterSizes.Of(spec.Id);
        float w = Math.Max(spec.DefaultSize.W, official?.W ?? 0), h = Math.Max(spec.DefaultSize.H, official?.H ?? 0);
        w = Math.Max(Math.Min(w, _bounds.W * FirstOpenShare), spec.MinSize.W);
        h = Math.Max(Math.Min(h, _bounds.H * FirstOpenShare), spec.MinSize.H);
        return new UiSize(MathF.Round(w), MathF.Round(h));
    }

    /// <summary>The tallest a window grows to fit its content: the main view's height, or the space above the dock while it shows, so a
    /// window made for its content does not cover the dock's buttons.</summary>
    public float FitHeight => Math.Clamp(_dockTop ?? _bounds.Bottom, _bounds.Y, _bounds.Bottom) - _bounds.Y;

    /// <summary>Raised after any change a view must redraw for (open, close, move, resize, focus, bounds).</summary>
    public event Action? Changed;

    /// <summary>Raised when a closed floater opens (not when an open one is brought to the front).</summary>
    public event Action<string>? Opened;

    /// <summary>Raised when an open floater closes.</summary>
    public event Action<string>? Closed;

    public void Register(FloaterSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (!_specs.TryAdd(spec.Id, spec))
            throw new ArgumentException($"floater '{spec.Id}' is already registered", nameof(spec));
        _specOrder.Add(spec);
    }

    public IReadOnlyList<FloaterSpec> Specs => _specOrder.ToArray();
    public FloaterSpec? SpecOf(string id) => _specs.GetValueOrDefault(id);

    /// <summary>The area floaters live in, as last set.</summary>
    public UiRect Bounds => _bounds;

    /// <summary>The area floaters live in (the main region). Floaters are kept inside it.</summary>
    public void SetBounds(UiRect bounds)
    {
        if (bounds == _bounds || bounds.W < SmallestBounds || bounds.H < SmallestBounds)
            return;
        _bounds = bounds;
        // fitted again from where the user put each one, so a main view that was briefly small gives the windows their size back
        PlaceOpenWindows();
        Changed?.Invoke();
    }

    private float? _dockTop;

    /// <summary>How far the dock stands above its usual place just now (the chat bar's added lines lie over the view and move no window).</summary>
    public float DockLift { get; set; }

    /// <summary>The top of the dock while it shows over the main view (null: no dock). A first place measured from the bottom
    /// (<see cref="FloaterSpec.FromBottomRight"/>) is measured from there, as the official viewer measures it from the area above its
    /// bottom toolbar (LLFloaterView::getSnapRect, indra/llui/llfloater.cpp; floater_snap_region in panel_toolbar_view.xml). A first
    /// place and a window grown to its content stay above it, and no window opens or is fitted taller than that space (below its minimum
    /// if it must; it scrolls). Where less than <see cref="SmallestHeld"/> is left there, the window keeps that height and lies over the
    /// dock, so its buttons stay reachable. A drag or resize, and a place the person chose that way, still use the whole main view.
    /// Open windows are placed again when the dock appears, goes, or comes to rest somewhere else (<see cref="DockLift"/>).</summary>
    public void SetDockTop(float? y)
    {
        _dockTop = y;
        float? resting = y + DockLift;
        if (resting is { } now && _restingTop is { } was ? Math.Abs(now - was) < 0.5f : resting == _restingTop)
            return;
        _restingTop = resting;
        if (_isHeld)
        {
            _placeDue = true;
            return;
        }
        if (PlaceOpenWindows())
            Changed?.Invoke();
    }

    private float? _restingTop;

    /// <summary>True while the person holds a mouse button down: the dock coming, going or moving places no window until it is up.</summary>
    public bool Held
    {
        get => _isHeld;
        set
        {
            _isHeld = value;
            if (value || !_placeDue)
                return;
            _placeDue = false;
            if (PlaceOpenWindows())
                Changed?.Invoke();
        }
    }

    private bool _isHeld, _placeDue;

    // windows whose place is the person's: moved or resized since they opened, or opened at a place kept with that mark
    private readonly HashSet<string> _dragged = new();
    // of those, the windows whose size the person set by dragging
    private readonly HashSet<string> _sized = new();
    // of those, the ones where something did not show at that moment: the viewer never grows one
    private readonly HashSet<string> _partial = new();
    // windows the person has resized since they last opened: nothing grows one while it stays open
    private readonly HashSet<string> _resizedNow = new();
    // what each window's content last measured: the size that shows everything, and the least height with its lists shortened
    private readonly Dictionary<string, (float W, float H, float Least)> _needs = new();

    /// <summary>
    /// The one place the dock limit applies, for every path that shows or places a window. A window the viewer placed ends at the dock
    /// at the latest; a place the person chose stays. A window the viewer has just grown (<paramref name="grown"/>) is held whoever
    /// placed it.
    /// </summary>
    private UiRect Limit(string id, UiRect r, bool grown = false) => !grown && _dragged.Contains(id) ? r : AboveDock(r);

    /// <summary>Where a window asked for at <paramref name="wanted"/> is shown now: inside the main view, and within the dock limit.</summary>
    private UiRect Shown(string id, UiRect wanted) => Limit(id, Clamp(_specs[id], wanted));

    /// <summary>Places every open window again from where it is wanted; true when one moved or changed size. A minimized window is only
    /// kept inside the view: the limit applies as it is restored.</summary>
    private bool PlaceOpenWindows()
    {
        bool changed = false;
        for (int i = 0; i < _open.Count; i++)
        {
            var (id, now) = _open[i];
            var wanted = _wanted.GetValueOrDefault(id, now);
            var rect = IsMinimized(id) ? Clamp(_specs[id], wanted) : Shown(id, wanted);
            // grown again to its contents, where the view has come to have more room: from the person's place, when they moved it
            // (one whose size they set while something did not show is left as they made it)
            rect = Grown(id, rect);
            changed |= rect != now;
            _open[i] = (id, rect);
        }
        return changed;
    }

    private const float SmallestHeld = 240;

    /// <summary>The tallest the viewer leaves a window it places: the space above the dock, but no less than a usable height.</summary>
    private float HeldHeight => Math.Max(FitHeight, Math.Min(SmallestHeld, _bounds.H));

    /// <summary>The window held above the dock while it shows: no taller than the space there, and ending at the dock at the latest.</summary>
    private UiRect AboveDock(UiRect r)
    {
        float space = HeldHeight, floor = _bounds.Y + space;
        if (r.Bottom <= floor)
            return r;
        float h = Math.Min(r.H, space);
        return r with { Y = floor - h, H = h };
    }

    public bool Open(string id)
    {
        if (!_specs.TryGetValue(id, out var spec))
            return false;
        int at = IndexOf(id);
        if (at >= 0)
        {
            SetMinimized(id, false);   // asking for a minimized window brings it back whole, as the official viewer's open does
            return Raise(at);
        }
        var remembered = _places.Get(id);
        // once per window: a place that still has the old default size was never resized, so it gives way to the new first-open size
        bool chosen = remembered is not null && _places.IsChosen(id);
        if (_places.TakeSizeCheck(id) && !chosen && remembered is { } old && old.W == spec.DefaultSize.W && old.H == spec.DefaultSize.H && FirstOpenSize(spec) != spec.DefaultSize)
            remembered = null;
        var size = FirstOpenSize(spec);
        // laid out anew since that size was saved: the size goes, the place stays, and it is written at once so the old one cannot return
        bool laidOutAnew = _places.TakeLayoutChange(id, spec.Layout) && remembered is not null;
        if (laidOutAnew)
        {
            remembered = remembered!.Value with { W = size.W, H = size.H };
            _places.Set(id, remembered.Value);
            _places.SetChosen(id, chosen);
            _places.SetSized(id, false);
            _places.SetShowedAll(id, true);
            _places.Flush();
        }
        float offset = spec.OpensTopLeft ? 0 : FirstOffset + CascadeStep * _open.Count;
        float floor = Math.Clamp(_dockTop ?? _bounds.Bottom, _bounds.Y, _bounds.Bottom);
        var first = spec.FromBottomRight is { } gap
            ? new UiRect(_bounds.Right - gap.Right - size.W, floor - gap.Bottom - size.H, size.W, size.H)
            : new UiRect(_bounds.X + offset, _bounds.Y + offset, size.W, size.H);
        var wanted = remembered ?? first;
        if (chosen)
            _dragged.Add(id);
        else
            _dragged.Remove(id);
        // a mark on exactly the size a window first opens at is the viewer's size, however it came to be marked
        bool asFirstOpened = remembered is { } kept && (kept.W, kept.H) == (size.W, size.H);
        if (chosen && !laidOutAnew && !asFirstOpened && _places.IsSized(id))
            _sized.Add(id);
        else
            _sized.Remove(id);
        if (_sized.Contains(id) || RoomyWindows.ReasonFor(id) is not null)
            _unmeasured.Remove(id);
        else
            _unmeasured.Add(id);
        if (_sized.Contains(id) && !_places.ShowedAll(id))
            _partial.Add(id);
        else
            _partial.Remove(id);
        _resizedNow.Remove(id);
        if (remembered is null || laidOutAnew)
            _firstOpening.Add(id);
        else
            _firstOpening.Remove(id);
        var rect = Shown(id, wanted);
        _open.Add((id, rect));
        // where it is wanted, not the fitted rectangle: a view too small for it shows less of it for now and gives it back later,
        // and closing there does not save the smaller size for good
        _wanted[id] = wanted;
        Changed?.Invoke();
        Opened?.Invoke(id);
        return true;
    }

    private readonly Dictionary<string, Func<bool>> _closeGuards = new();

    /// <summary>
    /// Lets a floater refuse to close: <paramref name="mayClose"/> is asked whenever a close is requested (the close button, a toggle,
    /// closing the focused one) and a false answer keeps the floater open (it is expected to ask the person what to do and close
    /// the floater itself afterwards, with <c>Close(id, force: true)</c>). Null removes the guard.
    /// </summary>
    public void SetCloseGuard(string id, Func<bool>? mayClose)
    {
        if (mayClose is null)
            _closeGuards.Remove(id);
        else
            _closeGuards[id] = mayClose;
    }

    /// <summary>Says how to tell that a floater holds changes that would be lost; the floater's close guard asks about them.</summary>
    public void SetUnsavedCheck(string id, Func<bool> hasUnsaved) => _unsavedChecks[id] = hasUnsaved;

    private readonly Dictionary<string, Func<bool>> _unsavedChecks = new();

    /// <summary>The open floaters with unsaved changes, bottom to top.</summary>
    public IReadOnlyList<string> Unsaved() =>
        _open.Select(f => f.Id).Where(id => _unsavedChecks.TryGetValue(id, out var unsaved) && unsaved()).ToArray();

    /// <summary>Raised when the person answers a close question by keeping the window and its changes.</summary>
    public event Action<string>? CloseCalledOff;

    /// <summary>The floater's close question was answered with Cancel.</summary>
    public void CallOffClose(string id) => CloseCalledOff?.Invoke(id);

    public bool Close(string id) => Close(id, force: false);

    /// <summary>True while <see cref="CloseAll"/> closes the windows: a put-away of everything, not a person closing one.</summary>
    public bool ClosingAll { get; private set; }

    /// <summary>Closes every open window, past its close guard. <see cref="Closed"/> is raised for each as for any close.</summary>
    public void CloseAll()
    {
        ClosingAll = true;
        try
        {
            foreach (var spec in Specs)
                Close(spec.Id, force: true);
        }
        finally { ClosingAll = false; }
    }

    /// <summary>Closes a floater; <paramref name="force"/> skips its close guard.</summary>
    public bool Close(string id, bool force)
    {
        int at = IndexOf(id);
        if (at < 0)
            return false;
        if (!force && _closeGuards.TryGetValue(id, out var mayClose) && !mayClose())
            return false;
        Keep(id, _open[at].Rect);
        _places.Flush();
        _wanted.Remove(id);
        _minimized.Remove(id);
        _open.RemoveAt(at);
        Changed?.Invoke();
        Closed?.Invoke(id);
        return true;
    }

    /// <summary>Opens a closed floater or closes an open one; true when it is open afterwards.</summary>
    public bool Toggle(string id)
    {
        if (!_specs.ContainsKey(id))
            return false;
        if (IsMinimized(id))
            return Open(id);
        if (IsOpen(id))
        {
            Close(id);
            return IsOpen(id);   // still open when its close guard said no
        }
        return Open(id);
    }

    /// <summary>What a toolbar button does to its window, as the official viewer's toolbar does (LLFloaterReg::toggleInstanceOrBringToFront):
    /// a closed window opens, an open window that is not in front is brought to the front, and the one in front closes. True when the window
    /// is open afterwards.</summary>
    public bool ToggleOrBringToFront(string id)
    {
        if (!_specs.ContainsKey(id))
            return false;
        if (IsMinimized(id))
            return Open(id);
        if (IsOpen(id) && FocusedId != id)
            return Focus(id);
        return Toggle(id);
    }

    public bool IsOpen(string id) => IndexOf(id) >= 0;

    public bool Focus(string id)
    {
        int at = IndexOf(id);
        return at >= 0 && Raise(at);
    }

    public string? FocusedId => _open.Count == 0 ? null : _open[^1].Id;

    /// <summary>Closes the focused floater; false when none is open.</summary>
    public bool CloseFocused() => FocusedId is { } id && Close(id);

    // the minimized windows: where each was shown, where the person wants it, and the view and dock it was shown with
    private readonly record struct Minimized(UiRect Shown, UiRect Wanted, UiRect Bounds, float? DockTop);
    private readonly Dictionary<string, Minimized> _minimized = new();

    public bool IsMinimized(string id) => _minimized.ContainsKey(id);

    /// <summary>Minimizes an open window to its title bar, or restores it at the size and place it had when it was minimized (a bar that was
    /// dragged meanwhile goes back). Where the view or the dock changed meanwhile, it is placed as an open window would be. The place the
    /// person chose is not changed. True when that changed anything.</summary>
    public bool SetMinimized(string id, bool on)
    {
        int at = IndexOf(id);
        if (at < 0 || on == IsMinimized(id))
            return false;
        if (on)
            _minimized[id] = new Minimized(_open[at].Rect, _wanted.GetValueOrDefault(id, _open[at].Rect), _bounds, _restingTop);
        else if (_minimized.Remove(id, out var before))
        {
            bool unchanged = before.Bounds == _bounds && before.DockTop == _restingTop;
            var rect = unchanged ? before.Shown : Shown(id, before.Wanted);
            // placed again as an open window is: grown to its contents, which may have grown while it was a title bar
            rect = Grown(id, rect);
            _open[at] = (id, rect);
            _wanted[id] = before.Wanted;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>The place worth keeping for an open window: from before it was minimized, else where the person put it.</summary>
    private UiRect KeptRect(string id, UiRect now) => _minimized.TryGetValue(id, out var before) ? before.Wanted : _wanted.GetValueOrDefault(id, now);

    public bool Move(string id, float x, float y)
    {
        int at = IndexOf(id);
        if (at < 0)
            return false;
        var r = _open[at].Rect;
        var shown = Clamp(_specs[id], r with { X = x, Y = y });
        Replace(at, shown, Wanted(id, shown, keepWidth: true, keepHeight: true));
        return true;
    }

    /// <summary>Where a window the person has just moved or resized is wanted: as shown, but along an axis they did not drag
    /// (<paramref name="keepWidth"/>, <paramref name="keepHeight"/>) a size the view is squeezing just now is not lost, so the
    /// window gets it back when there is room again.</summary>
    private UiRect Wanted(string id, UiRect shown, bool keepWidth, bool keepHeight)
    {
        if (IsMinimized(id) || !_wanted.TryGetValue(id, out var was))
            return shown;
        return shown with { W = keepWidth ? Math.Max(shown.W, was.W) : shown.W, H = keepHeight ? Math.Max(shown.H, was.H) : shown.H };
    }

    public bool Resize(string id, float w, float h)
    {
        int at = IndexOf(id);
        if (at < 0 || !_specs[id].Resizable || IsMinimized(id))
            return false;
        var r = _open[at].Rect;
        var shown = Clamp(_specs[id], r with { W = w, H = h });
        Replace(at, shown, shown, sized: true);
        return true;
    }

    /// <summary>
    /// Resizes by dragging edges: <paramref name="start"/> is the window's rectangle when the drag began and (dx, dy) the pointer's
    /// travel since. A dragged edge moves with the pointer (a larger drag makes the window larger, a smaller one smaller), the
    /// opposite edge stays put, and the result keeps at least the window's minimum (or the main view where that is smaller) and stays
    /// inside the main view.
    /// </summary>
    public bool ResizeBy(string id, ResizeEdges edges, UiRect start, float dx, float dy)
    {
        int at = IndexOf(id);
        if (at < 0 || !_specs[id].Resizable || IsMinimized(id))
            return false;
        var spec = _specs[id];
        float minW = Math.Min(spec.MinSize.W, _bounds.W), minH = Math.Min(spec.MinSize.H, _bounds.H);
        float left = start.X, top = start.Y, right = start.Right, bottom = start.Bottom;
        if (edges.HasFlag(ResizeEdges.Right))
            right = Math.Min(Math.Max(right + dx, left + minW), _bounds.Right);
        else if (edges.HasFlag(ResizeEdges.Left))
            left = Math.Min(Math.Max(left + dx, _bounds.X), right - minW);
        if (edges.HasFlag(ResizeEdges.Bottom))
            bottom = Math.Min(Math.Max(bottom + dy, top + minH), _bounds.Bottom);
        else if (edges.HasFlag(ResizeEdges.Top))
            top = Math.Min(Math.Max(top + dy, _bounds.Y), bottom - minH);
        // at its widest the window stops there: the edge being dragged stays, the opposite one does not move
        if (spec.MaxWidth > 0 && right - left > spec.MaxWidth)
        {
            if (edges.HasFlag(ResizeEdges.Left))
                left = right - spec.MaxWidth;
            else
                right = left + spec.MaxWidth;
        }
        var shown = Clamp(spec, new UiRect(left, top, right - left, bottom - top));
        // an axis the drag did not change (a corner dragged sideways only) keeps the size, and the place, the person had for it
        bool across = (edges & (ResizeEdges.Left | ResizeEdges.Right)) != 0 && shown.W != start.W;
        bool down = (edges & (ResizeEdges.Top | ResizeEdges.Bottom)) != 0 && shown.H != start.H;
        var wanted = Wanted(id, shown, keepWidth: !across, keepHeight: !down);
        if (_dragged.Contains(id) && !IsMinimized(id) && _wanted.TryGetValue(id, out var was))
            wanted = wanted with { X = across ? wanted.X : was.X, Y = down ? wanted.Y : was.Y };
        Replace(at, shown, wanted, sized: true);
        return true;
    }

    // windows opened at their first-open size (no remembered place) since they last opened
    private readonly HashSet<string> _firstOpening = new();

    /// <summary>Whether an open window opened at its first-open size, with no remembered place.</summary>
    public bool OpenedAtFirstSize(string id) => IndexOf(id) >= 0 && _firstOpening.Contains(id);

    // opened at a size the person did not set, and not measured since: the first measurement may lower it to its content
    private readonly HashSet<string> _unmeasured = new();

    /// <summary>
    /// Sizes an open window for what its content needs; true when that changed it. The first measurement of an opening lowers a window
    /// whose size the person did not set to just the height of its content, never under its minimum height (one meant to have room,
    /// <see cref="RoomyWindows"/>, is left). Every measurement makes a window at least as large as its content needs, in width and in
    /// height, up to the whole main view, or the space above the dock while it shows. The shell asks each time a window opens and again when its content grows, so a remembered size
    /// that is too small for what the window holds now (a newer version's added controls, rows that arrived late) is grown. Two are left as
    /// the person made them: one resized since it opened, and one whose size the person set while something did not show. A size set while
    /// everything showed still shows everything, growing as the content does. With <paramref name="arriving"/> true some of the content
    /// has not come yet, and nothing is lowered. <paramref name="least"/> is the height that holds the content
    /// with its long lists shortened (0: the content has none to shorten). Where the content is larger than the main view, the window fills the view and scrolls.
    /// The size the person last chose is kept as it was where it is larger than the fitted one (a small main view does not shrink it).
    /// </summary>
    public bool FitToContent(string id, float width, float height, float least = 0, bool arriving = false)
    {
        int at = IndexOf(id);
        if (at < 0)
            return false;
        _needs[id] = (width, height, least);
        if (IsMinimized(id) || _partial.Contains(id) || _resizedNow.Contains(id))
            return false;
        var r = _open[at].Rect;
        // while details are still on the way the content is not yet what the window is for: it is grown to what is there, and lowered,
        // once, at the first measurement after they have come
        bool lowered = !arriving && _unmeasured.Remove(id) && Lower(id, height);
        var start = lowered ? Shown(id, _wanted[id]) : r;
        var fitted = Grown(id, start);
        if (fitted == r)
            return false;
        var chosen = _wanted.GetValueOrDefault(id, r);
        _open[at] = (id, fitted);
        // growing to the content is the viewer's doing: a place the person chose stays as they left it
        if (!_dragged.Contains(id))
            _wanted[id] = chosen.W > fitted.W || chosen.H > fitted.H
                ? new UiRect(chosen.X, chosen.Y, Math.Max(chosen.W, fitted.W), Math.Max(chosen.H, fitted.H))
                : fitted;
        Changed?.Invoke();
        return true;
    }

    // room this small under the content is left as it is
    private const float RoomLeft = 8;

    // wants the window no higher than its content, and no lower than its minimum: the height that was too much is not wanted back.
    // Where the person put it stays; one placed from the bottom-right corner keeps that edge. True when that lowered it.
    private bool Lower(string id, float need)
    {
        var spec = _specs[id];
        float h = MathF.Ceiling(Math.Max(need, spec.MinSize.H));   // a view too short for the content is no reason to lower it
        if (!_wanted.TryGetValue(id, out var wanted) || h > wanted.H - RoomLeft)
            return false;
        _wanted[id] = wanted with { Y = spec.FromBottomRight is null ? wanted.Y : wanted.Bottom - h, H = h };
        return true;
    }

    /// <summary>The content of a window the person has just finished resizing, measured at the width it has now (wrapped text needs
    /// another height at another width): whether everything showed at that size is judged by this.</summary>
    public void MeasuredAfterResize(string id, float width, float height, float least = 0)
    {
        int at = IndexOf(id);
        if (at < 0 || IsMinimized(id) || !_resizedNow.Contains(id))
            return;
        _needs[id] = (width, height, least);
        if (ShowsAll(id, _open[at].Rect))
            _partial.Remove(id);
        else
            _partial.Add(id);
    }

    /// <summary>A window at least as large as its content last measured, where it is one the viewer grows (see
    /// <see cref="FitToContent"/>); otherwise, or before it was measured, as it is.</summary>
    private UiRect Grown(string id, UiRect r)
    {
        if (!_needs.TryGetValue(id, out var need) || IsMinimized(id) || _partial.Contains(id) || _resizedNow.Contains(id))
            return r;
        float w = Math.Max(r.W, Math.Min(need.W, _bounds.W));
        float h = Math.Max(r.H, Math.Min(need.H, FitHeight));
        // a window placed from the bottom-right corner grows up and to the left, so those two edges stay
        var grown = _specs[id].FromBottomRight is null ? r with { W = w, H = h } : new UiRect(r.Right - w, r.Bottom - h, w, h);
        var fitted = Clamp(_specs[id], grown);
        // a window that grew down past the dock, or is taller than the space above it, moves up so it ends where the dock begins
        return Limit(id, fitted, grown: fitted.H > r.H);
    }

    /// <summary>Keeps where every open window is now (the viewer calls this as it closes).</summary>
    public void SavePlaces()
    {
        foreach (var (id, rect) in _open)
            Keep(id, rect);
        _places.Flush();
    }

    /// <summary>Saves an open window's place, marked as the person's only when they moved or resized it.</summary>
    private void Keep(string id, UiRect now)
    {
        _places.Set(id, KeptRect(id, now));
        _places.SetChosen(id, _dragged.Contains(id));
        _places.SetSized(id, _sized.Contains(id));
        _places.SetShowedAll(id, !_partial.Contains(id));
    }

    /// <summary>Whether a window of this size shows everything its content last measured: all of it, or, in a view too short for
    /// that, all the view's height with nothing but the long lists giving way. A window not measured yet counts as not.</summary>
    private bool ShowsAll(string id, UiRect r) => _needs.TryGetValue(id, out var need)
        && r.W >= Math.Min(need.W, _bounds.W) - 0.5f && r.H >= Math.Max(Math.Min(need.H, FitHeight), need.Least) - 0.5f;

    public UiRect? RectOf(string id) => IndexOf(id) is var at and >= 0 ? _open[at].Rect : null;

    /// <summary>The open floaters, bottom to top.</summary>
    public IReadOnlyList<FloaterState> OpenFloaters =>
        _open.Select((f, i) => new FloaterState(f.Id, f.Rect, i, i == _open.Count - 1)).ToArray();

    private int IndexOf(string id) => _open.FindIndex(f => f.Id == id);

    /// <summary>Brings the floater at <paramref name="at"/> to the top; true either way (it is open).</summary>
    private bool Raise(int at)
    {
        if (at == _open.Count - 1)
            return true;
        var f = _open[at];
        _open.RemoveAt(at);
        _open.Add(f);
        Changed?.Invoke();
        return true;
    }

    private void Replace(int at, UiRect rect, UiRect wanted, bool sized = false)
    {
        if (_open[at].Rect == rect)
            return;
        _open[at] = (_open[at].Id, rect);
        _wanted[_open[at].Id] = wanted;
        if (!IsMinimized(_open[at].Id))
        {
            _dragged.Add(_open[at].Id);   // a bar dragged while minimized goes back on restore
            if (sized)
            {
                string id = _open[at].Id;
                _sized.Add(id);
                _resizedNow.Add(id);
                if (ShowsAll(id, rect))
                    _partial.Remove(id);
                else
                    _partial.Add(id);
            }
        }
        Changed?.Invoke();
    }

    /// <summary>The rectangle made to fit: no smaller than the floater's minimum and no larger than the main view, then
    /// moved inside it. Where the main view is smaller than the minimum, the main view wins.</summary>
    private UiRect Clamp(FloaterSpec spec, UiRect r)
    {
        float w = Math.Min(Math.Max(r.W, spec.MinSize.W), _bounds.W);
        if (spec.MaxWidth > 0)
            w = Math.Min(w, spec.MaxWidth);
        float h = Math.Min(Math.Max(r.H, spec.MinSize.H), _bounds.H);
        float x = Math.Min(Math.Max(r.X, _bounds.X), _bounds.Right - w);
        float y = Math.Min(Math.Max(r.Y, _bounds.Y), _bounds.Bottom - h);
        return new UiRect(x, y, w, h);
    }
}
