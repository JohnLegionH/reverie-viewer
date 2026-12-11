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
    private MediaHelperClient? _mediaHelper;
    private bool _mediaHelperLooked;
    private readonly Dictionary<string, (SharedFrame Frame, byte[] Pixels, Image Picture, ImageTexture Texture, bool Drawn)> _mediaSurfaces = new(StringComparer.Ordinal);
    private (ViewerSession? Session, Viewer.Core.Media.ParcelMediaInfo Parcel, int Faces, PrimLayer? Layer) _mediaPlanned;

    /// <summary>The side of the test pattern's surface, in pixels.</summary>
    private const int TestSurfaceSide = 256;

    private void LookForMediaHelper()
    {
        _mediaHelperLooked = true;
#if NV_AUTOMATION
        _mediaHelper = MediaHelperClient.ForProgram(System.Environment.GetEnvironmentVariable("NV_MEDIA_TEST_HELPER"), Log);
#endif
    }

    /// <summary>Every frame.</summary>
    private void UpdateMediaSurfaces(ViewerSession? session)
    {
        if (!_mediaHelperLooked)
            LookForMediaHelper();
        if (_mediaHelper is not { } helper)
            return;
        helper.Poll();
        var layer = session is null ? null : _presenter?.Prims;
        var now = (session, session?.ParcelMedia ?? Viewer.Core.Media.ParcelMediaInfo.None, session?.ObjectMediaRevision ?? 0, layer);
        bool lost = _mediaSurfaces.Count > 0 && helper.Keys.Count < _mediaSurfaces.Count;
        if (lost || now != _mediaPlanned)
        {
            _mediaPlanned = now;
            PlanMediaSurfaces(helper, session, layer);
        }
        foreach (var key in _mediaSurfaces.Keys.ToArray())
        {
            var surface = _mediaSurfaces[key];
            if (!surface.Frame.TryRead(surface.Pixels))
                continue;
            surface.Picture.SetData(TestSurfaceSide, TestSurfaceSide, false, Image.Format.Rgba8, surface.Pixels);
            surface.Texture.Update(surface.Picture);
            if (!surface.Drawn)
            {
                _mediaSurfaces[key] = surface with { Drawn = true };
                Log.Info("media.surface.first-picture", Viewer.Core.Diagnostics.CoreLog.F("surface", key), Viewer.Core.Diagnostics.CoreLog.F("frame", surface.Frame.FrameNumber));
                layer?.LiveTexturesChanged();
            }
        }
    }

    private void PlanMediaSurfaces(MediaHelperClient helper, ViewerSession? session, PrimLayer? layer)
    {
        var parcel = session?.ParcelMedia ?? Viewer.Core.Media.ParcelMediaInfo.None;
        var wanted = session is null ? [] : MediaSurfacePlan.Wanted(parcel, session.ObjectsWithMedia());
        foreach (var key in _mediaSurfaces.Keys.ToArray())
            if (!wanted.Contains(key) || !helper.Keys.Contains(key))
            {
                helper.Close(key);
                _mediaSurfaces.Remove(key);
            }
        foreach (var key in wanted)
        {
            if (_mediaSurfaces.ContainsKey(key) || helper.Open(key, TestSurfaceSide, TestSurfaceSide) is not { } frame)
                continue;
            var picture = Image.CreateEmpty(TestSurfaceSide, TestSurfaceSide, false, Image.Format.Rgba8);
            _mediaSurfaces[key] = (frame, new byte[TestSurfaceSide * TestSurfaceSide * 4], picture, ImageTexture.CreateFromImage(picture), false);
        }
        if (layer is null)
            return;
        var texture = parcel.TextureId;
        layer.LiveTexture = _mediaSurfaces.Count == 0 ? null : (thing, face, faceTexture) =>
            _mediaSurfaces.TryGetValue(MediaSurfacePlan.FaceKey(thing, face), out var own) && own.Drawn ? own.Texture
            : faceTexture == texture && _mediaSurfaces.TryGetValue(MediaSurfacePlan.ParcelKey, out var shared) && shared.Drawn ? shared.Texture
            : null;
        layer.LiveTexturesChanged();
    }

    private void EndMediaSurfaces()
    {
        _mediaSurfaces.Clear();
        _mediaHelper?.Dispose();
        _mediaHelper = null;
    }
}
