// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Viewer.Shell;

/// <summary>The interface size: one scale for the whole interface, applied once at the root.</summary>
public static class InterfaceSize
{
    /// <summary>The range the interface size takes, in percent.</summary>
    public const int MinPercent = 75, MaxPercent = 200;

    /// <summary>The default for a screen: its display scale (dots per inch over 96), within the range. No reading (0 or less) is 100.</summary>
    public static int DefaultFor(float dpi) =>
        dpi > 0 ? Math.Clamp((int)MathF.Round(dpi * 100f / 96f), MinPercent, MaxPercent) : 100;

    /// <summary>The person's stored size when there is one (within the range), else the screen's default.</summary>
    public static int Effective(int? stored, float dpi) =>
        stored is { } s ? Math.Clamp(s, MinPercent, MaxPercent) : DefaultFor(dpi);
}

/// <summary>Follows the screen the window is on: a move to a screen with another scale gives a new size, unless the person set their own.</summary>
public sealed class InterfaceSizeTracker(int? stored)
{
    private float _dpi;

    public int? Stored { get; private set; } = stored;

    /// <summary>The size in force (0 before the first reading).</summary>
    public int Current { get; private set; }

    /// <summary>A reading of the window's screen and its dots per inch. True when the size in force changed.</summary>
    public bool Observe(int screen, float dpi)
    {
        _dpi = dpi;
        return Settle();
    }

    /// <summary>The person sets their own size (null: follow the screen again). True when the size in force changed.</summary>
    public bool SetStored(int? percent)
    {
        Stored = percent;
        return Settle();
    }

    private bool Settle()
    {
        int next = InterfaceSize.Effective(Stored, _dpi);
        if (next == Current)
            return false;
        Current = next;
        return true;
    }
}

/// <summary>
/// Which menu of the menu bar is open and which title has the keyboard. A menu opens on a click only; once one is open, the pointer
/// moving onto another title opens that one instead (as the official viewer's menu bar does); with nothing open, moving over the
/// titles opens nothing. Left and Right move between titles and carry an open menu along.
/// </summary>
public sealed class MenuBarState(int titles)
{
    public int Titles { get; } = titles;

    /// <summary>The open menu, or null.</summary>
    public int? Open { get; private set; }

    /// <summary>The title that has the keyboard.</summary>
    public int Focused { get; private set; }

    /// <summary>A click on a title: opens its menu, or closes it when it is the one open.</summary>
    public void Click(int title)
    {
        if (title < 0 || title >= Titles)
            return;
        Focused = title;
        Open = Open == title ? null : title;
    }

    /// <summary>The pointer is over a title.</summary>
    public void Hover(int title)
    {
        if (Open is null || title < 0 || title >= Titles)
            return;
        Focused = title;
        Open = title;
    }

    /// <summary>Left (-1) or Right (+1), wrapping round the ends.</summary>
    public void Arrow(int step)
    {
        if (Titles == 0)
            return;
        Focused = ((Focused + Math.Sign(step)) % Titles + Titles) % Titles;
        if (Open is not null)
            Open = Focused;
    }

    /// <summary>Enter, Space or Down on the focused title: opens its menu.</summary>
    public void Activate()
    {
        if (Titles > 0)
            Open = Focused;
    }

    /// <summary>Escape, a click outside, or an entry chosen.</summary>
    public void Close() => Open = null;
}

/// <summary>What the location field shows in display mode: the parcel (only when it has a name of its own), the region once, the grid's
/// host while visiting another grid ("(host:port)"; null at home), and the coordinates.</summary>
public sealed record LocationParts(string? Parcel, string Region, string Coordinates, string? Host = null)
{
    /// <summary>The region with its grid's host after it, as one text: "Region (host:port)", or the region alone at home.</summary>
    public string Place => Host is null ? Region : $"{Region} {Host}";

    /// <summary>The whole place as the tooltip shows it: parcel, region, host and coordinates.</summary>
    public string Full => string.Join(" ", new[] { Parcel, Region, Host, Coordinates }.Where(t => !string.IsNullOrEmpty(t)));
}

/// <summary>
/// How the location field's display fits its width. The grid's host is never cut and the region and parcel names are shortened with an
/// ellipsis first: the coordinates go first, then the parcel's name is shortened, then the region's (each to no less than a few
/// characters). The full text is in the tooltip. Widths in interface units, measured by the caller.
/// </summary>
public static class LocationFit
{
    /// <summary>The least width a shortened name keeps (about three characters and the ellipsis).</summary>
    public const float MinName = 36;

