// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Media;

/// <summary>Who a media face lets act, as the official viewer's media entry holds it: three bits (llmediaentry.h PERM_OWNER, PERM_GROUP,
/// PERM_ANYONE). Used for both "who may interact" and "who may control".</summary>
public static class MediaPerm
{
    public const int None = 0, Owner = 1, Group = 2, Anyone = 4, All = Owner | Group | Anyone;
}

/// <summary>The controls bar a face shows: standard or mini (llmediaentry.h MediaControls).</summary>
public static class MediaControlsKind
{
    public const int Standard = 0, Mini = 1;
}

/// <summary>What the media settings window changes. A null field is left as the face has it (the official window leaves a field it shows
/// as mixed out of what it sends: llpanelmediasettingsgeneral.cpp getValues, "include_tentative" false).</summary>
public sealed record MediaPatch(string? HomeUrl = null, bool? AutoPlay = null, bool? AutoLoop = null, bool? AutoScale = null, bool? AutoZoom = null,
    bool? FirstClickInteract = null, int? Width = null, int? Height = null, int? Controls = null, int? InteractPermissions = null,
    int? ControlPermissions = null, bool? WhitelistEnabled = null, IReadOnlyList<string>? Whitelist = null);

/// <summary>Why a site was not added to the allowed list, or <see cref="Ok"/>.</summary>
public enum SiteAdd { Ok, Empty, Same, TooMany, TooBig }

/// <summary>What the Build window's Media row shows for the selected faces.</summary>
public enum MediaRowKind { None, One, Mixed }

/// <summary>The selected faces' media, summed up as the official viewer's Texture panel sums it (llpanelface.cpp refreshMedia): all
/// without media is "None", all with the same entry shows it, otherwise "Multiple Media".</summary>
public sealed record MediaRowState(MediaRowKind Kind, FaceMediaEntry? Entry, bool AnyHasMedia, bool AllHaveMedia);

/// <summary>The rules of setting media on faces. No engine, no network: the Build window and the sender both build on it.</summary>
public static class PrimMediaEdit
{
    /// <summary>The longest media address the region keeps, in bytes (llmediaentry.h MAX_URL_LENGTH; llmediaentry.cpp
    /// setStringFieldWithLimit compares the std::string length, which is bytes).</summary>
    public const int MaxUrlLength = 1024;

    /// <summary>The faces an object can have (the texture entry holds 32).</summary>
    public const int MaxFaces = 32;

    /// <summary>The largest media size in pixels, the most allowed sites and the most bytes they hold in all (llmediaentry.h MAX_WIDTH_PIXELS,
    /// MAX_HEIGHT_PIXELS, MAX_WHITELIST_COUNT, MAX_WHITELIST_SIZE). The size counts each entry's bytes plus one (llmediaentry.cpp
    /// setWhiteList, "Include one for \0").</summary>
    public const int MaxPixels = 2048, MaxSites = 64, MaxSiteChars = 1024;

    /// <summary>Bytes of a text as the region counts it (UTF-8).</summary>
    public static int Bytes(string s) => System.Text.Encoding.UTF8.GetByteCount(s);

    /// <summary>Whether an address is short enough for the region (bytes, not characters).</summary>
    public static bool UrlFits(string url) => Bytes(url) <= MaxUrlLength;

    /// <summary>The allowed sites' size as the region counts it: each entry's bytes plus one.</summary>
    public static int SitesSize(IEnumerable<string> sites) => sites.Sum(s => Bytes(s) + 1);

    /// <summary>Whether the list is within the region's count and size limits.</summary>
    public static bool SitesFit(IReadOnlyCollection<string> sites) => sites.Count <= MaxSites && SitesSize(sites) <= MaxSiteChars;

    /// <summary>Whether a site can be added to the list now: not empty, not already there, the count and the size (as counted above) stay within the limits.</summary>
    public static SiteAdd CheckSite(IReadOnlyCollection<string> have, string site)
    {
        site = site.Trim();
        if (site.Length == 0)
            return SiteAdd.Empty;
        if (have.Contains(site))
            return SiteAdd.Same;
        if (have.Count + 1 > MaxSites)
            return SiteAdd.TooMany;
        return SitesSize(have) + Bytes(site) + 1 > MaxSiteChars ? SiteAdd.TooBig : SiteAdd.Ok;
    }

    /// <summary>A new face's media before anything is chosen: the official entry's own defaults (llmediaentry.cpp, the default constructor:
    /// standard controls, no auto options, size 0, whitelist off, everyone may interact and control).</summary>
    public static FaceMediaEntry Default(int face) => new(face, "", "", ControlPermissions: MediaPerm.All, InteractPermissions: MediaPerm.All, Whitelist: []);

    /// <summary>Whether the controls are enabled: the region has the ObjectMedia capability, the first selected object is one the agent may
    /// modify, and every selected object is (llpanelface.cpp refreshMedia, the early return and the loop that clears "editable").</summary>
    public static bool Editable(bool regionHasCapability, bool firstCanModify, bool allCanModify) => regionHasCapability && firstCanModify && allCanModify;

    /// <summary>Remove is enabled when the faces all have media, or only some do (refreshMedia: mDelMedia), and the selection is editable.</summary>
    public static bool CanRemove(bool editable, MediaRowState state) => editable && state.AnyHasMedia;

