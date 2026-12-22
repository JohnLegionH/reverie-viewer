// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Building;
using Viewer.Core.Interaction;
using Viewer.Core.World;

namespace Viewer.Shell.Build;

/// <summary>
/// What Ctrl+Z steps back through. For every change the Build window sends, place, turn and size among them, the value the object had is
/// kept here and sent again. Stock OpenSim's own undo is not used for these: it keeps no state for a second change of size or turn at one
/// place (UndoState.Compare), so one step back would skip a change. One finished edit is one step, however soon the next follows; the messages
/// of one call, of one held press (a color drag, a held spinner) or of one handle drag are one step. A step for an object that is not selected waits. The region is asked only about an object the
/// window has kept no step for: its undo of any other would take back a value the window itself sent again.
/// </summary>
public sealed partial class EditController
{
    private const int UndoDepth = 64;
    /// <summary>The number of the press being held (a mouse button or an arrow key on a spinner), 0 when none. Each press has its own.</summary>
    public Func<long>? HeldPress { get; set; }

    private sealed class Step
    {
        // each object the step names, by the local id its messages carry and the id that stays its own: a local id is only the region's
        public readonly Dictionary<uint, Guid> Objects = new();
        public readonly HashSet<Guid> Roots = new();
        public readonly List<ActionIntent> Back = new(), Forward = new();
        public long Action;   // what a later message must share to join this step, 0 nothing
    }

    private readonly List<Step> _done = new(), _undone = new();

    private Step? _dragStep;   // the step the handle drag under way adds to
    private long _calls;       // counts the outermost calls that send several messages
    private int _inCall;

    /// <summary>Everything sent until this is disposed is one step, unless a press is held, which makes its own.</summary>
    public IDisposable OneAction()
    {
        if (_inCall++ == 0)
            _calls++;
        return new EndOfCall(this);
    }

    private sealed class EndOfCall(EditController owner) : IDisposable
    {
        public void Dispose() => owner._inCall--;
    }

    // every object a step was ever kept for, and its linkset's root: the region's undo and redo are not asked about these again
    private readonly HashSet<Guid> _kept = new();

    private void Record(ActionIntent sent, IReadOnlyList<ActionIntent>? back, IReadOnlyList<uint> locals)
    {
        if (back is not { Count: > 0 })
            return;
        long press = HeldPress?.Invoke() ?? 0;
        long action = press != 0 ? press : _inCall > 0 ? -_calls : 0;   // presses count up from 1, calls down from -1
        var step = _manip is not null && _dragStep is not null && _done.Contains(_dragStep) ? _dragStep
            : action != 0 && _done.Count > 0 && _done[^1].Action == action ? _done[^1] : null;
        if (step is null)
        {
            _done.Add(step = new Step());
            if (_done.Count > UndoDepth)
                _done.RemoveAt(0);
        }
        if (_manip is not null)
            _dragStep = step;
        step.Action = action;
        foreach (var local in locals)
            if (Find(local) is { } o && Find(RootOf(local)) is { } root)
            {
                step.Objects[local] = o.FullId;
                step.Roots.Add(root.FullId);
                _kept.Add(o.FullId);
                _kept.Add(root.FullId);
            }
        foreach (var b in back)
            Keep(step.Back, b, oldest: true);
        Keep(step.Forward, sent, oldest: false);
        _undone.Clear();
    }

    /// <summary>Adds a message to a step's list. Places, turns and sizes of one object are kept as one message: the oldest value of each
    /// to go back to, the newest to go forward to, so a long drag is not replayed message by message.</summary>
    private static void Keep(List<ActionIntent> list, ActionIntent intent, bool oldest)
    {
        if (intent is UpdateObjectIntent u)
        {
            int at = list.FindIndex(i => i is UpdateObjectIntent x && x.LocalId == u.LocalId && x.Linkset == u.Linkset);
            if (at >= 0)
            {
                var had = (UpdateObjectIntent)list[at];
                var (first, then) = oldest ? (had, u) : (u, had);
                list[at] = first with { Position = first.Position ?? then.Position, Rotation = first.Rotation ?? then.Rotation,
                    Scale = first.Scale ?? then.Scale, Uniform = had.Uniform || u.Uniform };
                return;
            }
        }
        list.Add(intent);
    }

