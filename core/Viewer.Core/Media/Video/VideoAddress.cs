// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Media.Video;

/// <summary>Why a media address is not played, or <see cref="Ok"/>.</summary>
public enum VideoAddressKind { Ok, Empty, Https, NotHttp }

/// <summary>
/// The addresses video may be played from. Only plain http is: an https address needs a TLS library that the video pack does not carry
/// (see Docs/VIDEO-PACK.md), so it is refused with a plain message and never fetched, and no other scheme (file, ftp, rtsp, a
/// playlist or a device) is ever handed to the engine.
/// </summary>
public static class VideoAddress
{
    public static VideoAddressKind Check(string? text, out Uri uri)
    {
        uri = new Uri("http://invalid.invalid/");
        if (string.IsNullOrWhiteSpace(text))
            return VideoAddressKind.Empty;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var parsed))
            return VideoAddressKind.NotHttp;
        if (parsed.Scheme == Uri.UriSchemeHttps)
            return VideoAddressKind.Https;
        if (parsed.Scheme != Uri.UriSchemeHttp || parsed.Host.Length == 0)
            return VideoAddressKind.NotHttp;
        uri = parsed;
        return VideoAddressKind.Ok;
    }
}
