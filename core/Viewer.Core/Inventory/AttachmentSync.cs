// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Inventory;

/// <summary>What one look at the worn objects asks to have done. Every list holds inventory item ids.</summary>
/// <param name="Unlink">Linked in the current outfit but no longer attached: the link goes.</param>
/// <param name="Link">Attached but not linked: the link is made.</param>
/// <param name="Reattach">Linked at arrival but not attached by the region: ask for it again.</param>
/// <param name="NotAttached">Asked for and never confirmed (also in <paramref name="Unlink"/> when it was linked).</param>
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
/// for again, keeping what is on its point (LLAppearanceMgr::updateAppearanceFromCOF at login). Safe to call from any thread.
/// </summary>
public sealed class AttachmentSync
{
    /// <summary>How long the region has to show an object that was asked for (or to take off one that was).</summary>
    public static readonly TimeSpan Confirm = TimeSpan.FromSeconds(8);
    /// <summary>How long a difference has to last before it is acted on.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    /// <summary>How long after arriving in a region a linked object may take to show before it is asked for again.</summary>
    public static readonly TimeSpan Arrival = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, DateTime> _attaching = new(), _detaching = new();   // asked for, by when it must have happened
    private readonly Dictionary<Guid, DateTime> _goneSince = new(), _unlinkedSince = new(), _changing = new();
    private readonly HashSet<Guid> _seen = new();   // attached at some time since the agent arrived here
    private DateTime? _arrived;

    /// <summary>The viewer has just asked the region to attach and to detach these items.</summary>
    public void Asked(IEnumerable<Guid> attach, IEnumerable<Guid> detach, DateTime now)
    {
        lock (_gate)
        {
            foreach (var id in attach)
            {
                Forget(id);
                _attaching[id] = now + Confirm;
            }
            foreach (var id in detach)
            {
                Forget(id);
                _detaching[id] = now + Confirm;
            }
        }
    }

    private void Forget(Guid id)
    {
        _attaching.Remove(id);
        _detaching.Remove(id);
        _goneSince.Remove(id);
        _unlinkedSince.Remove(id);
        _changing.Remove(id);
    }

    /// <summary>The avatar is between regions, or not in the world: nothing seen so far says anything about the next one.</summary>
    public void Away()
    {
        lock (_gate)
        {
            _arrived = null;
            _seen.Clear();
            _goneSince.Clear();
            _unlinkedSince.Clear();
            _changing.Clear();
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
                foreach (var id in _attaching.Keys.ToArray()) _attaching[id] = now + Confirm;
                foreach (var id in _detaching.Keys.ToArray()) _detaching[id] = now + Confirm;
            }
            List<Guid> unlink = [], link = [], reattach = [], notAttached = [], notDetached = [];
            foreach (var (id, by) in _attaching.ToArray())
            {
                if (attached.Contains(id))
                    _attaching.Remove(id);
                else if (now >= by)
                {
                    _attaching.Remove(id);
                    notAttached.Add(id);
                    if (linked.Contains(id))
                    {
                        unlink.Add(id);
                        _changing[id] = now + Confirm;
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
            // a change this class asked for is left alone until the folder shows it, or for long enough that it failed
            foreach (var (id, until) in _changing.ToArray())
                if (now >= until || attached.Contains(id) == linked.Contains(id))
                    _changing.Remove(id);
            _seen.UnionWith(attached);

            bool Busy(Guid id) => _attaching.ContainsKey(id) || _detaching.ContainsKey(id) || _changing.ContainsKey(id);

            foreach (var id in linked)
            {
                if (attached.Contains(id))
                {
                    _goneSince.Remove(id);
                    continue;
                }
                if (Busy(id))
                    continue;
                if (_seen.Contains(id))
                {
                    if (!Lasted(_goneSince, id, now))
                        continue;
                    unlink.Add(id);
                    _seen.Remove(id);
                    _changing[id] = now + Confirm;
                }
                else if (now - _arrived >= Arrival && isKnownObject(id))
                {
                    reattach.Add(id);
                    _attaching[id] = now + Confirm;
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
                _changing[id] = now + Confirm;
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
