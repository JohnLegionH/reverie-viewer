// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Diagnostics;

namespace Viewer.Core.Media;

/// <summary>
/// The viewer log's lines about the media an object states. A media version has the form <c>x-mv:&lt;number&gt;/&lt;agent id&gt;</c>, the id being
/// that of the avatar who last changed the media: only the number is logged, never the avatar's id. A fetch that fails is retried; it writes one
/// line, for its last attempt, and a fetch that succeeds writes one.
/// </summary>
internal static class MediaLogLines
{
    private const string VersionPrefix = "x-mv:";

    /// <summary>The number of a media version, without the id of the avatar who last changed the media; "unknown" for any other form.</summary>
    public static string VersionNumber(string version)
    {
        if (!version.StartsWith(VersionPrefix, StringComparison.Ordinal))
            return "unknown";
        var rest = version.AsSpan(VersionPrefix.Length);
        int slash = rest.IndexOf('/');
        var number = slash < 0 ? rest : rest[..slash];
        foreach (char c in number)
            if (c is < '0' or > '9')
                return "unknown";
        return number.Length == 0 ? "unknown" : number.ToString();
    }

    /// <summary>An object's update stated media (written once for each version the object states).</summary>
    public static void ObjectUpdate(CoreLog log, Guid objectId, string version, ulong faces) =>
        log.Info("media.object-update", CoreLog.F("object", objectId), CoreLog.F("version", VersionNumber(version)), CoreLog.F("faces", faces));

    /// <summary>The region's answer to an object's media request. A success is written; a failed one only when it is the last attempt.</summary>
    public static void FetchAnswer(CoreLog log, Guid objectId, bool ok, string version, int faces, int withMedia, bool lastAttempt)
    {
        if (!ok && !lastAttempt)
            return;
        log.Info("media.fetch-answer", CoreLog.F("object", objectId), CoreLog.F("ok", ok), CoreLog.F("version", VersionNumber(version)), CoreLog.F("faces", faces),
            CoreLog.F("with-media", withMedia));
    }

    /// <summary>The region offers no way to ask for an object's media; written for the last attempt only.</summary>
    public static void NoCapability(CoreLog log, Guid objectId, bool lastAttempt)
    {
        if (lastAttempt)
            log.Info("media.fetch-no-capability", CoreLog.F("object", objectId));
    }
}
