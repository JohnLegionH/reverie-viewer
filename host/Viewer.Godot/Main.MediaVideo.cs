// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Viewer.Core.Diagnostics;
using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Shell;
using Viewer.Shell.Sound;

namespace Viewer.Godot;

/// <summary>
/// What a person sees and hears of a playing video: the question before a video's site is loaded (Play or Don't play, the one parcel music
/// asks), the plain message for an address that is not played, the control in the top bar (on and off, mute, volume), and the video's sound
/// at the speakers. It exists only once a video pack is there (see <c>EnsureVideo</c>): with none, nothing here is made or runs.
/// </summary>
public partial class Main
{
    private readonly MediaSoundMixer _mediaMixer = new();
    private AudioStreamPlayer? _mediaPlayer;
    private AudioStreamGenerator? _mediaStream;   // kept in a field: its playback points at it (Main.AudioGenerators.cs)
    private AudioStreamGeneratorPlayback? _mediaPlayback;
    private ConfirmationDialog? _mediaAsk;
    private ConfirmationDialog? _mediaRefusal;
    private (string Site, Action<bool> Answered)? _mediaWaitingAsk;
    private Action<bool>? _mediaAnswer;
    private readonly Queue<(VideoAddressKind Why, string Address)> _mediaRefusals = new();
    private bool _mediaWired, _mediaWasSounding;
    private (bool Shown, bool On, bool Muted, double Level) _mediaShown = (false, false, false, -1);
    private readonly float[] _mediaFrames = new float[4096];
    private double _mediaLevel;
    private ulong _mediaLevelAt;

