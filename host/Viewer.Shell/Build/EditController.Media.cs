// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Media;

namespace Viewer.Shell.Build;

/// <summary>
/// Media on the selected faces, after the official viewer's Texture panel (llpanelface.cpp refreshMedia, onClickBtnAddMedia,
/// onClickBtnDeleteMedia) and the media settings floater (llfloatermediasettings.cpp): the row shows the selected faces' media, Add and
/// Edit change it, Remove takes it off. What goes to the region is built by <see cref="PrimMediaEdit"/>; this class picks the faces and
/// sends. Nothing here opens a media address.
/// </summary>
public sealed partial class EditController
{
    /// <summary>The media the region has said an object's faces carry, by object id; empty when none. Set by the host.</summary>
    public Func<Guid, IReadOnlyList<FaceMediaEntry>>? MediaOf { get; set; }

    /// <summary>Whether the agent's region has the ObjectMedia capability. Set by the host; without it nothing can be set.</summary>
    public Func<bool>? MediaServiceAvailable { get; set; }

    /// <summary>Why the last media change was not sent (a string key), or null.</summary>
    public string? MediaRefusal { get; private set; }

    /// <summary>The selected faces' media as the Media row shows it, with whether the controls are enabled and the faces it covers.</summary>
    public sealed record MediaView(MediaRowState Row, bool Editable, bool Available, int FaceCount);

    /// <summary>The Media row for the selected faces: none, the one entry they share or several, and whether Add, Edit and Remove are
    /// enabled. With no face selected (and Select Face off) the faces are every face of every selected prim, as for the other face edits.</summary>
    public MediaView MediaState()
    {
        var targets = FaceTargets();
        bool cap = MediaServiceAvailable?.Invoke() ?? false;
        if (targets.Count == 0)
            return new(PrimMediaEdit.Summarize([]), false, cap, 0);
        var selected = new List<FaceMediaEntry?>();
        foreach (var (o, faces) in targets)
        {
            var have = MediaOf?.Invoke(o.FullId) ?? [];
            foreach (int f in faces)
                selected.Add(have.FirstOrDefault(e => e.Face == f));
        }
        bool first = Access(targets[0].Prim.Id.LocalId).CanReshape;
        bool all = targets.All(t => Access(t.Prim.Id.LocalId).CanReshape);
        return new(PrimMediaEdit.Summarize(selected), PrimMediaEdit.Editable(cap, first, all), cap, selected.Count);
    }

    /// <summary>More than one face is selected (the official viewer then asks first: notifications.xml MultipleFacesSelected).</summary>
    public bool MultipleFacesSelected => FaceTargets().Sum(t => t.Faces.Count) > 1;

    /// <summary>The settings the media window starts from: the shared entry, or the official defaults where the faces have none or differ.</summary>
    public FaceMediaEntry MediaDraft()
    {
        var state = MediaState();
        return state.Row.Kind == MediaRowKind.One && state.Row.Entry is { } e ? e : PrimMediaEdit.Default(0);
    }

    /// <summary>Puts the patch on the selected faces (a face without media takes it when the patch names an address) and sends each
    /// changed prim's whole media list. True when anything was sent.</summary>
    public bool SetMedia(MediaPatch patch)
    {
        MediaRefusal = null;
        if (!MediaState().Editable)
        {
            MediaRefusal = "edit.media.cannot";
            return false;
        }
        bool any = false;
        foreach (var (o, faces) in FaceTargets())
        {
            if (!Access(o.Id.LocalId).CanReshape || faces.Count == 0)
                continue;
            var have = MediaOf?.Invoke(o.FullId) ?? [];
            var list = PrimMediaEdit.Apply(have, FaceCount(o), faces, patch, out var changed);
            if (changed.Count > 0)
                any |= SendMedia(o, list, changed);
        }
        if (any)
            _removing = null;   // media was set again: a Remove still waiting is no longer what the faces should end up as
        return any;
    }

