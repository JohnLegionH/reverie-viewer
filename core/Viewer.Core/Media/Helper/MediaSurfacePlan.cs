// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;

namespace Viewer.Core.Media.Helper;

/// <summary>Which surfaces show media: the parcel's media texture, and faces of objects that carry media.</summary>
public static class MediaSurfacePlan
{
    public const int MaxFaces = 4;
    public const string ParcelKey = "parcel";

    public static string FaceKey(Guid objectId, int face) => $"face:{objectId:N}:{face}";

    public static IReadOnlyList<string> Wanted(ParcelMediaInfo parcel, IEnumerable<(Guid ObjectId, IReadOnlyList<FaceMediaEntry> Faces)> objects,
        Func<Guid, bool>? present = null)
    {
        var wanted = new List<string>();
        // the official viewer keys the parcel's player on its media texture, and never plays "none/none"
        if (parcel.Url.Length > 0 && parcel.TextureId != Guid.Empty && parcel.Type != "none/none") wanted.Add(ParcelKey);
        int faces = 0;
        foreach (var (id, entries) in objects)
            foreach (var entry in entries)
            {
                if (present is not null && !present(id)) break;   // media of an object that is no longer here
                if (faces == MaxFaces) return wanted;
                wanted.Add(FaceKey(id, entry.Face));
                faces++;
            }
        return wanted;
    }
}
