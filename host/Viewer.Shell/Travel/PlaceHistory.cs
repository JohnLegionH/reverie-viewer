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
/// A file that cannot be read is an empty history. Main thread only.
/// </summary>
public sealed class PlaceHistory
{
    /// <summary>The most arrivals kept; the oldest go first.</summary>
    public const int Limit = 500;

    public const string FolderName = "places";

    private sealed record Stored(string Region, float X, float Y, float Z, string Grid, DateTimeOffset At);

    private readonly List<PlaceEntry> _entries = new();

    public PlaceHistory(string? settingsDir, string grid, Guid account)
    {
        if (settingsDir is null)
            return;
        string key = new(grid.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray());
        FilePath = Path.Combine(settingsDir, FolderName, $"history-{key}-{account:N}.json");
        Read();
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
        Save();
        Changed?.Invoke();
    }

    private void Read()
    {
        try
        {
            if (!File.Exists(FilePath) || JsonSerializer.Deserialize<List<Stored>>(File.ReadAllText(FilePath!)) is not { } stored)
                return;
            _entries.AddRange(stored.Where(s => s is { Region.Length: > 0, Grid: not null })
                .Select(s => new PlaceEntry(s.Region, new Vector3(s.X, s.Y, s.Z), s.Grid, s.At)).Take(Limit));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _entries.Clear(); }
    }

    private void Save()
    {
        if (FilePath is null)
            return;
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
public sealed class ArrivalRecorder(PlaceHistory history, Func<PlacePoint?> here, Func<DateTimeOffset> clock)
{
    private static readonly TimeSpan FirstRead = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan GiveUp = TimeSpan.FromMinutes(2);

    private DateTimeOffset? _arrived;
    private PlacePoint? _seen;

    /// <summary>The agent has arrived somewhere.</summary>
    public void Expect()
    {
        Commit();   // one still being placed is kept as it was read
        _arrived = clock();
        _seen = null;
    }

    /// <summary>Main thread, every frame.</summary>
    public void Tick()
    {
        if (_arrived is not { } arrived)
            return;
        var waited = clock() - arrived;
        if (waited < FirstRead)
            return;
        if (here() is { Region.Length: > 0 } now)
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
            _arrived = null;
    }

    /// <summary>The session is ending: an arrival already read is kept.</summary>
    public void Flush()
    {
        if (_arrived is not null && _seen is null && here() is { Region.Length: > 0 } now)
            _seen = now;
        Commit();
    }

    private void Commit()
    {
        if (_arrived is { } at && _seen is { } place)
        {
            _arrived = null;
            _seen = null;
            history.Add(new PlaceEntry(place.Region, place.Position, place.Grid, at));
        }
    }
}