    private sealed class VideoAsker(Main main) : IMediaAsker
    {
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) => main._mediaWaitingAsk = (site, answered);
        public void Cancel(MediaKind kind) => main.CancelMediaAsk();
    }

    /// <summary>Every frame while a video pack is there.</summary>
    private void UpdateMediaVideo(MediaSurfaces media, bool inSession)
    {
        var settings = UserSettings(null);
        PumpMediaSound(settings, media.Allowed.Count > 0);
        SyncMediaControl(settings, inSession && media.HasMedia);
        ShowMediaBoxes();
    }

    private void PumpMediaSound(SettingsService settings, bool playing)
    {
        if (_mediaPlayer is null)
        {
            if (!_mediaMixer.HasSound)
                return;
            _mediaPlayer = new AudioStreamPlayer { Name = "media_sound" };
            AddChild(_mediaPlayer);
            _mediaStream = new AudioStreamGenerator { MixRate = HelperWire.SoundRate, BufferLength = 0.4f };
            _mediaPlayer.Stream = _mediaStream;
            _mediaPlayer.Play();
            _mediaPlayback = _mediaPlayer.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        }
        if (_mediaPlayback is not { } playback)
            return;
        if (!playing)
        {
            if (_mediaWasSounding)
                { playback.ClearBuffer(); _mediaMixer.Clear(); }   // stopped, turned off or left behind: what was queued does not play out
            _mediaWasSounding = false;
            return;
        }
        float gain = settings.Get(AudioLevels.MuteMedia) ? 0f : (float)settings.Get(AudioLevels.Media);
        for (int free = playback.GetFramesAvailable(); free > 0;)
        {
            int got = _mediaMixer.Mix(_mediaFrames.AsSpan(0, Math.Min(free, _mediaFrames.Length)), gain);
            if (got == 0)
                break;
            for (int i = 0; i < got; i++)
                playback.PushFrame(new Vector2(_mediaFrames[i], _mediaFrames[i]));
            _mediaWasSounding = true;
            (_mediaLevel, _mediaLevelAt) = (_mediaMixer.LastLevel, Time.GetTicksMsec());
            free -= got;
        }
    }

    private void SyncMediaControl(SettingsService settings, bool shown)
    {
        if (_shell?.TopBar is not { } top)
            return;
        var now = (shown, settings.Get(AudioLevels.MediaOn), settings.Get(AudioLevels.MuteMedia), settings.Get(AudioLevels.Media));
        if (now == _mediaShown)
            return;
        _mediaShown = now;
        top.ShowMedia(now.shown);
        if (top.Media is not { } control)
            return;
        if (!_mediaWired)
        {
            _mediaWired = true;
            control.ToggleRequested += () => { var s = UserSettings(null); s.Set(AudioLevels.MediaOn, !s.Get(AudioLevels.MediaOn)); };
            control.MuteRequested += () => { var s = UserSettings(null); s.Set(AudioLevels.MuteMedia, !s.Get(AudioLevels.MuteMedia)); };
            control.VolumeRequested += v => UserSettings(null).Set(AudioLevels.Media, v);
        }
        control.Show(now.Item2, now.Item3, now.Item4);
    }

    /// <summary>One box at a time: the question first, then the word about an address that is not played. Another feature's box holds these back.</summary>
    private void ShowMediaBoxes()
    {
        if (_strings is not { } strings || _musicAsk is { Visible: true } || _musicRefusalBox is { Visible: true } || PackBoxUp || _mediaAsk is { Visible: true } || _mediaRefusal is { Visible: true })
            return;
        if (_mediaWaitingAsk is { } ask)
        {
            _mediaWaitingAsk = null;
            if (_mediaAsk is null)
            {
                _mediaAsk = BuildMediaAsk(strings);
                _mediaAsk.Confirmed += () => AnswerMedia(true);
                _mediaAsk.Canceled += () => AnswerMedia(false);
                AddChild(_mediaAsk);
            }
            _mediaAnswer = ask.Answered;
            ShowMediaAsk(_mediaAsk, strings, ask.Site);
            // a box that appears while the person types must not start a download from a site: Enter presses the refusal
            _mediaAsk.GetCancelButton().GrabFocus();
            Log.Info("media.video.ask", CoreLog.F("site", ask.Site));
        }
        else if (_mediaRefusals.TryDequeue(out var refusal))
        {
            if (_mediaRefusal is null)
            {
                _mediaRefusal = BuildMediaRefusal(strings);
                AddChild(_mediaRefusal);
            }
            ShowMediaRefusal(_mediaRefusal, strings, refusal.Why, refusal.Address);
        }
        else if (_mediaNotes.TryDequeue(out var note))
        {
            if (_mediaRefusal is null)
            {
                _mediaRefusal = BuildMediaRefusal(strings);
                AddChild(_mediaRefusal);
            }
            ShowMediaNote(_mediaRefusal, strings, note.Key, note.Faces);
        }
    }

    /// <summary>The question before a video plays from a site, as the viewer builds it (the render scenes build it the same way).</summary>
    internal static ConfirmationDialog BuildMediaAsk(Viewer.Shell.StringTable strings) => new()
    {
        Name = "media_ask", Title = strings.Get("media.ask.title"), OkButtonText = strings.Get("media.ask.play"),
        CancelButtonText = strings.Get("media.ask.dontplay"), DialogAutowrap = true,
    };

    internal static void ShowMediaAsk(ConfirmationDialog dialog, Viewer.Shell.StringTable strings, string site)
    {
        dialog.DialogText = strings.Get("media.ask.text", site);
        PopupQuestion(dialog, MusicAskWidth);
    }

    /// <summary>The word about an address that is not played: a notice with one button.</summary>
    internal static ConfirmationDialog BuildMediaRefusal(Viewer.Shell.StringTable strings)
    {
        var dialog = new ConfirmationDialog { Name = "media_refusal", Title = strings.Get("media.refused.title"), OkButtonText = strings.Get("media.refused.ok"), DialogAutowrap = true };
        dialog.GetCancelButton().Visible = false;
        return dialog;
    }

    internal static void ShowMediaRefusal(ConfirmationDialog dialog, Viewer.Shell.StringTable strings, VideoAddressKind why, string address)
    {
        dialog.Title = strings.Get("media.refused.title");   // the box is shared with the plain notes of Main.MediaClick.cs
        dialog.DialogText = strings.Get(why switch
        {
            VideoAddressKind.Certificate => "media.refused.certificate",
            VideoAddressKind.Downgrade => "media.refused.downgrade",
            VideoAddressKind.NotVideo => "media.refused.notvideo",
            VideoAddressKind.ErrorAnswer => "media.refused.erroranswer",
            VideoAddressKind.LocalAddress => "media.refused.localaddress",
            VideoAddressKind.LocalStopped => "media.refused.localstopped",
            _ => "media.refused.other",
        }, SiteOf(address));
        PopupQuestion(dialog, MusicAskWidth);
    }

    /// <summary>The host name of an address for a message (the whole text, cut, when it has none).</summary>
    private static string SiteOf(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : address.Length > 60 ? address[..60] : address;

    private void CancelMediaAsk()
    {
        _mediaWaitingAsk = null;
        _mediaAnswer = null;
        if (_mediaAsk is { Visible: true })
            _mediaAsk.Hide();
    }

    private void AnswerMedia(bool play)
    {
        var answer = _mediaAnswer;
        _mediaAnswer = null;
        if (answer is not null)
            Log.Info("media.video.answer", CoreLog.F("play", play));
        answer?.Invoke(play);
    }

#if NV_AUTOMATION
    /// <summary>The media_pack command's video action (development builds only): how the video stands, and the answers a person gives.</summary>
    public object MediaVideoCall(string what)
    {
        var settings = UserSettings(null);
        bool? done = null;
        switch (what)
        {
            case "allow" or "dont":
                done = _mediaAnswer is not null;
                if (_mediaAnswer is not null)
                {
                    _mediaAsk?.Hide();
                    AnswerMedia(what == "allow");
                }
                break;
            case "close_refusal":
                done = _mediaRefusal is { Visible: true };
                _mediaRefusal?.Hide();
                break;
            case "off" or "on":
                settings.Set(AudioLevels.MediaOn, what == "on");
                break;
            case "local" or "nolocal":
                settings.Set(AudioLevels.MediaLocalNetwork, what == "local");
                break;
            case "autoplay" or "noautoplay":
                settings.Set(AudioLevels.MediaAutoPlay, what == "autoplay");
                break;
            case "mute" or "unmute":
                settings.Set(AudioLevels.MuteMedia, what == "mute");
                break;
        }
        var media = _media;
        bool fresh = Time.GetTicksMsec() - _mediaLevelAt < 1000;
        return new
        {
            done,
            video = media?.Video is not null,
            helper_running = media?.Helper.Running ?? false,
            helper_pid = media?.Helper.ProcessId ?? 0,
            waiting_ask = _mediaWaitingAsk is not null,
            ask_shown = _mediaAsk is { Visible: true },
            allow_at = _mediaAsk is { } askBox ? BoxButtonAt(askBox, askBox.GetOkButton()) : null,
            ask_text = _mediaAsk is { Visible: true } ? _mediaAsk.DialogText : null,
            refusal_shown = _mediaRefusal is { Visible: true },
            refusal_text = _mediaRefusal is { Visible: true } ? _mediaRefusal.DialogText : null,
            allowed = media?.Allowed.Keys.ToArray() ?? [],
            playing = media?.Playing.Keys.ToArray() ?? [],
            surfaces = media?.Shown.Select(s => new { key = s.Key, drawn = s.Value.Drawn, frame = s.Value.Frame.FrameNumber, side = s.Value.Frame.Width }).ToArray() ?? [],
            control_visible = _shell?.TopBar.Media is { Visible: true },
            on = settings.Get(AudioLevels.MediaOn),
            auto_play = settings.Get(AudioLevels.MediaAutoPlay),
            allow_local = settings.Get(AudioLevels.MediaLocalNetwork),
            planned_faces = media?.PlannedFaces.Count ?? 0,
            hint = _mediaHint?.Text ?? "",
            muted = settings.Get(AudioLevels.MuteMedia),
            level = settings.Get(AudioLevels.Media),
            sound_player = _mediaPlayer is not null,
            sound_rms = fresh ? _mediaLevel : 0.0,
            bus_peak_db = new[] { AudioServer.GetBusPeakVolumeLeftDb(0, 0), AudioServer.GetBusPeakVolumeRightDb(0, 0) },
        };
    }
#endif
}