    private Step? Take(List<Step> from)
    {
        var selected = _selection.Select(l => Find(RootOf(l))?.FullId ?? Guid.Empty).ToHashSet();
        int at = from.FindLastIndex(s => s.Roots.Overlaps(selected) && s.Objects.All(o => Find(o.Key)?.FullId == o.Value));
        if (at < 0)
            return null;
        var step = from[at];
        from.RemoveAt(at);
        return step;
    }

    /// <summary>The region sends no properties back after a rename, so what the window shows follows the message sent.</summary>
    private void Shown(ActionIntent sent)
    {
        if (sent is SetObjectNameIntent n && PropertiesOf(n.LocalId) is { } named)
            _properties[named.ObjectId] = named with { Name = n.Name };
        else if (sent is SetObjectDescriptionIntent d && PropertiesOf(d.LocalId) is { } described)
            _properties[described.ObjectId] = described with { Description = d.Description };
    }

    /// <summary>The local ids a change names, and the messages that would put back what those objects have now.</summary>
    private (IReadOnlyList<uint> Locals, IReadOnlyList<ActionIntent>? Back) Before(ActionIntent intent)
    {
        switch (intent)
        {
            case UpdateObjectIntent u when Find(u.LocalId) is { } o:
                return ([u.LocalId], [u with { Position = u.Position is null ? null : o.Position,
                    Rotation = u.Rotation is null ? null : o.Rotation, Scale = u.Scale is null ? null : o.Scale }]);
            case MoveLinksetsIntent m:
                return ([.. m.Moves.Select(x => x.LocalId)], [.. m.Moves.Where(x => Find(x.LocalId) is not null)
                    .Select(x => new UpdateObjectIntent(x.LocalId, Find(x.LocalId)!.Position, null, null, true))]);
            case SetObjectFlagsIntent f when Find(f.LocalId) is { } o:
            {
                uint flags = o.Interaction?.Flags ?? 0;
                return ([f.LocalId], [new SetObjectFlagsIntent(f.LocalId, (flags & ObjectFlagBits.Physics) != 0,
                    (flags & ObjectFlagBits.TemporaryOnRez) != 0, (flags & ObjectFlagBits.Phantom) != 0)]);
            }
            case SetObjectNameIntent n when PropertiesOf(n.LocalId) is { } p:
                return ([n.LocalId], [new SetObjectNameIntent(n.LocalId, p.Name)]);
            case SetObjectDescriptionIntent d when PropertiesOf(d.LocalId) is { } p:
                return ([d.LocalId], [new SetObjectDescriptionIntent(d.LocalId, p.Description)]);
            case SetObjectPermissionsIntent s:
            {
                var had = s.LocalIds.Where(l => PropertiesOf(l) is not null).GroupBy(l =>
                {
                    var p = PropertiesOf(l)!;
                    // the region sends no group mask, so a group change came from a box that showed the other state
                    return s.Field == 4 ? !s.Set : ((s.Field switch { 2 => p.OwnerMask, 8 => p.EveryoneMask, _ => p.NextOwnerMask }) & s.Mask) != 0;
                });
                return (s.LocalIds, [.. had.Where(g => g.Key != s.Set).Select(g => new SetObjectPermissionsIntent([.. g], s.Field, g.Key, s.Mask))]);
            }
            case SetObjectLockedIntent k:
                return (k.LocalIds, [.. k.LocalIds.GroupBy(l => Access(l).Locked).Where(g => g.Key != k.Locked).Select(g => new SetObjectLockedIntent([.. g], g.Key))]);
            case SetObjectShapeIntent s when Find(s.LocalId) is { Shape: { } shape }:
                return ([s.LocalId], [new SetObjectShapeIntent(s.LocalId, ShapeRules.Encode(shape))]);
            case SetObjectFacesIntent f when Find(f.LocalId) is { } o:
                return ([f.LocalId], [new SetObjectFacesIntent(f.LocalId, [.. f.Faces.Select(e => new FaceEdit(e.Face, FaceRules.Settings(o, e.Face)))])]);
            case SetFaceMaterialIntent m when Find(m.LocalId) is { } o:
            {
                var old = m.Faces.GroupBy(face => (Id: o.Materials?[face].RenderMaterialId ?? Guid.Empty, Override: o.MaterialOverrides?[face]));
                return ([m.LocalId], [.. old.Select(g => new SetFaceMaterialIntent(m.ObjectId, m.LocalId, [.. g], g.Key.Id,
                    g.Key.Override ?? (m.OverrideJson is null ? null : FaceRules.TransformOverrideJson(Viewer.Core.World.TextureTransform.Identity))))]);
            }
            case SetFlexibleIntent x when Find(x.LocalId) is { } o:
                return ([x.LocalId], [new SetFlexibleIntent(x.LocalId, o.Flexible)]);
            case SetLightIntent x when Features(x.LocalId) is { } now:
                return ([x.LocalId], [new SetLightIntent(x.LocalId, now.Light, now.Projector)]);
            case SetPhysicsIntent x when Find(x.LocalId) is { } o:
                return ([x.LocalId], [x with { Physics = _physics.TryGetValue(o.FullId, out var physics) ? physics : PhysicsParams.Default }]);
            case SetObjectMaterialIntent x when Find(x.LocalId) is { } o:
                return ([x.LocalId], [new SetObjectMaterialIntent(x.LocalId, (byte)o.Material)]);
            case SetClickActionIntent c:
                return (c.LocalIds, [.. c.LocalIds.GroupBy(l => _clickAsked.TryGetValue(l, out var asked) ? asked : Find(l)?.Interaction?.ClickAction ?? (byte)0)
                    .Select(g => new SetClickActionIntent([.. g], g.Key))]);
            case SetObjectSaleIntent s:
                return (s.Roots, [.. s.Roots.Where(l => PropertiesOf(l) is not null).Select(l => PropertiesOf(l)! is var sold
                    ? new SetObjectSaleIntent([l], sold.ForSale ? sold.SaleType : (byte)0, sold.SalePrice) : null!)]);
            default:
                return ([], null);
        }
    }

