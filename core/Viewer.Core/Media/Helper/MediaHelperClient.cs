// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.IO;
using Viewer.Core.Diagnostics;

namespace Viewer.Core.Media.Helper;

/// <summary>The running helper as the client sees it. Disposing it ends the process.</summary>
public interface IHelperLink : IDisposable
{
    void Send(string line);
    bool TryReceive(out string line);
    bool HasExited { get; }
}

/// <summary>
/// The viewer's side of the media helper. The process starts with the first surface and is told to quit with the last; one that does
/// not leave within <see cref="ExitLimit"/> is ended. A helper that dies on its own loses its surfaces, and after
/// <see cref="MaxFailures"/> such deaths no more are started. Used from one thread.
/// </summary>
public sealed class MediaHelperClient : IDisposable
{
    public const int MaxFailures = 3;
    public static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(2);

    private readonly Func<IHelperLink> _start;
    private readonly Func<TimeSpan> _clock;
    private readonly Dictionary<string, (int Id, SharedFrame Frame)> _surfaces = new(StringComparer.Ordinal);
    private readonly List<(IHelperLink Link, TimeSpan Since)> _leaving = [];
    private IHelperLink? _link;
    private int _next, _failures;

    private readonly CoreLog? _log;

    public MediaHelperClient(Func<IHelperLink> start, Func<TimeSpan> clock, CoreLog? log = null) => (_start, _clock, _log) = (start, clock, log);

    /// <summary>A client for the helper program at a full path, or null when there is none: then nothing of this exists.</summary>
    public static MediaHelperClient? ForProgram(string? path, CoreLog? log = null)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
        return Over(path, log);
    }

    // apart from ForProgram, so that asking with no program allocates nothing
    private static MediaHelperClient Over(string path, CoreLog? log)
    {
        var since = System.Diagnostics.Stopwatch.StartNew();
        return new MediaHelperClient(() => HelperProcessLink.Start(path), () => since.Elapsed, log);
    }

    private bool _on = true;

    /// <summary>Media switched on or off. Off closes every surface, which tells the helper to quit, and no surface is made.</summary>
    public bool On
    {
        get => _on;
        set
        {
            _on = value;
            if (!value)
                foreach (var key in new List<string>(_surfaces.Keys)) Close(key);
        }
    }

    public bool Running => _link is not null;
    public int ProcessId => (_link as HelperProcessLink)?.ProcessId ?? 0;
    public IReadOnlyCollection<string> Keys => _surfaces.Keys;

    /// <summary>The surface for a key, made and started on the first ask; null when the helper cannot be used.</summary>
    public SharedFrame? Open(string key, int width, int height)
    {
        if (_surfaces.TryGetValue(key, out var have)) return have.Frame;
        if (!_on || _failures >= MaxFailures) return null;
        try
        {
            _link ??= _start();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            _failures++;
            _log?.Warn("media.helper.start-failed", CoreLog.F("reason", e.GetType().Name));
            return null;
        }
        var frame = SharedFrame.Create(width, height);
        var added = (Id: ++_next, Frame: frame);
        _surfaces[key] = added;
        _link.Send(HelperWire.Format(new HelperCommand("open", added.Id, width, height, frame.Name)));
        return frame;
    }

    public void Close(string key)
    {
        if (!_surfaces.Remove(key, out var gone)) return;
        _link?.Send(HelperWire.Format(new HelperCommand("close", gone.Id)));
        gone.Frame.Dispose();
        if (_surfaces.Count == 0) Quit();
    }

    private void Quit()
    {
        if (_link is not { } link) return;
        link.Send(HelperWire.Format(new HelperCommand("quit")));
        _leaving.Add((link, _clock()));
        _link = null;
    }

    /// <summary>Every frame while the client exists: notices a helper that died and ends one that did not leave.</summary>
    public void Poll()
    {
        for (int i = _leaving.Count - 1; i >= 0; i--)
        {
            if (!_leaving[i].Link.HasExited && _clock() - _leaving[i].Since < ExitLimit) continue;
            _leaving[i].Link.Dispose();
            _leaving.RemoveAt(i);
        }
        if (_link is not { } link) return;
        while (link.TryReceive(out var line))
            _log?.Info("media.helper.said", CoreLog.F("line", line));
        if (!link.HasExited) return;
        _failures++;
        _log?.Warn("media.helper.died", CoreLog.F("surfaces", _surfaces.Count), CoreLog.F("failures", _failures));
        link.Dispose();
        _link = null;
        foreach (var surface in _surfaces.Values) surface.Frame.Dispose();
        _surfaces.Clear();
    }

    public void Dispose()
    {
        foreach (var surface in _surfaces.Values) surface.Frame.Dispose();
        _surfaces.Clear();
        Quit();
        foreach (var (link, _) in _leaving) link.Dispose();
        _leaving.Clear();
    }
}