    /// <summary>How the last Remove stands: nothing pending, waiting for the region's answer, the region took the media off, or it did not
    /// within <see cref="RemoveWaitMs"/>. The media stays shown until the region says it is gone (the row follows what the region holds).</summary>
    public enum MediaRemoveOutcome { None, Waiting, Done, Failed }

    /// <summary>How long Remove waits for the region before it says the media was not taken off.</summary>
    public long RemoveWaitMs { get; set; } = 10_000;

    /// <summary>The clock Remove's wait reads, in milliseconds; set by the tests.</summary>
    public Func<long> NowMs { get; set; } = () => Environment.TickCount64;

    private List<(Guid Object, int Face)>? _removing;
    private string _removeKey = "";

    /// <summary>The selected faces as text, to tell whether the selection is still the one a question or a pending Remove was about.</summary>
    public string MediaSelectionKey() => string.Join(";", FaceTargets().Select(t => $"{t.Prim.Id.Epoch}.{t.Prim.Id.LocalId}:{string.Join(",", t.Faces.OrderBy(f => f))}"));
    private long _removeDeadline;

    /// <summary>Checks the pending Remove against what the region now holds. Done and Failed are reported once, then the state is None.</summary>
    public MediaRemoveOutcome RemoveOutcome()
    {
        if (_removing is null)
            return MediaRemoveOutcome.None;
        if (MediaSelectionKey() != _removeKey)
        {
            _removing = null;   // the selection moved on: the answer is no longer about what is selected
            return MediaRemoveOutcome.None;
        }
        bool gone = _removing.All(r => !(MediaOf?.Invoke(r.Object) ?? []).Any(e => e.Face == r.Face));
        if (gone)
        {
            _removing = null;
            return MediaRemoveOutcome.Done;
        }
        if (NowMs() < _removeDeadline)
            return MediaRemoveOutcome.Waiting;
        _removing = null;
        MediaRefusal = "edit.media.remove_failed";
        return MediaRemoveOutcome.Failed;
    }

    /// <summary>Takes the media off the selected faces and sends each changed prim's whole media list. True when anything was sent;
    /// the media stays shown until the region says it is gone (see <see cref="RemoveOutcome"/>).</summary>
    public bool RemoveMedia()
    {
        MediaRefusal = null;
        _removing = null;
        if (!MediaState().Editable)
        {
            MediaRefusal = "edit.media.cannot";
            return false;
        }
        bool any = false;
        foreach (var (o, faces) in FaceTargets())
        {
            if (!Access(o.Id.LocalId).CanReshape || faces.Count == 0)
                continue;
            var have = MediaOf?.Invoke(o.FullId) ?? [];
            var list = PrimMediaEdit.Remove(have, FaceCount(o), faces, out var changed);
            if (changed.Count > 0 && SendMedia(o, list, changed))
            {
                any = true;
                (_removing ??= []).AddRange(changed.Select(f => (o.FullId, f)));
            }
        }
        if (any)
        {
            _removeDeadline = NowMs() + RemoveWaitMs;
            _removeKey = MediaSelectionKey();
        }
        return any;
    }

    private bool SendMedia(Viewer.Core.World.ObjectState o, FaceMediaEntry?[] list, List<int> changed)
    {
        var result = _submit(new SetObjectMediaIntent(o.FullId, o.Id.LocalId, list, changed));
        if (result.Status != ActionStatus.Sent)
        {
            string? issue = result.Issues?.Select(i => i.Code).FirstOrDefault(c => c.StartsWith("edit.media_", StringComparison.Ordinal));
            MediaRefusal = result.Code is "faces_unknown" ? "edit.tex.faces_unknown" : result.Code is "no_media_service" ? "edit.media.no_service"
                : issue is "edit.media_url_too_long" ? "edit.media.too_long" : issue is "edit.media_too_large" ? "edit.media.too_large"
                : issue is "edit.media_too_many_sites" ? "edit.media.too_many_sites" : "edit.media.not_sent";
        }
        return result.Status == ActionStatus.Sent;
    }
}
