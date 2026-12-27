// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text.Json;

namespace Viewer.Shell.Travel;

/// <summary>Where the agent is: a region, the place in it and the grid ("host:port") the region is on.</summary>
public sealed record PlacePoint(string Region, Vector3 Position, string Grid);

/// <summary>One arrival: the place, the grid and when.</summary>
public sealed record PlaceEntry(string Region, Vector3 Position, string Grid, DateTimeOffset At);

/// <summary>
/// The teleport history of one account on one login grid, newest first, kept in the viewer's own settings folder
/// (places/history-GRID-ACCOUNT.json) so it is there at the next login. With no folder it lasts as long as the object.
/// A file that cannot be read is never written over: it is read again at the next change, and a damaged one is kept aside under
/// another name. Main thread only.
/// </summary>
public sealed class PlaceHistory
{
    /// <summary>The most arrivals kept; the oldest go first.</summary>
    public const int Limit = 500;

    public const string FolderName = "places";

    private sealed record Stored(string Region, float X, float Y, float Z, string Grid, DateTimeOffset At);

    private readonly List<PlaceEntry> _entries = new();
    private bool _unread;     // the file is there and has not been read: it is not written until it has been
    private bool _cleared;    // cleared while unread: what the file holds does not come back

    public PlaceHistory(string? settingsDir, string grid, Guid account)
    {
        if (settingsDir is null)
            return;
        string key = new(grid.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray());
        FilePath = Path.Combine(settingsDir, FolderName, $"history-{key}-{account:N}.json");
        _unread = !Read();
    }

    /// <summary>The file the history is kept in; null when it is not kept.</summary>
    public string? FilePath { get; }

    /// <summary>The arrivals, newest first.</summary>
    public IReadOnlyList<PlaceEntry> Entries => _entries;

    /// <summary>Raised when an arrival is added or the history cleared.</summary>
    public event Action? Changed;

    public void Add(PlaceEntry entry)
    {
        _entries.Insert(0, entry);
        if (_entries.Count > Limit)
            _entries.RemoveRange(Limit, _entries.Count - Limit);
        Save();
        Changed?.Invoke();
    }

    public void Clear()
    {
        _entries.Clear();
        _cleared = _unread;
        Save();
        Changed?.Invoke();
    }

    /// <summary>Puts the file's arrivals after those already held. False when the file is there and could not be read or moved aside.</summary>
    private bool Read()
    {
        try
        {
            if (!File.Exists(FilePath))
                return true;
            string text = File.ReadAllText(FilePath!);
            List<Stored>? stored = null;
            try { stored = JsonSerializer.Deserialize<List<Stored>>(text); }
            catch (JsonException) { }
            if (stored is null)
            {
                SetAside();
                return true;
            }
            if (!_cleared)
                _entries.AddRange(stored.Where(s => s is { Region.Length: > 0, Grid: not null })
                    .Select(s => new PlaceEntry(s.Region, new Vector3(s.X, s.Y, s.Z), s.Grid, s.At)));
            if (_entries.Count > Limit)
                _entries.RemoveRange(Limit, _entries.Count - Limit);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Moves a damaged file to a name nothing has, so what it holds is not lost.</summary>
    private void SetAside()
    {
        string aside = FilePath + ".damaged";
        for (int n = 2; File.Exists(aside); n++)
            aside = $"{FilePath}.damaged-{n}";
        File.Move(FilePath!, aside);
    }

    private void Save()
    {
        if (FilePath is null)
            return;
        if (_unread)
        {
            if (!Read())
                return;
            _unread = _cleared = false;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temp = FilePath + ".new";
            File.WriteAllText(temp, JsonSerializer.Serialize(_entries.Select(e => new Stored(e.Region, e.Position.X, e.Position.Y, e.Position.Z, e.Grid, e.At))));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the history stays for this session
    }
}

/// <summary>
/// Turns each arrival (a login, or a teleport that ended) into one history entry. The place is not certain at the moment of
/// arrival (the new region's name and the agent's position come with later messages), so it is read a little after, and kept
/// up to date for a moment while the agent stays in that region. A region crossing never calls <see cref="Expect"/>.
/// </summary>
public sealed class ArrivalRecorder(PlaceHistory history, Func<PlacePoint?> here, Func<DateTimeOffset> clock, Func<PlacePoint?>? region = null)
{
    private static readonly TimeSpan FirstRead = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan GiveUp = TimeSpan.FromMinutes(2);

    private readonly Func<PlacePoint?>? _region = region;
    private DateTimeOffset? _arrived;
    private PlacePoint? _seen;
    private PlacePoint? _early;   // the place as it stood at the arrival: used only when the agent leaves before a later read
    private int _crossed;

    /// <summary>The agent has arrived somewhere.</summary>
    public void Expect()
    {
        var early = here() is { Region.Length: > 0 } now ? now : _region?.Invoke();
        // said twice before anything was read, and for one region: it is one arrival
        if (_arrived is not null && _seen is null && early is not null && _early is not null && early.Region == _early.Region && early.Grid == _early.Grid
            && Volatile.Read(ref _crossed) == 0)
            return;
        Commit();   // one still being placed is kept as it was read
        _arrived = clock();
        _seen = null;
        _early = early;
        Interlocked.Exchange(ref _crossed, 0);
    }

    /// <summary>The agent walked over a border. Safe from any thread.</summary>
    public void Crossed() => Interlocked.Exchange(ref _crossed, 1);

    /// <summary>Main thread, every frame.</summary>
    public void Tick()
    {
        if (_arrived is not { } arrived)
            return;
        var waited = clock() - arrived;
        var read = waited < FirstRead ? null : here();
        if (Interlocked.Exchange(ref _crossed, 0) != 0)
        {
            Commit();   // the agent has walked on: what is read now is the next region's
            _arrived = null;
            return;
        }
        if (waited < FirstRead)
            return;
        if (read is { Region.Length: > 0 } now)
        {
            if (_seen is not null && (_seen.Region != now.Region || _seen.Grid != now.Grid))
            {
                Commit();   // the agent has already moved on
                return;
            }
            _seen = now;
        }
        if (_seen is not null && waited >= Settled)
            Commit();
        else if (waited >= GiveUp)
        {
            Commit();
            _arrived = null;
        }
    }

    /// <summary>The session is ending: an arrival already read is kept.</summary>
    public void Flush()
    {
        if (_arrived is not null && _seen is null && Volatile.Read(ref _crossed) == 0 && here() is { Region.Length: > 0 } now)
            _seen = now;
        Commit();
    }

    private void Commit()
    {
        if (_arrived is { } at && (_seen ?? _early) is { } place)
        {
            _arrived = null;
            _seen = null;
            _early = null;
            history.Add(new PlaceEntry(place.Region, place.Position, place.Grid, at));
        }
    }
}
