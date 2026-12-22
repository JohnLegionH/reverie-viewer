// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Packs;
using Viewer.Core.Media.Video;
using Viewer.Core.Session;
using Viewer.Godot.Presentation;
using Viewer.Shell.Sound;

namespace Viewer.Godot;

/// <summary>
/// Media surfaces: pictures a media helper draws, shown on the faces that carry the parcel's media texture and on faces with media.
/// With no helper there is no surface, and a frame costs one test of a field. A development build may be given a helper to try the
/// surfaces with: NV_MEDIA_TEST_HELPER names the program, and without it a development build uses the packaged helper once a pack is installed. With no video pack a development build draws a test pattern and loads nothing; a shipping build draws nothing. With a video pack
/// (an installed one, or one named by NV_VIDEO_PACK) it plays the video the parcel or the face names: nothing is opened until the person
/// has allowed the video's site (see <see cref="VideoPlayback"/>), only plain http addresses are played, and the sound goes to the
/// speakers through <c>Main.MediaVideo.cs</c>.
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
        /// <summary>The (surface, site, address played) a stopped surface was already replayed with after the person allowed the site.</summary>
        public readonly HashSet<(string Key, string Site, string Address)> SentSites = [];
        /// <summary>Surfaces that are to start again at once because the person allowed the site that stopped them (their SentSites stay).</summary>
        public readonly HashSet<string> Replaying = new(StringComparer.Ordinal);
        /// <summary>Which faces play: the ones the person started, and auto-played ones (see <see cref="FaceStarts"/>).</summary>
        public readonly FaceStarts Starts = new();
        /// <summary>The faces planned now (playing, or waiting for their site's answer): what a click on a face stops, and what the cap counts.</summary>
        public HashSet<string> PlannedFaces = new(StringComparer.Ordinal);
        public PrimLayer? Layer;
        public Guid Texture;
        /// <summary>Set when a video pack is there: what may play, and what plays on each surface now. Null: the test pattern.</summary>
        public VideoPlayback? Video;
        public readonly Dictionary<string, (Uri Address, bool Loop)> Playing = new(StringComparer.Ordinal);
        public IReadOnlyDictionary<string, (Uri Address, bool Loop)> Allowed = new Dictionary<string, (Uri, bool)>();
        /// <summary>The parcel or a face names a video (allowed or not): the media control shows.</summary>
        public bool HasMedia;
    }

    private MediaSurfaces? _media;
    private bool _mediaHelperLooked;

    /// <summary>The side of the test pattern's surface, in pixels.</summary>
    private const int TestSurfaceSide = 256;

    /// <summary>The side of a surface a video plays on, in pixels (the helper's largest is 1024).</summary>
    private const int VideoSurfaceSide = 512;

    // the helper's own folder on Windows
    private static string MediaHelperFolder() => System.IO.Path.Combine(OS.GetUserDataDir(), "media-helper");

    private void LookForMediaHelper()
    {
        _mediaHelperLooked = true;
#if NV_AUTOMATION
        // started plainly, with no test helper named: the helper in the export is used as a shipping build uses it
        string? named = System.Environment.GetEnvironmentVariable("NV_MEDIA_TEST_HELPER");
        if (!string.IsNullOrEmpty(named))
        {
            // that helper or none: falling back to the packaged one would let a test pass on the wrong program
            if (MediaHelperClient.ForProgram(named, Log) is { } helper)
                _media = new MediaSurfaces(helper);
            else
                Log.Info("media.helper.test-unusable");
        }
        else if (VideoPackFolder() is not null
            && ShippedMediaHelper.Find(OperatingSystem.IsWindows(), AppContext.BaseDirectory, System.IO.Path.GetDirectoryName(System.Environment.ProcessPath)) is { } packaged
            && MediaHelperClient.ForProgram(packaged, Log) is { } plain)
            _media = new MediaSurfaces(plain);
#else
        // A package carries the helper program, but with no video pack nothing of it is used: no client, no process, no engine.
        if (VideoPackFolder() is not null
            && ShippedMediaHelper.Find(OperatingSystem.IsWindows(), AppContext.BaseDirectory, System.IO.Path.GetDirectoryName(System.Environment.ProcessPath)) is { } program
            && MediaHelperClient.ForProgram(program, Log) is { } shipped)
            _media = new MediaSurfaces(shipped);
#endif
        if (_media is { } found)
            found.Helper.Folder = MediaHelperFolder();
    }

    /// <summary>The folder of the video pack to play with, or null: none is installed (a development build looks at the pack store, or at NV_VIDEO_PACK).</summary>
    private string? VideoPackFolder()
    {
#if NV_AUTOMATION
        string? named = System.Environment.GetEnvironmentVariable("NV_VIDEO_PACK");
        if (!string.IsNullOrEmpty(named) && System.IO.Path.IsPathFullyQualified(named) && System.IO.Directory.Exists(named))
            return named;
        return _packStore?.Find("video")?.Folder;
#else
        // only a build whose built-in list names a pack has a store at all; with none, this stays null and nothing of the video path runs
        return _packStore is { } store && store.State("video", _packManifest) == PackState.Ready ? store.Find("video")?.Folder : null;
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
        if (media.Video is not null)
            UpdateMediaVideo(media, session is not null);
        foreach (var key in media.Shown.Keys.ToArray())
        {
            var surface = media.Shown[key];
            if (!surface.Frame.TryRead(surface.Pixels))
                continue;
            surface.Picture.SetData(surface.Frame.Width, surface.Frame.Height, false, Image.Format.Rgba8, surface.Pixels);
            surface.Texture.Update(surface.Picture);
            if (!surface.Drawn)
            {
                media.Shown[key] = surface with { Drawn = true };
                Log.Info("media.surface.first-picture", Viewer.Core.Diagnostics.CoreLog.F("surface", key), Viewer.Core.Diagnostics.CoreLog.F("frame", surface.Frame.FrameNumber));
                layer?.LiveTexturesChanged();
            }
        }
    }

    /// <summary>Makes the video decision's holder the first time a video pack is there (it may be installed while the viewer runs).</summary>
    private void EnsureVideo(MediaSurfaces media)
    {
        if (media.Video is not null || VideoPackFolder() is not { } pack || !media.Helper.UsePack(pack))
            return;
        var settings = UserSettings(null);
        var sites = new MediaSiteSettings(settings.GetText, (key, text) => settings.SetText(key, text));
        media.Video = new VideoPlayback(new MediaConsent(sites, new VideoAsker(this)));
        media.Video.Refused += (key, why, address) =>
        {
            Log.Info("media.video.refused", Viewer.Core.Diagnostics.CoreLog.F("surface", key), Viewer.Core.Diagnostics.CoreLog.F("why", why.ToString()));
            if (_mediaRefusals.Count < 3)   // one box at a time, a few waiting: an object that keeps changing its address cannot queue a stream of them
                _mediaRefusals.Enqueue((why, address));
        };
        media.Helper.Sound += (key, data) => _mediaMixer.Push(key, data.Span);
        // the system would not start the helper with reduced rights (the log says why): the person is told that video cannot play
        media.Helper.StartRefused += () => _mediaNotes.Enqueue(("media.note.refused", 0));
        // and when helpers have died so often that no more are started
        media.Helper.GivenUp += () => _mediaNotes.Enqueue(("media.note.noplayer", 0));
        media.Helper.LeftOwnNetwork += key => media.Video?.LeftOwnNetwork(key);
        // the helper stopped a video because it leads to another site (a redirect, a playlist or manifest entry): the person is asked about that
        // site as about any other, and nothing was requested from it; the surface plays again when it is allowed
        media.Helper.NeedSite += (key, address) =>
        {
            Log.Info("media.video.needsite", Viewer.Core.Diagnostics.CoreLog.F("surface", key), Viewer.Core.Diagnostics.CoreLog.F("site", address.Host));
            media.Video?.NeedSite(key, address);
            // a site the person allowed before: the video is sent again at once, now with that site allowed (a site not answered yet closes the surface instead)
            // (once only: a site the helper was told and stopped at again is not sent again, or the video would restart for ever)
            string host = address.Host.ToLowerInvariant();
            if (media.Video?.ExtraSites(key).Contains(host) == true && media.Playing.TryGetValue(key, out var played) && media.SentSites.Add((key, host, played.Address.AbsoluteUri)))
            {
                media.Playing.Remove(key);
                media.Replaying.Add(key);
            }
            media.PlannedAt = 0;
        };
        // the helper's gate refused to go on with an address (the site's certificate failed the platform's checks, or an https address pointed down to
        // plain http on the same site): the person is told in plain words, nothing was loaded, and that video stays stopped
        media.Helper.Refused += (key, why, address) =>
        {
            Log.Info("media.video.gate-refused", Viewer.Core.Diagnostics.CoreLog.F("surface", key), Viewer.Core.Diagnostics.CoreLog.F("why", why.ToString()), Viewer.Core.Diagnostics.CoreLog.F("site", address.Host));
            media.Video?.GateRefused(key, why, address.AbsoluteUri);
            media.PlannedAt = 0;
        };
        Log.Info("media.video.ready");
    }

    private void PlanMediaSurfaces(MediaSurfaces media, ViewerSession? session, PrimLayer? layer)
    {
        var helper = media.Helper;
        EnsureVideo(media);
        // the person's switch for addresses on their own network: the helper reads it for every request, so it follows a change at once
        MediaLocalNetworkSwitch.Apply(helper, UserSettings(null));
        var parcel = session?.ParcelMedia ?? Viewer.Core.Media.ParcelMediaInfo.None;
        var objects = session is null ? [] : session.ObjectsWithMedia();
        IReadOnlyList<string> wanted;
        if (media.Video is null)
        {
            // with no video pack, a development build draws the helper's test pattern on every face; a shipping build draws nothing
#if NV_AUTOMATION
            wanted = session is null ? [] : MediaSurfacePlan.Wanted(parcel, objects, id => session.World.ObjectByFullId(id) is not null);
#else
            wanted = [];
#endif
        }
        else
        {
            // a face waits for the person's click; with auto-play on, a face whose own flag is set starts by itself
            bool autoPlay = UserSettings(null).Get(AudioLevels.MediaAutoPlay);
            var playingBefore = media.PlannedFaces;
            bool autoPlayChanged = autoPlay != media.Starts.AutoPlay;
            media.Starts.AutoPlay = autoPlay;
            media.Starts.Forget(objects.SelectMany(o => o.Faces.Select(f => MediaSurfacePlan.FaceKey(o.ObjectId, f.Face))).ToHashSet(StringComparer.Ordinal));
            wanted = session is null ? [] : MediaSurfacePlan.Wanted(parcel, objects, id => session.World.ObjectByFullId(id) is not null, media.Starts);
            media.PlannedFaces = wanted.Where(k => k != MediaSurfacePlan.ParcelKey).ToHashSet(StringComparer.Ordinal);
            if (autoPlayChanged)
            {
                // unticking stops the faces auto-play started and leaves the ones the person clicked: the moment and the counts are logged
                var (autoPlayed, clicked) = FaceStarts.AutoPlayChange(playingBefore, media.PlannedFaces, media.Starts);
                Log.Info("media.autoplay.changed", Viewer.Core.Diagnostics.CoreLog.F("on", autoPlay), Viewer.Core.Diagnostics.CoreLog.F("auto_played_before", autoPlayed),
                    Viewer.Core.Diagnostics.CoreLog.F("clicked_on_after", clicked), Viewer.Core.Diagnostics.CoreLog.F("playing_after", media.PlannedFaces.Count));
            }
        }
        int side = TestSurfaceSide;
        if (media.Video is { } video)
        {
            side = VideoSurfaceSide;
            video.On = UserSettings(null).Get(AudioLevels.MediaOn);
            MediaLocalNetworkSwitch.Apply(video, UserSettings(null));
            var wants = VideoWants.For(parcel, objects, wanted);
            media.HasMedia = wants.Count > 0;
            // nothing is opened for a video before its site is allowed: only what is allowed gets a surface (and so a helper)
            media.Allowed = video.Decide(wants, () => media.PlannedAt = 0);
            wanted = wanted.Where(media.Allowed.ContainsKey).ToList();
        }
        bool changed = helper.Show(wanted, side);
        var gone = new List<(Image Picture, ImageTexture Texture)>();
        foreach (var key in media.Shown.Keys.ToArray())
        {
            if (helper.Keys.Contains(key) && ReferenceEquals(helper.Open(key, side, side), media.Shown[key].Frame))
                continue;
            gone.Add((media.Shown[key].Picture, media.Shown[key].Texture));
            media.Shown.Remove(key);
            _mediaMixer.Drop(key);
            changed = true;
        }
        foreach (var key in helper.Keys.ToArray())
        {
            if (media.Shown.ContainsKey(key) || helper.Open(key, side, side) is not { } frame)
                continue;
            var picture = Image.CreateEmpty(frame.Width, frame.Height, false, Image.Format.Rgba8);
            media.Shown[key] = (frame, new byte[frame.Width * frame.Height * 4], picture, ImageTexture.CreateFromImage(picture), false);
            changed = true;
        }
        // what plays on a surface now: started once its surface is open, again when its address changes, forgotten when the surface goes
        foreach (var key in media.Playing.Keys.ToArray())
            if (!helper.Keys.Contains(key))
                media.Playing.Remove(key);
        // what was replayed is forgotten with the surface or its address: a later stop at the same site asks and replays again
        media.SentSites.RemoveWhere(sent => !helper.Keys.Contains(sent.Key) || (media.Allowed.TryGetValue(sent.Key, out var current) && current.Address.AbsoluteUri != sent.Address));
        media.Replaying.RemoveWhere(k => !helper.Keys.Contains(k));
        foreach (var (key, want) in media.Allowed)
            if (helper.Keys.Contains(key) && (!media.Playing.TryGetValue(key, out var playing) || playing != want) && PlayVideo(media, key, want))
            {
                if (!media.Replaying.Remove(key))
                    media.SentSites.RemoveWhere(sent => sent.Key == key);   // a start of its own, not the replay after an answer
                media.Playing[key] = want;
                Log.Info("media.video.play", Viewer.Core.Diagnostics.CoreLog.F("surface", key), Viewer.Core.Diagnostics.CoreLog.F("site", want.Address.Host));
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

    /// <summary>
    /// Starts the video through <see cref="VideoPlayback.Start"/>, which tells the helper the further sites the person allowed for this surface and
    /// whether the site's answer is to be judged (an address that named no video file is played only if the answer says video).
    /// </summary>
    private static bool PlayVideo(MediaSurfaces media, string key, (Uri Address, bool Loop) want) => media.Video?.Start(media.Helper, key, want) ?? false;

    /// <summary>Stops every face that plays: each waits for a click again, its surface and picture are released and the faces show their own textures.</summary>
    private void StopMediaFaces()
    {
        if (_media is not { } media)
            return;
        media.Starts.Forget(new HashSet<string>(StringComparer.Ordinal));
        media.PlannedFaces = new HashSet<string>(StringComparer.Ordinal);
        media.Playing.Clear();
        media.Helper.Show([], VideoSurfaceSide);
        foreach (var (key, surface) in media.Shown)
        {
            _mediaMixer.Drop(key);
            surface.Texture.Dispose();
            surface.Picture.Dispose();
        }
        media.Shown.Clear();
        if (_presenter?.Prims is { } layer)
        {
            layer.LiveTexture = null;
            layer.LiveTexturesChanged();
            media.Layer = null;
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
