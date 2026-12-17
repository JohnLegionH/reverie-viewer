// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using Godot;
using Viewer.Core.Diagnostics;
using Viewer.Core.Media.Packs;
using Viewer.Core.Platform;
using Viewer.Core.Session;
using Viewer.Shell;
using Viewer.Shell.Sound;

namespace Viewer.Godot;

/// <summary>
/// Optional media packs in the running viewer: the question before a download and the word on how it ended. The list of packs is the one
/// built into the viewer (<see cref="EmbeddedPackManifest"/>); with no pack in it for this system nothing here asks, downloads or makes a folder, and a
/// frame costs one test of a field. A click on a face with video, while the video pack is not there, raises the question for it; when the
/// pack has arrived the video goes on to the question about the video's site for that same face. A development build may be given a
/// list to try it with: NV_MEDIA_PACK_MANIFEST names a manifest file (its addresses may then be plain http on this computer), and
/// NV_MEDIA_PACK_OFFER names a pack to ask about once the agent is logged in.
/// </summary>
public partial class Main
{
    private PackOffers? _packs;
    private PackStore? _packStore;
    // The removal of the video pack from Preferences: it never waits, it goes on in PollPackRemoval until the helper's files are free.
    private readonly VideoPackRemover _packRemover = new();
    private long _packRemoverStamp;
    private ViewerSession? _packSession;
    private bool _packsLooked;
    private PackManifest _packManifest = PackManifest.Empty;
    private readonly SessionPackAnswers _packSessionAnswers = new();
    /// <summary>The click that raised the offer: once the pack is in, that face's video goes on to the question about its site.</summary>
    private readonly PackClickMemory _packClick = new();
    private string? _packOfferAtLogin;
    private ConfirmationDialog? _packAsk;
    private AcceptDialog? _packDone;
    private (PackOffer Offer, Action<bool> Answered)? _packWaitingAsk;
    private (PackOffer Offer, PackInstallResult Result)? _packWaitingWord;
    private Action<bool>? _packAnswer;

    /// <summary>The width the pack boxes' words wrap to, in interface units.</summary>
    private const int PackBoxWidth = 460;

    private sealed class PackAsker(Main main) : IPackAsker
    {
        public void Ask(PackOffer offer, Action<bool> answered) => main._packWaitingAsk = (offer, answered);
        public void Cancel() => main.CancelPackAsk();
    }

    /// <summary>A question or a pack box is on screen: another must wait, since only one can hold the window.</summary>
    private bool PackBoxUp => _packAsk is { Visible: true } || _packDone is { Visible: true };

    private void LookForPacks()
    {
        _packsLooked = true;
        string? platform = PackPlatform.Current() ?? System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
        bool loopbackHttp = false;
        string? json = null;
#if NV_AUTOMATION
        if (System.Environment.GetEnvironmentVariable("NV_MEDIA_PACK_MANIFEST") is { Length: > 0 } path && System.IO.Path.IsPathFullyQualified(path))
        {
            try
            {
                json = System.IO.File.ReadAllText(path);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                Log.Info("media.pack.manifest-unread", CoreLog.F("reason", e.GetType().Name));
                return;
            }
            loopbackHttp = true;
            _packOfferAtLogin = System.Environment.GetEnvironmentVariable("NV_MEDIA_PACK_OFFER");
        }
#endif
        var manifest = json is null ? EmbeddedPackManifest.Load(platform) : PackManifest.Parse(json, platform, allowLoopbackHttp: loopbackHttp);
        PackOffers? offers;
        PackStore? store;
        try
        {
            // with no pack in the list core makes nothing: no store, no offers, and the folder is not even looked up
            offers = VideoPackPrompt.Open(manifest, () => DataDirectories.PacksFolder(DataDirectories.Current, System.Environment.GetEnvironmentVariable, Viewer.Core.Identity.ViewerIdentity.DataFolderName),
                loopbackHttp, _packSessionAnswers, new PackAsker(this), out store);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Info("media.pack.folder-unknown", CoreLog.F("reason", e.GetType().Name));
            return;
        }
        if (offers is null)
            return;
        _packManifest = manifest;
        _packStore = store;
        _packs = offers;
    }

