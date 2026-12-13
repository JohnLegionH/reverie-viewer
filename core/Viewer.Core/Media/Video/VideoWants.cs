// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media.Helper;

namespace Viewer.Core.Media.Video;

/// <summary>
/// Which of the planned surfaces want a video, and from what address: the parcel's media address on the parcel's surface (its type says video, or its
/// ending does), a face's address on its own. A face address that names a page or picture is not wanted; one that names a video file is played as
/// before; one that says nothing is wanted and marked <see cref="VideoWant.Judge"/>, so the helper plays it only if the site's answer says video.
/// </summary>
public static class VideoWants
{
    public static List<VideoWant> For(ParcelMediaInfo parcel, IEnumerable<(Guid ObjectId, IReadOnlyList<FaceMediaEntry> Faces)> objects, IReadOnlyList<string> keys)
    {
        var wants = new List<VideoWant>();
        foreach (var key in keys)
        {
            if (key == MediaSurfacePlan.ParcelKey)
            {
                if (parcel.Type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) || VideoAddress.LooksLikeVideo(parcel.Url))
                    wants.Add(new VideoWant(key, parcel.Url, parcel.Loop));
                continue;
            }
            foreach (var (id, faces) in objects)
                foreach (var entry in faces)
                    if (MediaSurfacePlan.FaceKey(id, entry.Face) == key)
                    {
                        string address = entry.CurrentUrl.Length > 0 ? entry.CurrentUrl : entry.HomeUrl;
                        var guess = VideoAddress.FaceGuess(address);
                        if (guess != VideoGuess.NotVideo)
                            wants.Add(new VideoWant(key, address, entry.AutoLoop, Judge: guess == VideoGuess.Unknown));
                    }
        }
        return wants;
    }
}