    /// <summary>The text shortened to fit <paramref name="width"/> as measured by <paramref name="measure"/>: the longest start of it that fits
    /// with an ellipsis after it (spaces before the ellipsis dropped), never less than one character; the text itself when it fits.</summary>
    public static string Shorten(string text, float width, Func<string, float> measure)
    {
        if (text.Length == 0 || measure(text) <= width)
            return text;
        for (int n = text.Length - 1; n > 1; n--)
        {
            string cut = text[..n].TrimEnd() + "\u2026";
            if (measure(cut) <= width)
                return cut;
        }
        return text[..1] + "\u2026";
    }

    /// <summary>The least room the names need beside the host: the host, a gap and the region's least width (the region's least width alone
    /// at home).</summary>
    public static float LeastNames(float host, float gap) => host > 0 ? host + gap + MinName : MinName;

    /// <summary>The widths to give each part: the parcel's and the region's (each at most its full width), whether the coordinates show,
    /// and the host's (always its full width). <paramref name="gap"/> is the space between two parts shown.</summary>
    public static (float Parcel, float Region, bool Coordinates, float Host) Widths(float room, float parcel, float region, float host, float coordinates, float gap)
    {
        // the gaps between the names and the host that show (a parcel of width 0 is not shown)
        float nameGaps = (parcel > 0 ? gap : 0) + (host > 0 ? gap : 0);
        if (parcel + region + host + nameGaps + gap + coordinates <= room)
            return (parcel, region, true, host);
        float names = Math.Max(0, room - host - nameGaps);
        if (parcel + region <= names)
            return (parcel, region, false, host);
        // the parcel gives way first, then the region; each keeps a few characters and the ellipsis
        float p = parcel > 0 ? Math.Min(parcel, Math.Max(MinName, names - region)) : 0;
        if (p > 0 && names - p < Math.Min(region, MinName))
        {
            // not even both short names fit: the parcel's name goes (with its gap) and the region keeps what is left
            p = 0;
            names += gap;
        }
        float r = Math.Min(region, Math.Max(Math.Min(region, MinName), names - p));
        return (p, r, false, host);
    }
}

/// <summary>A place typed into the location field: a region name, with a position when one was given, and the grid it is on
/// ("host:port") when the place names one (a Hypergrid address, or a place in the teleport history).</summary>
public sealed record LocationAddress(string Region, Vector3? Position, string? Grid = null)
{
    /// <summary>The place as a travel address (<see cref="Viewer.Core.Links.TravelAddress"/>).</summary>
    public Viewer.Core.Links.TravelAddress Travel
    {
        get
        {
            string? host = Grid is null ? null : Viewer.Core.Links.GridKeys.HostOf(Grid);
            int? port = Grid is not null && int.TryParse(Grid[(Grid.LastIndexOf(':') + 1)..], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int p) ? p : null;
            var at = Position ?? new Vector3(128, 128, 0);
            return new Viewer.Core.Links.TravelAddress(host, port, Region, at, Position is null ? 0 : 3);
        }
    }
}

public static class LocationField
{
    /// <summary>The display-mode parts, or null without a region. The position is rounded to whole metres and, while the avatar
    /// moves, to every second metre (faster than a walk's 1.5 m/s) or every fourth (faster than 6 m/s), so the numbers do not flicker
    /// (the location bar's rule, <see cref="LocationText"/>).</summary>
    /// <param name="host">The visited grid's host ("host:port") while the region is on another grid than home: the region is shown with it.</param>
    public static LocationParts? Display(string? region, string? parcel, Vector3 position, float speed, string? host = null)
    {
        if (string.IsNullOrWhiteSpace(region))
            return null;
        int x = (int)(position.X + 0.5f), y = (int)(position.Y + 0.5f), z = (int)(position.Z + 0.5f);
        if (speed > 6f) { x -= x % 4; y -= y % 4; }
        else if (speed > 1.5f) { x -= x % 2; y -= y % 2; }
        string coords = $"{x}, {y}, {z}";
        string name = region.Trim();
        string? own = string.IsNullOrWhiteSpace(parcel) || string.Equals(parcel.Trim(), name, StringComparison.OrdinalIgnoreCase) ? null : parcel.Trim();
        return new LocationParts(own, name, coords, string.IsNullOrWhiteSpace(host) ? null : $"({host.Trim()})");
    }

