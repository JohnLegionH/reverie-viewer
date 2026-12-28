// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Inventory;

/// <summary>What one look at the worn objects asks to have done. Every list holds inventory item ids.</summary>
/// <param name="Unlink">Linked in the current outfit but no longer attached: the link goes.</param>
/// <param name="Link">Attached but not linked: the link is made.</param>
/// <param name="Reattach">Linked at arrival but not attached by the region: ask for it again.</param>
/// <param name="NotAttached">Asked for and never confirmed (also in <paramref name="Unlink"/> when the request itself made the link).</param>
/// <param name="NotDetached">Asked to come off and still attached after the wait.</param>
public sealed record AttachmentDecision(IReadOnlyList<Guid> Unlink, IReadOnlyList<Guid> Link, IReadOnlyList<Guid> Reattach,
    IReadOnlyList<Guid> NotAttached, IReadOnlyList<Guid> NotDetached)
{
    public static readonly AttachmentDecision None = new([], [], [], [], []);
    public bool IsEmpty => Unlink.Count == 0 && Link.Count == 0 && Reattach.Count == 0 && NotAttached.Count == 0 && NotDetached.Count == 0;
}

/// <summary>
/// Keeps the current outfit folder's object links equal to what the avatar really wears, by the official viewer's rules read as
/// behaviour: the link of an object that leaves the avatar is removed, whatever took it off (a replacement on its point, a
/// script, the region: LLVOAvatarSelf::detachObject, LLAppearanceMgr::unregisterAttachment); an object that is attached and has
/// no link gets one (LLAttachmentsMgr::linkRecentlyArrivedAttachments); and a linked object the region did not attach is asked
/// for again, keeping what is on its point (LLAppearanceMgr::updateAppearanceFromCOF at login). A link that was there before the
/// viewer asked stays when the region does not confirm: nothing took the object off, it only has not arrived. Safe to call from any thread.
/// </summary>
public sealed class AttachmentSync
{
    /// <summary>How long the region has to show an object that was asked for (or to take off one that was).</summary>
    public static readonly TimeSpan Confirm = TimeSpan.FromSeconds(8);
    /// <summary>How long a difference has to last before it is acted on.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    /// <summary>How long after arriving in a region a linked object may take to show before it is asked for again.</summary>
    public static readonly TimeSpan Arrival = TimeSpan.FromSeconds(10);
    /// <summary>How long a region just arrived in has to show an object asked for again (it may still be loading).</summary>
    public static readonly TimeSpan ArrivalConfirm = TimeSpan.FromSeconds(20);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, DateTime> _attaching = new(), _detaching = new();   // asked for, by when it must have happened
    private readonly Dictionary<Guid, DateTime> _goneSince = new(), _unlinkedSince = new();
    // each difference is acted on once: asked for and still different means it is left alone until the two agree or the user acts
    private readonly HashSet<Guid> _tried = new();
    private HashSet<Guid>? _missing;   // linked and not attached once arriving stopped: what is asked for again, once
    private readonly HashSet<Guid> _seen = new();   // attached at some time since the agent arrived here
    private readonly HashSet<Guid> _reasking = new();   // linked at arrival, asked for again and not yet answered
    private int _revision;
    private DateTime? _arrived;
    private HashSet<Guid> _listed = new();            // linked at the last look
    private readonly HashSet<Guid> _keep = new();     // asked for while already linked: the link stays whatever the answer
    private readonly HashSet<Guid> _own = new();     // re-attaches this class asked for that the adapter has not announced yet
    private readonly HashSet<Guid> _said = new();     // reported as not attached; said once until it attaches or the user acts

    /// <summary>The viewer has just asked the region to attach and to detach these items; <paramref name="linkedBefore"/> are the
    /// ones the current outfit folder linked to before the request, whose links stay even when no look has listed them yet.</summary>
    public void Asked(IEnumerable<Guid> attach, IEnumerable<Guid> detach, DateTime now, IReadOnlyList<Guid>? linkedBefore = null)
    {
        lock (_gate)
        {
            foreach (var id in attach)
            {
                bool own = _own.Remove(id), said = _said.Contains(id), again = own && _reasking.Contains(id);
                Forget(id);
                if (again) _reasking.Add(id);
                _attaching[id] = now + (own ? ArrivalConfirm : Confirm);   // our own re-attach keeps the arrival's longer wait
                if (own && said) _said.Add(id);                            // and is not the user trying again
                if (_listed.Contains(id) || linkedBefore?.Contains(id) == true) _keep.Add(id);
            }
            foreach (var id in detach)
            {
                Forget(id);
                _detaching[id] = now + Confirm;
            }
        }
    }

    /// <summary>Changes whenever an answer of <see cref="MayStillArrive"/> may have changed.</summary>
    public int Revision
    {
        get { lock (_gate) return _revision; }
    }

    /// <summary>Whether this linked object, not on the avatar, may only be late: the region has not had its time to show it since
    /// the agent arrived, or it is being asked for again. <paramref name="canAsk"/>: it is one that can be asked for now.</summary>
    public bool MayStillArrive(Guid id, bool canAsk)
    {
        lock (_gate)
            return _missing is null || _reasking.Contains(id) || canAsk && _missing.Contains(id) && !_tried.Contains(id);
    }

    private void Reasked(Guid id)
    {
        if (_reasking.Remove(id))
            _revision++;
    }