    /// <summary>The row for the selected faces, from each face's entry (null for a face without media).</summary>
    public static MediaRowState Summarize(IReadOnlyList<FaceMediaEntry?> selected)
    {
        if (selected.Count == 0)
            return new(MediaRowKind.None, null, false, false);
        bool any = selected.Any(e => e is not null), all = selected.All(e => e is not null);
        var first = selected[0];
        bool same = selected.All(e => Same(e, first));
        if (!any)
            return new(MediaRowKind.None, null, false, false);
        return same ? new(MediaRowKind.One, first, true, all) : new(MediaRowKind.Mixed, null, true, all);
    }

    /// <summary>Two entries hold the same settings (the face number does not count).</summary>
    public static bool Same(FaceMediaEntry? a, FaceMediaEntry? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        return a with { Face = 0 } is var x && b with { Face = 0 } is var y
            && x.CurrentUrl == y.CurrentUrl && x.HomeUrl == y.HomeUrl && x.AutoPlay == y.AutoPlay && x.AutoLoop == y.AutoLoop && x.AutoScale == y.AutoScale
            && x.AutoZoom == y.AutoZoom && x.FirstClickInteract == y.FirstClickInteract && x.Width == y.Width && x.Height == y.Height && x.Controls == y.Controls
            && x.ControlPermissions == y.ControlPermissions && x.InteractPermissions == y.InteractPermissions && x.WhitelistEnabled == y.WhitelistEnabled
            && (x.Whitelist ?? []).SequenceEqual(y.Whitelist ?? []);
    }

    /// <summary>Puts the patch on the chosen faces and returns the object's whole list (one slot per face, null where a face has no media),
    /// as the official viewer sends the entire object's media each time (llmediadataclient.cpp RequestUpdate::getPayload).
    /// A face without media takes the patch only when it names a home address (llselectmgr.cpp selectionSetMedia: "If it does not have
    /// media, AND we are NOT setting the HOME URL, then do NOT add media to this face"); a face with media takes it as a merge. The faces
    /// that changed are returned in <paramref name="changed"/>.</summary>
    public static FaceMediaEntry?[] Apply(IReadOnlyList<FaceMediaEntry> existing, int faceCount, IEnumerable<int> faces, MediaPatch patch, out List<int> changed)
    {
        faceCount = Math.Clamp(faceCount, 0, MaxFaces);
        var slots = new FaceMediaEntry?[faceCount];
        foreach (var e in existing)
            if (e.Face >= 0 && e.Face < faceCount)
                slots[e.Face] = e;
        changed = [];
        foreach (int f in faces.Distinct())
        {
            if (f < 0 || f >= faceCount)
                continue;
            var had = slots[f];
            if (had is null && string.IsNullOrWhiteSpace(patch.HomeUrl))
                continue;
            var now = Merge(had ?? Default(f), patch) with { Face = f };
            if (had is not null && Same(had, now))
                continue;
            slots[f] = now;
            changed.Add(f);
        }
        return slots;
    }

    /// <summary>Takes media off the chosen faces and returns the object's whole list. The official viewer clears the media flag of each
    /// selected face and sends the rest as it is (selectionSetMedia with no media flag).</summary>
    public static FaceMediaEntry?[] Remove(IReadOnlyList<FaceMediaEntry> existing, int faceCount, IEnumerable<int> faces, out List<int> changed)
    {
        faceCount = Math.Clamp(faceCount, 0, MaxFaces);
        var slots = new FaceMediaEntry?[faceCount];
        foreach (var e in existing)
            if (e.Face >= 0 && e.Face < faceCount)
                slots[e.Face] = e;
        changed = [];
        foreach (int f in faces.Distinct())
            if (f >= 0 && f < faceCount && slots[f] is not null)
            {
                slots[f] = null;
                changed.Add(f);
            }
        return slots;
    }

    private static FaceMediaEntry Merge(FaceMediaEntry e, MediaPatch p) => e with
    {
        HomeUrl = p.HomeUrl ?? e.HomeUrl,
        AutoPlay = p.AutoPlay ?? e.AutoPlay,
        AutoLoop = p.AutoLoop ?? e.AutoLoop,
        AutoScale = p.AutoScale ?? e.AutoScale,
        AutoZoom = p.AutoZoom ?? e.AutoZoom,
        FirstClickInteract = p.FirstClickInteract ?? e.FirstClickInteract,
        Width = Math.Clamp(p.Width ?? e.Width, 0, MaxPixels),
        Height = Math.Clamp(p.Height ?? e.Height, 0, MaxPixels),
        Controls = Math.Clamp(p.Controls ?? e.Controls, MediaControlsKind.Standard, MediaControlsKind.Mini),
        InteractPermissions = (p.InteractPermissions ?? e.InteractPermissions) & MediaPerm.All,
        ControlPermissions = (p.ControlPermissions ?? e.ControlPermissions) & MediaPerm.All,
        WhitelistEnabled = p.WhitelistEnabled ?? e.WhitelistEnabled,
        Whitelist = p.Whitelist ?? e.Whitelist ?? [],
    };
}