    /// <summary>Reads "Region name" or "Region name/x/y/z" (y and z may be left out), also as a secondlife:// or hop:// address. Null
    /// when the text is no place: empty, no region, a coordinate that is not a number or is off the region (x and y 0 to 256, z 0 to
    /// 4096), or more than three coordinates.</summary>
    /// <remarks>A Hypergrid address (hop://host:port/Region/x/y/z, host:port:Region, host:port Region, http(s)://host:port/ Region) is
    /// read by <see cref="Viewer.Core.Links.TravelAddressParser"/> and keeps its grid.</remarks>
    public static LocationAddress? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        string t = text.Trim();
        if (Viewer.Core.Links.TravelAddressParser.Parse(t) is { IsHypergrid: true } hg)
            return new LocationAddress(hg.Region, hg.Coordinates > 0 ? hg.Position : null, hg.Grid);
        if (t.StartsWith("hop://", StringComparison.OrdinalIgnoreCase))
            return null;   // a hop address the reader refused (no region, a bad port)
        if (t.StartsWith("secondlife://", StringComparison.OrdinalIgnoreCase))
            t = t["secondlife://".Length..];
        string[] parts = t.Split('/');
        if (parts.Length > 4)
            return null;
        string region = Uri.UnescapeDataString(parts[0]).Trim();
        if (region.Length == 0)
            return null;
        if (parts.Length == 1)
            return new LocationAddress(region, null);
        var numbers = new float[3];
        float[] limits = [256, 256, 4096];
        for (int i = 1; i < parts.Length; i++)
        {
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || v < 0 || v > limits[i - 1])
                return null;
            numbers[i - 1] = v;
        }
        return new LocationAddress(region, new Vector3(numbers[0], numbers[1], numbers[2]));
    }
}

/// <summary>The top bar's rows: the three zones in one row while they fit, else the location zone on its own row under the menus.</summary>
public static class TopBarLayout
{
    /// <summary>The bar's height for one row, and the gap between zones (logical pixels).</summary>
    public const float RowHeight = 38, ZoneGap = 12;

    /// <summary>True when the location zone goes to its own row.</summary>
    public static bool LocationOnOwnRow(float width, float left, float centre, float right) =>
        left + centre + right + 2 * ZoneGap > width;

    /// <summary>True when even the menus and the status area do not fit one row: the status area goes to the second row, after the location.</summary>
    public static bool StatusOnSecondRow(float width, float left, float centre, float right) => left + right + ZoneGap > width;

    /// <summary>
    /// True when the parcel music and video controls go to a row of their own: the status area, with those controls in it, does not fit even a row
    /// to itself, so they leave it (the status area stays where it is, without them).
    /// </summary>
    public static bool MediaOnOwnRow(float width, float left, float centre, float rightWithMedia) =>
        StatusOnSecondRow(width, left, centre, rightWithMedia) && rightWithMedia > width;

    /// <summary>The bar's height for the width.</summary>
    public static float Height(float width, float left, float centre, float right) =>
        LocationOnOwnRow(width, left, centre, right) ? 2 * RowHeight : RowHeight;
}

/// <summary>The operating system's window title.</summary>
public static class WindowTitleText
{
    /// <summary>"Reverie Viewer" before login; "Reverie Viewer - avatar - grid" once logged in. Control characters become spaces.</summary>
    public static string For(StringTable strings, string? avatarName, string? gridName)
    {
        string product = strings.Get("brand.product");
        string avatar = Clean(avatarName);
        if (avatar.Length == 0)
            return product;
        string grid = Clean(gridName);
        return grid.Length == 0 ? $"{product} - {avatar}" : $"{product} - {avatar} - {grid}";
    }