    /// <summary>Every frame, from the frame itself: a removal goes on also where there is no world sound player to drive the media.</summary>
    private void PollPackRemoval()
    {
        if (_packRemover.Status != VideoPackRemoveStatus.Removing)
            return;
        double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(_packRemoverStamp).TotalSeconds;
        _packRemoverStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_packRemover.Poll(seconds))
        {
            Log.Info("media.pack.removed", CoreLog.F("pack", "video"), CoreLog.F("removed", _packRemover.Status == VideoPackRemoveStatus.Idle));
            _mediaHelperLooked = false;   // the pack is gone, or it stayed whole and the helper may start again for it
        }
    }

    /// <summary>Every frame.</summary>
    private void UpdateMediaPacks(ViewerSession? session)
    {
        if (!_packsLooked)
            LookForPacks();
        if (_packs is not { } packs || _strings is not { } strings)
            return;
        if (!ReferenceEquals(_packSession, session))
        {
            if (_packSession is not null)
                packs.CancelQuestion();   // leaving takes an open question away; it is not an answer
            _packSession = session;
            _packClick.Forget();
            if (session is not null)
                _packSessionAnswers.Clear();   // a Not now lasts until the next login
        }
        if (_packOfferAtLogin is { Length: > 0 } id && session is { IsEnded: false } && session.AgentId != Guid.Empty)
        {
            _packOfferAtLogin = null;
            WantPack(id);
        }
        if (packs.Poll() is { } done)
        {
            Log.Info("media.pack.finished", CoreLog.F("pack", done.Offer.Id), CoreLog.F("version", done.Offer.Version), CoreLog.F("result", done.Result.ToString()));
            bool clicked = _packClick.Finished(done.Result == PackInstallResult.Installed);
            if (done.Result == PackInstallResult.Installed && _media is null)
                _mediaHelperLooked = false;   // look for the helper again, now that there is a pack to play with (also after a download from Preferences)
            // when the offer came from a click that still stands there is no box about it: the video goes on to the question about its site
            if (!clicked && done.Result != PackInstallResult.Cancelled)
                _packWaitingWord = done;
        }
        if (_packClick.Resume is { } resume)
        {
            // a helper that is already there may not have made its player yet: that is tried now, so that what is judged below is final
            if (_media is { } made)
                EnsureVideo(made);
            var step = PackClickMemory.Step(_mediaHelperLooked, _media is { Video: not null });
            if (step == PackResume.Start && _media is { } playing)
            {
                _packClick.Done();
                StartMediaFace(playing, resume);
            }
            else if (step == PackResume.NoPlayer)
            {
                _packClick.Done();   // there is no player to play with: nothing more can be done for the click
                Log.Info("media.pack.resume-failed");
                _mediaNotes.Enqueue(("media.note.noplayer", 0));   // a click must not end in silence
            }
        }
        if (_musicAsk is { Visible: true } || PackBoxUp || _mediaAsk is { Visible: true } || _mediaRefusal is { Visible: true })
            return;
        if (_packWaitingAsk is { } ask)
        {
            _packWaitingAsk = null;
            ShowPackAsk(strings, ask.Offer, ask.Answered);
        }
        else if (_packWaitingWord is { } word)
        {
            _packWaitingWord = null;
            if (_packDone is null)
            {
                _packDone = BuildPackDone(strings);
                AddChild(_packDone);
            }
            ShowPackDone(_packDone, strings, word.Offer.Id, PackWords.Outcome(word.Result));
        }
        else if (_media is not { Video: not null })
            ShowMediaBoxes();   // the notes a click on a face with video leaves while there is no video player to carry them
    }

    /// <summary>What the Preferences row for the video pack asks: how the pack stands, a download (the usual offer), and a removal.</summary>
    private VideoPackPrefs MakeVideoPackPrefs() => new(VideoPackRowNow, () => WantPack("video", again: true), RemoveVideoPack);

    private VideoPackRowInfo VideoPackRowNow()
    {
        if (!_packsLooked)
            LookForPacks();
        return VideoPackRow.For(_packManifest, _packStore, _packs?.IsDownloading("video") ?? false, _packRemover.Status);
    }

    /// <summary>
    /// Removes the video pack for the person: the faces that play stop and the helper ends first (it keeps the engine's library open, and a folder
    /// with an open file cannot be removed), then the pack goes. The window never waits for it: when the files are not free yet, the row says
    /// "Removing..." and the frame loop tries again for a few seconds; if they stay in use the row says so and the pack stays whole. The next
    /// click on a face with video offers the pack again.
    /// </summary>
    private bool RemoveVideoPack()
    {
        if (_packs is not { } packs)
            return false;
        _packClick.Forget();
        _packRemoverStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        _packRemover.Begin(StopMediaFaces, () => { EndMediaSurfaces(); _mediaHelperLooked = true; }, () => packs.Remove("video"));   // looked: no helper starts while the files are being freed
        if (_packRemover.Status != VideoPackRemoveStatus.Removing)
        {
            _mediaHelperLooked = false;
            Log.Info("media.pack.removed", CoreLog.F("pack", "video"), CoreLog.F("removed", true));
        }
        return true;
    }

    private PackWant WantPack(string id, bool again = false)
    {
        // only the packs the interface has words for
        var want = id is "video" or "web" && _packs is { } packs ? again ? packs.AskAgain(id) : packs.Want(id) : PackWant.Unavailable;
        Log.Info("media.pack.want", CoreLog.F("pack", id), CoreLog.F("state", want.ToString()));
        return want;
    }

    private void ShowPackAsk(StringTable strings, PackOffer offer, Action<bool> answered)
    {
        if (_packAsk is null)
        {
            _packAsk = BuildPackAsk(strings);
            _packAsk.Confirmed += () => AnswerPack(true);
            _packAsk.Canceled += () => AnswerPack(false);
            AddChild(_packAsk);
        }
        _packAnswer = answered;
        ShowPackQuestion(_packAsk, strings, offer.Id, offer.Bytes, offer.Url.Host);
        Log.Info("media.pack.ask", CoreLog.F("pack", offer.Id), CoreLog.F("bytes", offer.Bytes), CoreLog.F("site", offer.Url.Host));
    }

    private void CancelPackAsk()
    {
        _packClick.Forget();
        _packWaitingAsk = null;
        _packAnswer = null;
        if (_packAsk is { Visible: true })
            _packAsk.Hide();
    }

    private void AnswerPack(bool yes)
    {
        var answer = _packAnswer;
        _packAnswer = null;
        if (answer is not null)
            Log.Info("media.pack.answer", CoreLog.F("download", yes));
        _packClick.Answered(yes);
        answer?.Invoke(yes);
    }

    internal static ConfirmationDialog BuildPackAsk(StringTable strings) => new()
    {
        Name = "media_pack_ask", OkButtonText = strings.Get("media.pack.ask.yes"), CancelButtonText = strings.Get("media.pack.ask.no"), DialogAutowrap = true,
    };

    internal static void ShowPackQuestion(ConfirmationDialog dialog, StringTable strings, string id, long bytes, string site)
    {
        dialog.Title = strings.Get($"media.pack.title.{id}");
        dialog.DialogText = strings.Get($"media.pack.ask.text.{id}", MediaPackSettings.SizeText(bytes), site);
        PopupQuestion(dialog, PackBoxWidth);
        // a box that appears while the person types must not start a download: Enter presses the refusal until they choose otherwise
        dialog.GetCancelButton().GrabFocus();
    }

    internal static AcceptDialog BuildPackDone(StringTable strings) => new()
    {
        Name = "media_pack_done", OkButtonText = strings.Get("media.pack.done.ok"), DialogAutowrap = true,
    };

    /// <param name="outcome">"added", "mismatch" or "failed" (see <see cref="PackWords.Outcome"/>).</param>
    internal static void ShowPackDone(AcceptDialog dialog, StringTable strings, string id, string outcome)
    {
        dialog.Title = strings.Get($"media.pack.title.{id}");
        dialog.DialogText = strings.Get($"media.pack.done.{outcome}.{id}");
        PopupQuestion(dialog, PackBoxWidth);
    }

