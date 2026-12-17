// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Globalization;

namespace Viewer.Core.Media.Helper;

/// <summary>One line the viewer sends to the media helper.</summary>
public sealed record HelperCommand(string Verb, int Id = 0, int Width = 0, int Height = 0, string Map = "", bool Loop = false, bool Judge = false);

/// <summary>One line the helper sends back: what happened to a surface's playback, or to the pack.</summary>
public sealed record HelperReply(string Kind, int Id, long Frames = 0, long Samples = 0, int Rms = 0, string Detail = "");

/// <summary>The lines between the viewer and the media helper, one message each, over the helper's input and output.</summary>
public static class HelperWire
{
    public const int Version = 1;

    /// <summary>The largest side of a surface, in pixels.</summary>
    public const int MaxSide = 1024;

    /// <summary>The sample rate of the sound the helper sends (16-bit signed, one channel).</summary>
    public const int SoundRate = 44100;

    public static string Format(HelperCommand c) => c.Verb switch
    {
        "open" => string.Create(CultureInfo.InvariantCulture, $"open {c.Id} {c.Width} {c.Height} {c.Map}"),
        "close" => string.Create(CultureInfo.InvariantCulture, $"close {c.Id}"),
        "pack" => $"pack {c.Map}",
        // the session's token for the helper's loopback gate, 64 lower-case hex digits; it goes over the helper's input, never its command line
        "token" => $"token {c.Map}",
        // the person's switch for addresses on their own network: "local 1" allows them, "local 0" (the helper's start-up state) refuses them
        "local" => $"local {c.Map}",
        // a plain http address to play on a surface, repeating or not (the address is the rest of the line)
        // (playjudged: the same, for an address that named no video file: the helper plays it only if the site's answer says video)
        "playurl" => string.Create(CultureInfo.InvariantCulture, $"{(c.Judge ? "playjudged" : "playurl")} {c.Id} {(c.Loop ? 1 : 0)} {c.Map}"),
        // one more site that a surface may fetch from (the person allowed it); the helper fetches from no other site than the video's own and these
        "allow" => string.Create(CultureInfo.InvariantCulture, $"allow {c.Id} {c.Map}"),
        _ => c.Verb,
    };

    /// <summary>Null for a line that is not a well formed command.</summary>
    public static HelperCommand? Parse(string line)
    {
        // the map's name is the rest of the line: on Linux it is a path
        var parts = line.Split(' ', 5);
        if (parts is ["quit"]) return new("quit");
        // the folder of the video pack is the rest of the line
        if (line.StartsWith("pack ", StringComparison.Ordinal) && line.Length > 5) return new("pack", Map: line[5..]);
        if (line.Split(' ', 4) is ["playurl", var shown, var repeat and ("0" or "1"), { Length: > 0 } address] && Number(shown, out int urlSurface))
            return new("playurl", urlSurface, Map: address, Loop: repeat == "1");
        if (line.Split(' ', 4) is ["playjudged", var judgedShown, var judgedRepeat and ("0" or "1"), { Length: > 0 } judgedAddress] && Number(judgedShown, out int judgedSurface))
            return new("playurl", judgedSurface, Map: judgedAddress, Loop: judgedRepeat == "1", Judge: true);
        if (parts is ["token", { Length: 64 } token] && token.AsSpan().IndexOfAnyExcept("0123456789abcdef") < 0) return new("token", Map: token);
        if (parts is ["local", ("0" or "1") and var allowLocal]) return new("local", Map: allowLocal);
        if (parts is ["allow", var granted, { Length: > 0 } site] && Number(granted, out int allowed)) return new("allow", allowed, Map: site);
        if (parts is ["close", var gone] && Number(gone, out int closed)) return new("close", closed);
        if (parts is ["open", var id, var width, var height, var map] && Number(id, out int n) && Side(width, out int w) && Side(height, out int h) && map.Length > 0)
            return new("open", n, w, h, map);
        return null;

        static bool Number(string s, out int value) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        static bool Side(string s, out int value) => Number(s, out value) && value is >= 1 and <= MaxSide;
    }

    /// <summary>
    /// The helper's answers: "pack loaded", "playing 3", "ended 3 frames=50 samples=88200 rms=11000", "error 3 reason" and
    /// "error pack reason" (id 0), "needsite 3 address" and "refused 3 certificate address" (or "downgrade", or "notvideo"), and "left 3". Null for any other line.
    /// </summary>
    public static HelperReply? ParseReply(string line)
    {
        var parts = line.Split(' ', 3);
        if (parts is ["pack", "loaded"]) return new("pack", 0);
        // a block of the surface's sound: 16-bit mono samples at SoundRate, base64
        if (parts is ["sound", var heard, { Length: > 0 } block] && int.TryParse(heard, NumberStyles.None, CultureInfo.InvariantCulture, out int sounding)) return new("sound", sounding, Detail: block);
        // a surface's video leads to a site the helper was not told to allow: it stopped before any request to that site, and says where
        if (parts is ["needsite", var stopped, { Length: > 0 } address] && int.TryParse(stopped, NumberStyles.None, CultureInfo.InvariantCulture, out int needing)) return new("needsite", needing, Detail: address);
        // the gate refused to go on with an address (a certificate that failed the checks, or a move from https down to http): the kind, then the address
        if (parts is ["refused", var refusedId, { Length: > 0 } what] && int.TryParse(refusedId, NumberStyles.None, CultureInfo.InvariantCulture, out int refusing)
            && what.Split(' ', 2) is [("certificate" or "downgrade" or "notvideo" or "erroranswer" or "localaddress" or "localstopped"), { Length: > 0 }])
            return new("refused", refusing, Detail: what);
        // a surface's video went on from the person's own network to a public address
        if (parts is ["left", var gone] && int.TryParse(gone, NumberStyles.None, CultureInfo.InvariantCulture, out int leaving)) return new("left", leaving);
        if (parts is ["playing", var started] && int.TryParse(started, NumberStyles.None, CultureInfo.InvariantCulture, out int playing)) return new("playing", playing);
        if (parts is ["error", var which, var detail] && detail.Length > 0)
        {
            if (which == "pack") return new("error", 0, Detail: detail);
            if (int.TryParse(which, NumberStyles.None, CultureInfo.InvariantCulture, out int failed)) return new("error", failed, Detail: detail);
            return null;
        }
        if (parts is ["ended", var id, var figures] && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int ended))
        {
            var fields = figures.Split(' ');
            if (fields is [var f, var s, var r] && Field(f, "frames", out long frames) && Field(s, "samples", out long samples) && Field(r, "rms", out long rms) && rms <= int.MaxValue)
                return new("ended", ended, frames, samples, (int)rms);
        }
        return null;

        static bool Field(string text, string name, out long value)
        {
            value = 0;
            return text.StartsWith(name + "=", StringComparison.Ordinal) && long.TryParse(text.AsSpan(name.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }
    }
}