    private static string Clean(string? text) =>
        string.Join(' ', new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>Where the avatar was before each teleport, newest last, for the Back button.</summary>
public sealed class TeleportHistory
{
    public const int Capacity = 20;

    private readonly List<LocationAddress> _places = new();

    public int Count => _places.Count;

    /// <summary>Raised when a place is added or taken.</summary>
    public event Action? Changed;

    private object? _session;
    private Action? _undo;   // takes back what the last trip asked for did to the list, until that trip has ended

    /// <summary>The session the places belong to (null: none). The list ends with its session: another account, or another login, is
    /// never offered where this one has been.</summary>
    public void BelongsTo(object? session)
    {
        if (ReferenceEquals(session, _session))
            return;
        _session = session;
        _undo = null;
        if (_places.Count == 0)
            return;
        _places.Clear();
        Changed?.Invoke();
    }

    /// <summary>Asks for a trip to <paramref name="to"/>; the place left, <paramref name="from"/>, is remembered only when the trip was
    /// asked for (<paramref name="travel"/> returns false when it is refused).</summary>
    public void Go(LocationAddress to, LocationAddress? from, Func<LocationAddress, bool> travel)
    {
        if (!travel(to))
            return;
        _undo = null;
        if (from is not { } left)
            return;
        Departed(left);
        _undo = () =>
        {
            if (_places.Count > 0 && _places[^1] == left)
                Back();
        };
    }

    /// <summary>Asks for the trip back. A refused trip keeps its place.</summary>
    public void GoBack(Func<LocationAddress, bool> travel)
    {
        if (Peek is not { } back || !travel(back))
            return;
        Back();
        _undo = () => Departed(back);
    }

    /// <summary>The grid refused the trip asked for last: the list is as it was before it.</summary>
    public void Refused()
    {
        var undo = _undo;
        _undo = null;
        undo?.Invoke();
    }

    /// <summary>The trip asked for last has ended some other way.</summary>
    public void Settled() => _undo = null;

    /// <summary>The avatar left <paramref name="from"/> by teleport.</summary>
    public void Departed(LocationAddress from)
    {
        _places.Add(from);
        if (_places.Count > Capacity)
            _places.RemoveAt(0);
        Changed?.Invoke();
    }

    /// <summary>The place Back goes to (and removes it), or null when there is none.</summary>
    public LocationAddress? Back()
    {
        if (_places.Count == 0)
            return null;
        var last = _places[^1];
        _places.RemoveAt(_places.Count - 1);
        Changed?.Invoke();
        return last;
    }

    public LocationAddress? Peek => _places.Count == 0 ? null : _places[^1];
}

/// <summary>What Check for updates found.</summary>
public enum UpdateOutcome { UpToDate, Available, CouldNotCheck }

public sealed record UpdateResult(UpdateOutcome Outcome, string? Version = null, string? Url = null);

/// <summary>
/// Check for updates: one request for the project's latest release (GitHub's releases API), its version compared with this build's.
/// Run when the person chooses it from the menu, and at a start only when they said yes (<see cref="UpdateAtStart"/>).
/// </summary>
public static class UpdateCheck
{
    public const string LatestReleaseApi = "https://api.github.com/repos/JohnLegionH/reverie-viewer/releases/latest";

    /// <summary>Reads the answer to the request: its status code and body.</summary>
    public static UpdateResult Interpret(int status, string? body, string currentVersion)
    {
        if (status != 200 || body is null)
            return new(UpdateOutcome.CouldNotCheck);
        JsonObject? o;
        try { o = JsonNode.Parse(body) as JsonObject; }
        catch (System.Text.Json.JsonException) { return new(UpdateOutcome.CouldNotCheck); }
        string? tag = o?["tag_name"] is JsonValue tv && tv.TryGetValue(out string? s) ? s : null;
        string? url = o?["html_url"] is JsonValue uv && uv.TryGetValue(out string? u) ? u : null;
        if (tag is null || Compare(tag, currentVersion) is not { } order)
            return new(UpdateOutcome.CouldNotCheck);
        return order > 0 ? new(UpdateOutcome.Available, Numbers(tag), url) : new(UpdateOutcome.UpToDate, Numbers(tag), url);
    }

    /// <summary>The request the viewer makes: a bounded GET through the outbound rules and the platform's certificate check, naming only
    /// the viewer ("ReverieViewer"). Nothing is downloaded beyond the answer.</summary>
    public static Func<string, Task<(int Status, string? Body)>> HttpGet(Viewer.Core.Net.OutboundPolicy policy, Viewer.Core.Diagnostics.CoreLog log) =>
        async url =>
        {
            using var http = Viewer.Core.Net.OutboundHttp.CreateClient(policy, log, RequestTime);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ReverieViewer");
            using var limit = new CancellationTokenSource(RequestTime);   // the body too, not only the headers
            var reply = await Viewer.Core.Net.BoundedHttp.GetBoundedAsync(http, new Uri(url), LargestAnswer, limit.Token).ConfigureAwait(false);
            return (reply.Status ?? 0, reply.Body is null ? null : System.Text.Encoding.UTF8.GetString(reply.Body));
        };

    private static readonly TimeSpan RequestTime = TimeSpan.FromSeconds(15);
    private const int LargestAnswer = 1024 * 1024;

    /// <summary>Asks through <paramref name="get"/> (url to status and body; it may throw) and reads the answer.</summary>
    public static async Task<UpdateResult> RunAsync(Func<string, Task<(int Status, string? Body)>> get, string currentVersion)
    {
        try
        {
            var (status, body) = await get(LatestReleaseApi).ConfigureAwait(false);
            return Interpret(status, body, currentVersion);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or Viewer.Core.Net.OutboundDeniedException)
        {
            return new(UpdateOutcome.CouldNotCheck);
        }
    }

    /// <summary>Compares two versions ("v0.2.0", "0.1.0 (early preview)"): below 0, 0 or above 0. Null when either is not a version.
    /// Missing parts count as 0.</summary>
    public static int? Compare(string a, string b)
    {
        if (Parts(a) is not { } x || Parts(b) is not { } y)
            return null;
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0)
                return c;
        }
        return 0;
    }

