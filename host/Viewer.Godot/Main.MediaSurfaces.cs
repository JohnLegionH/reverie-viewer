// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Viewer.Core.Media.Helper;
using Viewer.Core.Session;
using Viewer.Godot.Presentation;

namespace Viewer.Godot;

/// <summary>
/// Media surfaces: pictures a media helper draws, shown on the faces that carry the parcel's media texture and on faces with media.
/// This version has no engine, so there is no helper and no surface, and a frame costs one test of a field. A development build may
/// be given a helper to try the surfaces with: NV_MEDIA_TEST_HELPER names the program, which draws a test pattern and loads nothing.
/// </summary>
public partial class Main
{
    /// <summary>Everything the surfaces hold. It exists only while there is a helper.</summary>
    private sealed class MediaSurfaces(MediaHelperClient helper)
    {
        public readonly MediaHelperClient Helper = helper;
        public readonly Dictionary<string, (SharedFrame Frame, byte[] Pixels, Image Picture, ImageTexture Texture, bool Drawn)> Shown = new(StringComparer.Ordinal);
        public (ViewerSession? Session, Viewer.Core.Media.ParcelMediaInfo Parcel, int Faces, PrimLayer? Layer) Planned;
        public ulong PlannedAt;
        public PrimLayer? Layer;
        public Guid Texture;
    }

    private MediaSurfaces? _media;
    private bool _mediaHelperLooked;

    /// <summary>The side of the test pattern's surface, in pixels.</summary>
    private const int TestSurfaceSide = 256;

    private void LookForMediaHelper()
    {
        _mediaHelperLooked = true;
#if NV_AUTOMATION
        if (MediaHelperClient.ForProgram(System.Environment.GetEnvironmentVariable("NV_MEDIA_TEST_HELPER"), Log) is { } helper)
            _media = new MediaSurfaces(helper);
#endif
    }

    /// <summary>Every frame.</summary>
    private void UpdateMediaSurfaces(ViewerSession? session)
    {
        if (!_mediaHelperLooked)
            LookForMediaHelper();
        if (_media is not { } media)
            return;
        var helper = media.Helper;
        helper.Poll();
        var layer = session is null ? null : _presenter?.Prims;
        var now = (session, session?.ParcelMedia ?? Viewer.Core.Media.ParcelMediaInfo.None, session?.ObjectMediaRevision ?? 0, layer);
        bool lost = media.Shown.Count > 0 && helper.Keys.Count < media.Shown.Count;
        // once a second besides: an object with media may have gone, or arrived after the region's answer for it
        if (lost || now != media.Planned || Time.GetTicksMsec() - media.PlannedAt >= 1000)
        {
            (media.Planned, media.PlannedAt) = (now, Time.GetTicksMsec());
            PlanMediaSurfaces(media, session, layer);
        }
        foreach (var key in media.Shown.Keys.ToArray())
        {
            var surface = media.Shown[key];
            if (!surface.Frame.TryRead(surface.Pixels))
                continue;
            surface.Picture.SetData(TestSurfaceSide, TestSurfaceSide, false, Image.Format.Rgba8, surface.Pixels);
            surface.Texture.Update(surface.Picture);
            if (!surface.Drawn)
            {
                media.Shown[key] = surface with { Drawn = true };
                Log.Info("media.surface.first-picture", Viewer.Core.Diagnostics.CoreLog.F("surface", key), Viewer.Core.Diagnostics.CoreLog.F("frame", surface.Frame.FrameNumber));
                layer?.LiveTexturesChanged();
            }
        }
    }

    private static void PlanMediaSurfaces(MediaSurfaces media, ViewerSession? session, PrimLayer? layer)
    {
        var helper = media.Helper;
        var parcel = session?.ParcelMedia ?? Viewer.Core.Media.ParcelMediaInfo.None;
        var wanted = session is null ? [] : MediaSurfacePlan.Wanted(parcel, session.ObjectsWithMedia(), id => session.World.ObjectByFullId(id) is not null);
        bool changed = helper.Show(wanted, TestSurfaceSide);
        var gone = new List<(Image Picture, ImageTexture Texture)>();
        foreach (var key in media.Shown.Keys.ToArray())
        {
            if (helper.Keys.Contains(key) && ReferenceEquals(helper.Open(key, TestSurfaceSide, TestSurfaceSide), media.Shown[key].Frame))
                continue;
            gone.Add((media.Shown[key].Picture, media.Shown[key].Texture));
            media.Shown.Remove(key);
            changed = true;
        }
        foreach (var key in helper.Keys.ToArray())
        {
            if (media.Shown.ContainsKey(key) || helper.Open(key, TestSurfaceSide, TestSurfaceSide) is not { } frame)
                continue;
            var picture = Image.CreateEmpty(TestSurfaceSide, TestSurfaceSide, false, Image.Format.Rgba8);
            media.Shown[key] = (frame, new byte[TestSurfaceSide * TestSurfaceSide * 4], picture, ImageTexture.CreateFromImage(picture), false);
            changed = true;
        }
        // presenting every textured object again is costly: only when what a face may show is different
        if (layer is not null && (changed || media.Layer != layer || media.Texture != parcel.TextureId))
        {
            (media.Layer, media.Texture) = (layer, parcel.TextureId);
            var shown = media.Shown;
            var texture = parcel.TextureId;
            layer.LiveTexture = shown.Count == 0 ? null : (thing, face, faceTexture) =>
                shown.TryGetValue(MediaSurfacePlan.FaceKey(thing, face), out var own) && own.Drawn ? own.Texture
                : faceTexture == texture && shown.TryGetValue(MediaSurfacePlan.ParcelKey, out var shared) && shared.Drawn ? shared.Texture
                : null;
            layer.LiveTexturesChanged();
        }
        foreach (var (picture, old) in gone)
        {
            old.Dispose();
            picture.Dispose();
        }
    }

    private void EndMediaSurfaces()
    {
        if (_media is { } media)
            foreach (var surface in media.Shown.Values)
            {
                surface.Texture.Dispose();
                surface.Picture.Dispose();
            }
        _media?.Helper.Dispose();
        _media = null;
    }
}