    /// <summary>Sends a step's messages again, keeping what the window shows in step with them.</summary>
    private bool Replay(IEnumerable<ActionIntent> intents)
    {
        bool any = false;
        foreach (var i in intents)
        {
            if (i is SetClickActionIntent c)
                foreach (var l in c.LocalIds)
                    _clickAsked[l] = c.Action;
            if (_submit(i).Status == ActionStatus.Sent)
            {
                Shown(i);
                any = true;
            }
        }
        return any;
    }

    /// <summary>A texture or material dragged from the inventory onto an object in the world: the face under the pointer, or with
    /// <paramref name="allFaces"/> every face of that prim. Only an object that may be modified takes it.</summary>
    public bool DropFaceAsset(PickResult pick, bool material, Guid asset, bool allFaces)
    {
        if (asset == Guid.Empty || pick.Kind != PickKind.Object || pick.Hit is not { } hit || hit.Face < 0
            || Find(hit.Id.LocalId) is not { } o || !Access(o.Id.LocalId).CanReshape)
            return false;
        int[] faces = allFaces ? [.. Enumerable.Range(0, FaceCount(o))] : [hit.Face];
        if (faces.Length == 0)
            return false;
        bool sent = material
            ? Send(new SetFaceMaterialIntent(o.FullId, o.Id.LocalId, faces, asset, null))
            : SendFaces(new SetObjectFacesIntent(o.Id.LocalId, [.. faces.Select(f => new FaceEdit(f, FaceRules.Settings(o, f) with { TextureId = asset }))]));
        if (sent)
            Changed?.Invoke();
        return sent;
    }
}
