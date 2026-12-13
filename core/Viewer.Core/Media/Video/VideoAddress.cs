// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Media.Video;

/// <summary>
/// Why a media address is not played, or <see cref="Ok"/>. <see cref="Certificate"/> and <see cref="Downgrade"/> are never given by
/// <see cref="VideoAddress.Check"/>: the gate that fetches an https address says them after the fact (the site's certificate failed the platform's checks;
/// an https answer pointed down to plain http on the same site).
/// </summary>
public enum VideoAddressKind { Ok, Empty, NotHttp, Certificate, Downgrade }

/// <summary>
/// The addresses video may be played from: http, and https (which the helper's gate fetches itself, with the platform's TLS and certificate checks, so the
/// video pack carries no TLS library; see Docs/VIDEO-PACK.md). No other scheme (file, ftp, rtsp, a playlist or a device) is ever handed to the engine,
/// and nor is an https address that the gate cannot carry (an IPv6 host, or port 80 written on https).
/// </summary>
public static class VideoAddress
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".webm", ".mkv", ".avi", ".mov", ".ogv", ".mpg", ".mpeg", ".ts", ".flv", ".wmv",
    };

    /// <summary>
    /// Whether an address on a face names a video file (by the file name's ending; the query is not looked at). A face's media address says no
    /// type, and a page on a face is not played by this engine, so only what names a video is offered to it. The parcel's own media carries a type.
    /// </summary>
    public static bool LooksLikeVideo(string? text) =>
        !string.IsNullOrWhiteSpace(text) && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && VideoExtensions.Contains(Path.GetExtension(uri.AbsolutePath));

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