    private static string Numbers(string version) => string.Join('.', Parts(version)!);

    private static int[]? Parts(string version)
    {
        string t = version.Trim();
        if (t.StartsWith('v') || t.StartsWith('V'))
            t = t[1..];
        int end = 0;
        while (end < t.Length && (char.IsAsciiDigit(t[end]) || t[end] == '.'))
            end++;
        var pieces = t[..end].Split('.');
        if (end == 0 || pieces.Any(p => p.Length == 0))
            return null;
        return pieces.Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : -1).ToArray() is var n2 && n2.All(n => n >= 0) ? n2 : null;
    }
}

/// <summary>A window's remembered place and size inside the viewer, kept per window and pulled back on-screen.</summary>
public readonly record struct ChromeRect(float X, float Y, float W, float H);

public static class WindowChromePlace
{
    /// <summary>The title bar's height (the part that must stay on screen to be grabbed).</summary>
    public const float TitleBarHeight = 42;

    /// <summary>Where a window opens: its remembered rectangle pulled on-screen, else its default size centred.</summary>
    public static ChromeRect Open(ChromeRect? remembered, float defaultW, float defaultH, float minW, float minH, float viewW, float viewH)
    {
        if (remembered is { } r)
            return PullOnScreen(r, minW, minH, viewW, viewH);
        float w = Math.Min(Math.Max(defaultW, minW), viewW), h = Math.Min(Math.Max(defaultH, minH), viewH);
        return new ChromeRect(MathF.Floor((viewW - w) / 2), MathF.Floor((viewH - h) / 2), w, h);
    }

    /// <summary>A rectangle pulled back so its whole title bar is inside the view, no smaller than the minimum and no larger than the view.</summary>
    public static ChromeRect PullOnScreen(ChromeRect r, float minW, float minH, float viewW, float viewH)
    {
        float w = Math.Min(Math.Max(r.W, minW), viewW), h = Math.Min(Math.Max(r.H, minH), viewH);
        float x = Math.Clamp(r.X, 0, Math.Max(0, viewW - w));
        float y = Math.Clamp(r.Y, 0, Math.Max(0, viewH - TitleBarHeight));
        return new ChromeRect(x, y, w, h);
    }

    /// <summary>The remembered rectangle as settings text, and read back (null when the text is not one).</summary>
    public static string Write(ChromeRect r) =>
        string.Join(',', new[] { r.X, r.Y, r.W, r.H }.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));

    public static ChromeRect? Read(string? text)
    {
        var parts = (text ?? "").Split(',');
        if (parts.Length != 4)
            return null;
        var v = new float[4];
        for (int i = 0; i < 4; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !float.IsFinite(v[i]))
                return null;
        return v[2] > 0 && v[3] > 0 ? new ChromeRect(v[0], v[1], v[2], v[3]) : null;
    }
}