#if NV_AUTOMATION
    /// <summary>Preferences opened on the Sound page with More open: what the video pack row says and where its button is (development builds only).</summary>
    private object PrefsVideoPackRow()
    {
        if (_preferences is not { } prefs || _shell is null)
            return new { open = false };
        _shell.Shell.Floaters.Open(PreferencesFeature.FloaterId);
        prefs.ShowCategory("sound");
        var view = prefs.PageView(PrefPage.Sound);
        if (view?.FindChild("section_more_toggle", true, false) is Button toggle && !toggle.ButtonPressed)
            toggle.ButtonPressed = true;
        var row = view?.FindChild("row_videopack", true, false) as Control;
        var status = view?.FindChild("videopack_status", true, false) as Label;
        var button = view?.FindChild("videopack_button", true, false) as Button;
        if (view is not null && row is { Visible: true } && row.IsVisibleInTree())
            view.EnsureControlVisible(row);
        var at = button is { Visible: true } ? button.GetGlobalRect().GetCenter() : (Vector2?)null;
        return new
        {
            open = true, row_shown = row?.IsVisibleInTree() ?? false, status = status?.Text, button = button is { Visible: true } ? button.Text : null,
            x = at?.X, y = at?.Y,
        };
    }

    /// <summary>Where a box's button is in the viewer's own coordinates, so a test can press it with an input event; null while the box is not up.</summary>
    private static float[]? BoxButtonAt(Window box, Button button)
    {
        if (!box.Visible)
            return null;
        var at = button.GetGlobalRect().GetCenter();
        return [box.Position.X + at.X, box.Position.Y + at.Y];
    }

    /// <summary>The media_pack command (development builds only): how a pack stands, a want for it as the viewer would raise one, and removal.</summary>
    public object MediaPackCall(string action, string id)
    {
        if (!_packsLooked)
            LookForPacks();
        if (action is "yes" or "no" && _packAsk is { Visible: true })
        {
            _packAsk.Hide();   // the person pressing Download or Not now
            AnswerPack(action == "yes");
        }
        if (action == "close_word")
            _packDone?.Hide();
        if (action == "prefs_row")
            return PrefsVideoPackRow();
        string? want = action switch { "want" => WantPack(id).ToString(), "ask_again" => WantPack(id, again: true).ToString(), _ => null };
        bool? removed = action == "remove" ? _packs?.Remove(id) ?? false : null;
        if (action == "remove" && _packWaitingWord?.Offer.Id == id)
            _packWaitingWord = null;   // no word that a pack arrived after it was removed
        var installed = _packStore?.Find(id);
        return new
        {
            listed = _packs is not null, want, removed, installed_version = installed?.Version, folder = installed?.Folder,
            yes_at = _packAsk is { } yesBox ? BoxButtonAt(yesBox, yesBox.GetOkButton()) : null, no_at = _packAsk is { } noBox ? BoxButtonAt(noBox, noBox.GetCancelButton()) : null,
            question_shown = _packAsk is { Visible: true }, question_text = _packAsk is { Visible: true } ? _packAsk.DialogText : null, word_shown = _packDone is { Visible: true } ? _packDone.DialogText : null,
        };
    }
#endif
}
