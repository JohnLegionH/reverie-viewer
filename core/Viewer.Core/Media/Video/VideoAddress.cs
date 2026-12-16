// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Frozen;

namespace Viewer.Core.Media.Video;

/// <summary>
/// Why a media address is not played, or <see cref="Ok"/>. <see cref="Certificate"/>, <see cref="Downgrade"/> and <see cref="LocalAddress"/> are never given by
/// <see cref="VideoAddress.Check"/>: the gate that fetches an https address says them after the fact (the site's certificate failed the platform's checks;
/// an https answer pointed down to plain http on the same site; the address leads to the person's own network and "Allow media from my own network" is off).
/// <see cref="LocalStopped"/> is for a video that was playing from the person's own network when that switch was turned off.
/// </summary>
public enum VideoAddressKind { Ok, Empty, NotHttp, Certificate, Downgrade, NotVideo, ErrorAnswer, LocalAddress, LocalStopped }

/// <summary>What a face's address says about itself before anything is requested: it names a video file, it names something that is not a video, or it says nothing (the site's answer decides).</summary>
public enum VideoGuess { Video, Unknown, NotVideo }

/// <summary>
/// The addresses video may be played from: http, and https (which the helper's gate fetches itself, with the platform's TLS and certificate checks, so the
/// video pack carries no TLS library; see Docs/VIDEO-PACK.md). No other scheme (file, ftp, rtsp, a playlist or a device) is ever handed to the engine,
/// and nor is an https address that the gate cannot carry (an IPv6 host, or port 80 written on https).
/// </summary>
public static class VideoAddress
{
    private static readonly FrozenSet<string> VideoExtensions = new[]
    {
        ".mp4", ".m4v", ".webm", ".mkv", ".avi", ".mov", ".ogv", ".mpg", ".mpeg", ".ts", ".flv", ".wmv",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an address on a face names a video file (by the file name's ending; the query is not looked at). A face's media address says no
    /// type, and a page on a face is not played by this engine, so only what names a video is offered to it. The parcel's own media carries a type.
    /// </summary>
    public static bool LooksLikeVideo(string? text) =>
        !string.IsNullOrWhiteSpace(text) && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && VideoExtensions.Contains(Path.GetExtension(uri.AbsolutePath));

    // endings that name a page, a picture or a document: such a face address is not asked about (as before this guess existed)
    private static readonly FrozenSet<string> NotVideoExtensions = new[]
    {
        ".htm", ".html", ".xhtml", ".php", ".asp", ".aspx", ".jsp", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".svg",
        ".pdf", ".txt", ".json", ".xml", ".css", ".js", ".swf",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What a face's address says before anything is requested. A face's media entry carries no type, so an address that names a video file is a
    /// video, one that names a page, picture or document is not, and any other (no ending, a stream or watch address, a playlist) is
    /// <see cref="VideoGuess.Unknown"/>: it is asked about like a video, and played only if the site's own answer says it is one.
    /// </summary>
    public static VideoGuess FaceGuess(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) return VideoGuess.NotVideo;
        string ending = Path.GetExtension(uri.AbsolutePath);
        if (VideoExtensions.Contains(ending)) return VideoGuess.Video;   // as before: a video ending is offered whatever the scheme, and refused with its message if it is not http or https
        // only an http or https address with a host can be left to the site's answer; any other scheme, and a page or picture ending, is not wanted
        bool web = (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0;
        return web && !NotVideoExtensions.Contains(ending) ? VideoGuess.Unknown : VideoGuess.NotVideo;
    }

    public static VideoAddressKind Check(string? text, out Uri uri)
    {
        uri = new Uri("http://invalid.invalid/");
        if (string.IsNullOrWhiteSpace(text))
            return VideoAddressKind.Empty;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var parsed))
            return VideoAddressKind.NotHttp;
        if (parsed.Host.Length == 0 || Helper.SiteGate.ForEngine(parsed) is null)
            return VideoAddressKind.NotHttp;
        uri = parsed;
        return VideoAddressKind.Ok;
    }
}