    private void Forget(Guid id)
    {
        _attaching.Remove(id);
        _detaching.Remove(id);
        _goneSince.Remove(id);
        _unlinkedSince.Remove(id);
        _tried.Remove(id);
        _missing?.Remove(id);
        _keep.Remove(id);
        _said.Remove(id);
        Reasked(id);
    }

    /// <summary>A request this class asked for was not sent (a restraint or an add-on refused it here).</summary>
    public void NotSent(IEnumerable<Guid> items)
    {
        lock (_gate)
            foreach (var id in items)
            {
                _attaching.Remove(id);
                _own.Remove(id);
                _tried.Add(id);
                Reasked(id);
            }
    }

    /// <summary>The avatar is between regions, or not in the world: nothing seen so far says anything about the next one.</summary>
    public void Away()
    {
        lock (_gate)
        {
            if (_arrived is not null) _keep.UnionWith(_attaching.Keys);   // leaving a region that was looked at
            _arrived = null;
            _seen.Clear();
            _goneSince.Clear();
            _unlinkedSince.Clear();
            _tried.Clear();
            _reasking.Clear();
            _reasking.UnionWith(_attaching.Keys.Where(_keep.Contains));   // still unanswered: it may yet arrive over there
            if (_missing is not null) _revision++;
            _missing = null;
        }
    }

    /// <summary>One look, in the world: <paramref name="attached"/> the items of the objects the avatar wears, <paramref name="linked"/>
    /// the object items the current outfit folder links to, <paramref name="isKnownObject"/> whether an item is an object of the
    /// inventory that can be linked or asked for now.</summary>
    public AttachmentDecision Look(DateTime now, IReadOnlySet<Guid> attached, IReadOnlySet<Guid> linked, Func<Guid, bool> isKnownObject)
    {
        lock (_gate)
        {
            if (_arrived is null)
            {
                _arrived = now;
                foreach (var id in _attaching.Keys.ToArray()) _attaching[id] = now + (_keep.Contains(id) ? ArrivalConfirm : Confirm);
                foreach (var id in _detaching.Keys.ToArray()) _detaching[id] = now + Confirm;
            }
            else if (_missing is null && !attached.IsSubsetOf(_seen))
                _arrived = now;   // objects are still arriving
            List<Guid> unlink = [], link = [], reattach = [], notAttached = [], notDetached = [];
            _listed = linked.ToHashSet();
            _keep.ExceptWith(attached);
            _said.ExceptWith(attached);
            foreach (var (id, by) in _attaching.ToArray())
            {
                if (attached.Contains(id))
                {
                    _attaching.Remove(id);
                    Reasked(id);
                }
                else if (now >= by)
                {
                    _attaching.Remove(id);
                    Reasked(id);
                    _own.Remove(id);
                    if (_said.Add(id))
                        notAttached.Add(id);
                    if (linked.Contains(id))
                    {
                        if (!_keep.Contains(id))
                            unlink.Add(id);
                        _tried.Add(id);
                    }
                }
            }
            foreach (var (id, by) in _detaching.ToArray())
            {
                if (!attached.Contains(id) && !linked.Contains(id))
                    _detaching.Remove(id);
                else if (now >= by)
                {
                    _detaching.Remove(id);
                    if (attached.Contains(id))
                        notDetached.Add(id);
                }
            }
            _tried.RemoveWhere(id => attached.Contains(id) == linked.Contains(id));
            _seen.RemoveWhere(id => !attached.Contains(id) && !linked.Contains(id));
            _seen.UnionWith(attached);

            bool Busy(Guid id) => _attaching.ContainsKey(id) || _detaching.ContainsKey(id) || _tried.Contains(id);

            foreach (var id in linked)
            {
                if (attached.Contains(id))
                {
                    _goneSince.Remove(id);
                    continue;
                }
                if (Busy(id) || !_seen.Contains(id) || !Lasted(_goneSince, id, now))
                    continue;
                unlink.Add(id);
                _tried.Add(id);
            }
            if (_missing is null && now - _arrived >= Arrival)
            {
                _missing = linked.Where(id => !_seen.Contains(id) && !Busy(id)).ToHashSet();
                _revision++;
            }
            foreach (var id in _missing?.ToArray() ?? [])
            {
                if (attached.Contains(id) || !linked.Contains(id))
                    _missing!.Remove(id);
                else if (!Busy(id) && isKnownObject(id))
                {
                    _missing!.Remove(id);
                    reattach.Add(id);
                    _own.Add(id);
                    _keep.Add(id);
                    _reasking.Add(id);
                    _revision++;
                    _attaching[id] = now + ArrivalConfirm;
                }
            }
            foreach (var id in attached)
            {
                if (linked.Contains(id))
                {
                    _unlinkedSince.Remove(id);
                    continue;
                }
                if (Busy(id) || !Lasted(_unlinkedSince, id, now) || !isKnownObject(id))
                    continue;
                link.Add(id);
                _unlinkedSince.Remove(id);
                _tried.Add(id);
            }
            return new(unlink, link, reattach, notAttached, notDetached);
        }
    }

    private static bool Lasted(Dictionary<Guid, DateTime> since, Guid id, DateTime now)
    {
        if (!since.TryGetValue(id, out var first))
        {
            since[id] = now;
            return false;
        }
        return now - first >= Settle;
    }
}
