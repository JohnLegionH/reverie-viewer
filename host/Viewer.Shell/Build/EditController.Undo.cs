// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Building;
using Viewer.Core.Interaction;
using Viewer.Core.World;

namespace Viewer.Shell.Build;

/// <summary>
/// What Ctrl+Z steps back through. A region keeps only an object's place, turn and size for its own Undo, so for every other change the
/// Build window sends, the value the object had is kept here and sent again. Changes sent close together (one button press, one color
/// drag) are one step. A step for an object that is not selected waits; with no step for the selection the region is asked, as before.
/// </summary>
public sealed partial class EditController
{
    private const int UndoDepth = 64;
    private const long OneActionMs = 250;

    /// <param name="Back">The messages that put the old values back; empty for a change the region's own Undo takes back.</param>
    private sealed class Step
    {
        // each object the step names, by the local id its messages carry and the id that stays its own: a local id is only the region's
        public readonly Dictionary<uint, Guid> Objects = new();
        public readonly HashSet<Guid> Roots = new();
        public readonly List<ActionIntent> Back = new(), Forward = new();
        public bool Region;
        public long At;
    }

    private readonly List<Step> _done = new(), _undone = new();

    private void Record(ActionIntent sent, IReadOnlyList<ActionIntent>? back, IReadOnlyList<uint> locals)
    {
        bool region = sent is UpdateObjectIntent or MoveLinksetsIntent;
        if (!region && back is not { Count: > 0 })
            return;
        long now = _clock();
        var step = _done.Count > 0 && now - _done[^1].At <= OneActionMs ? _done[^1] : null;
        if (step is null)
        {
            _done.Add(step = new Step());
            if (_done.Count > UndoDepth)
                _done.RemoveAt(0);
        }
        step.At = now;
        foreach (var local in locals)
            if (Find(local) is { } o && Find(RootOf(local)) is { } root)
            {
                step.Objects[local] = o.FullId;
                step.Roots.Add(root.FullId);
            }
        if (region)
            step.Region = true;
        else
        {
            step.Back.AddRange(back!);
            step.Forward.Add(sent);
        }
        _undone.Clear();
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
            case UpdateObjectIntent u:
                return ([u.LocalId], null);
            case MoveLinksetsIntent m:
                return ([.. m.Moves.Select(x => x.LocalId)], null);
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
