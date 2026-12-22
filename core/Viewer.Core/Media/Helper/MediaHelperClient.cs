// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Viewer.Core.Diagnostics;
using Viewer.Core.Media.Video;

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
/// <see cref="MaxFailures"/> such deaths no more are started (<see cref="GivenUp"/>). Used from one thread.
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
    private string? _pack;

    private readonly CoreLog? _log;

    /// <summary>Makes a surface's shared memory; a test puts a failing one here.</summary>
    internal Func<int, int, SharedFrame> MakeFrame = SharedFrame.Create;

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
        MediaHelperClient client = null!;
        client = new MediaHelperClient(() => client.Folder is { } folder ? HelperProcessLink.StartIn(folder, path) : HelperProcessLink.Start(path), () => since.Elapsed, log);
        return client;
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

    private bool _allowLocal;

    /// <summary>
    /// Whether the helper may fetch from an address on the person's own network (the Preferences switch "Allow media from my own network"; off until set).
    /// Sent when the helper starts and at every change, so a helper that is running follows the switch at once.
    /// </summary>
    public bool AllowLocal
    {
        get => _allowLocal;
        set
        {
            if (_allowLocal == value) return;
            _allowLocal = value;
            _link?.Send(HelperWire.Format(new HelperCommand("local", Map: value ? "1" : "0")));
        }
    }

    /// <summary>Every line the helper says, as <see cref="Poll"/> reads it (answers to <see cref="PlayUrl"/> and <see cref="UsePack"/> among them).</summary>
    public event Action<string>? Said;

    /// <summary>
    /// Names the folder of the video pack for the helper to load its engine from; sent when the helper starts if it is not running yet
    /// (a pack alone starts nothing). False, and nothing sent, for anything but a full path on one line.
    /// </summary>
    public bool UsePack(string folder)
    {
        if (!OneLineFullPath(folder)) return false;
        _pack = folder;
        _link?.Send(HelperWire.Format(new HelperCommand("pack", Map: folder)));
        return true;
    }

    /// <summary>
    /// Plays an http or https address on a surface that is open, from the start (a surface that was playing another stops). False, and nothing sent,
    /// for an unknown surface or an address that is not an absolute http or https one on one line, or that the helper's gate cannot carry
    /// (<see cref="SiteGate.ForEngine"/>): nothing else is ever handed to the helper's engine. An https address is fetched by the helper's gate, not by the engine.
    /// The caller has asked the person about the address's site first; this class does not ask. <paramref name="judge"/> is for an address that named no
    /// video file: the helper plays it only if the site's answer says video, and says "refused ... notvideo" otherwise.
    /// </summary>
    public bool PlayUrl(string key, Uri address, bool loop, bool judge = false)
    {
        if (_link is null || !_surfaces.TryGetValue(key, out var surface)) return false;
        string text = address.AbsoluteUri;
        if (SiteGate.ForEngine(address) is null || text.AsSpan().IndexOfAny('\n', '\r') >= 0) return false;
        _link.Send(HelperWire.Format(new HelperCommand("playurl", surface.Id, Map: text, Loop: loop, Judge: judge)));
        return true;
    }

    /// <summary>
    /// A block of a surface's sound: its key, and 16-bit signed mono samples at <see cref="HelperWire.SoundRate"/>, as the helper decoded them.
    /// Raised from <see cref="Poll"/>. These lines are not logged and not passed to <see cref="Said"/>: there are dozens a second.
    /// </summary>
    public event Action<string, ReadOnlyMemory<byte>>? Sound;

    /// <summary>Tells the helper that a surface may fetch from one more site (the person allowed it). False for an unknown surface or a site that is not a plain host name.</summary>
    public bool AllowSite(string key, string site)
    {
        if (_link is null || !_surfaces.TryGetValue(key, out var surface)) return false;
        site = site.ToLowerInvariant();
        if (site.Length == 0 || site.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' or ':' or '[' or ']')) || (site.Contains(':') && (site[0] != '[' || site.LastIndexOf(':') > site.LastIndexOf(']')))) return false;
        _link.Send(HelperWire.Format(new HelperCommand("allow", surface.Id, Map: site)));
        return true;
    }

    /// <summary>The helper stopped a surface because its video leads to a site it was not told to allow: the surface's key and the address. Raised from <see cref="Poll"/>.</summary>
    public event Action<string, Uri>? NeedSite;

    /// <summary>The helper's gate refused to go on with an address of a surface: why (<see cref="VideoAddressKind.Certificate"/>, <see cref="VideoAddressKind.Downgrade"/> or <see cref="VideoAddressKind.NotVideo"/>) and the address. Raised from <see cref="Poll"/>.</summary>
    public event Action<string, VideoAddressKind, Uri>? Refused;

    /// <summary>What plays on a surface went on from the person's own network to a public address: the surface's key. Raised from <see cref="Poll"/>.</summary>
    public event Action<string>? LeftOwnNetwork;

    private static bool OneLineFullPath(string path) => path.Length > 0 && Path.IsPathFullyQualified(path) && path.AsSpan().IndexOfAny('\n', '\r') < 0;

    /// <summary>The helper's own folder on Windows (a full path, made when the helper starts); unset, one in the folder for temporary files.</summary>
    public string? Folder { get; set; }

    /// <summary>Set when the system would not start the helper with reduced rights: no further start is tried.</summary>
    public bool CannotStart { get; private set; }

    /// <summary>Raised once, when <see cref="CannotStart"/> is set.</summary>
    public event Action? StartRefused;

    /// <summary>True after <see cref="MaxFailures"/> helpers that died or did not start: no further start is tried.</summary>
    public bool GaveUp => _failures >= MaxFailures;

    /// <summary>Raised once, when <see cref="GaveUp"/> becomes true.</summary>
    public event Action? GivenUp;

    internal void SendForTest(string line) => _link?.Send(line);

    public bool Running => _link is not null;
    public int ProcessId => (_link as HelperProcessLink)?.ProcessId ?? 0;
    public IReadOnlyCollection<string> Keys => _surfaces.Keys;

    /// <summary>The surface for a key, made and started on the first ask; null when the helper cannot be used.</summary>
    public SharedFrame? Open(string key, int width, int height)
    {
        if (_surfaces.TryGetValue(key, out var have)) return have.Frame;
        if (!_on || CannotStart || GaveUp) return null;
        SharedFrame? frame = null;
        try
        {
            // the picture's memory first: when it cannot be made, no process is started for it
            frame = MakeFrame(width, height);
            if (_link is null)
            {
                _link = _start();
                // first of all, over its input: the token the helper's loopback gate asks for, new for every helper (a command line can be read by other programs)
                _link.Send(HelperWire.Format(new HelperCommand("token", Map: Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)))));
                if (_pack is not null) _link.Send(HelperWire.Format(new HelperCommand("pack", Map: _pack)));
                if (_allowLocal) _link.Send(HelperWire.Format(new HelperCommand("local", Map: "1")));
            }
        }
        catch (HelperRefusedException e)
        {
            frame?.Dispose();
            // the same start would be refused again, and there is no other way it is started
            CannotStart = true;
            _log?.Warn("media.helper.start-refused", CoreLog.F("reason", e.Message));
            StartRefused?.Invoke();
            return null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            frame?.Dispose();
            _log?.Warn("media.helper.start-failed", CoreLog.F("reason", e.GetType().Name));
            Failed();
            return null;
        }
        var added = (Id: ++_next, Frame: frame);
        _surfaces[key] = added;
        _link.Send(HelperWire.Format(new HelperCommand("open", added.Id, width, height, frame.Name)));
        return frame;
    }

    /// <summary>
    /// Makes the surfaces be these keys, square and <paramref name="side"/> pixels, and says whether the set changed. New ones are
    /// opened before old ones are closed, so replacing every surface keeps the same helper.
    /// </summary>
    public bool Show(IReadOnlyList<string> wanted, int side)
    {
        bool changed = false;
        foreach (var key in wanted)
            if (!_surfaces.ContainsKey(key))
                changed |= Open(key, side, side) is not null;
        foreach (var key in new List<string>(_surfaces.Keys))
        {
            if (wanted.Contains(key)) continue;
            Close(key);
            changed = true;
        }
        return changed;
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
        {
            if (line.StartsWith("sound ", StringComparison.Ordinal))
            {
                RaiseSound(line);
                continue;
            }
            if (line.StartsWith("needsite ", StringComparison.Ordinal))
            {
                RaiseNeedSite(line);
                continue;
            }
            if (line.StartsWith("refused ", StringComparison.Ordinal))
            {
                RaiseRefused(line);
                continue;
            }
            _log?.Info("media.helper.said", CoreLog.F("line", line));
            if (HelperWire.ParseReply(line) is { Kind: "left" } left)
                foreach (var (key, surface) in _surfaces)
                    if (surface.Id == left.Id)
                        LeftOwnNetwork?.Invoke(key);
            Said?.Invoke(line);
        }
        if (!link.HasExited) return;
        _failures++;
        _log?.Warn("media.helper.died", CoreLog.F("surfaces", _surfaces.Count), CoreLog.F("failures", _failures));
        link.Dispose();
        _link = null;
        foreach (var surface in _surfaces.Values) surface.Frame.Dispose();
        _surfaces.Clear();
        if (GaveUp) GivenUp?.Invoke();
    }

    // one more helper that died or did not start; the last one that is tried says so
    private void Failed()
    {
        _failures++;
        if (GaveUp) GivenUp?.Invoke();
    }

    private void RaiseNeedSite(string line)
    {
        if (HelperWire.ParseReply(line) is not { Kind: "needsite" } reply || !Uri.TryCreate(reply.Detail, UriKind.Absolute, out var address)) return;
        foreach (var (key, surface) in _surfaces)
        {
            if (surface.Id != reply.Id) continue;
            // the address may carry a token in its query: only the site is logged
            _log?.Info("media.helper.needsite", CoreLog.F("site", address.Host));
            NeedSite?.Invoke(key, address);
            return;
        }
    }

    private void RaiseRefused(string line)
    {
        if (HelperWire.ParseReply(line) is not { Kind: "refused" } reply || reply.Detail.Split(' ', 2) is not [var kind, var text] || !Uri.TryCreate(text, UriKind.Absolute, out var address)) return;
        var why = kind switch { "certificate" => VideoAddressKind.Certificate, "notvideo" => VideoAddressKind.NotVideo, "erroranswer" => VideoAddressKind.ErrorAnswer, "localaddress" => VideoAddressKind.LocalAddress, "localstopped" => VideoAddressKind.LocalStopped, _ => VideoAddressKind.Downgrade };
        foreach (var (key, surface) in _surfaces)
        {
            if (surface.Id != reply.Id) continue;
            // only the site and the kind are logged: the address may carry a token
            _log?.Info("media.helper.refused", CoreLog.F("site", address.Host), CoreLog.F("why", kind));
            Refused?.Invoke(key, why, address);
            return;
        }
    }

    private void RaiseSound(string line)
    {
        if (Sound is not { } handler || HelperWire.ParseReply(line) is not { Kind: "sound" } reply) return;
        // a block for a surface that is closed by now is dropped
        foreach (var (key, surface) in _surfaces)
        {
            if (surface.Id != reply.Id) continue;
            try { handler(key, Convert.FromBase64String(reply.Detail)); }
            catch (FormatException) { }   // a damaged block: dropped
            return;
        }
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
