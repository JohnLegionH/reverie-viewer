// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;

namespace Viewer.Core.World;

/// <summary>
/// What the particle simulation asks of the world, answered from a <see cref="WorldState"/>: where the object that carries a source is and how it is
/// turned, where an object a system names as its target is, and the region's wind. A linked child's place is its root's place plus the root's rotation
/// applied to the child's own (a child's position is local to its root). A worn object, and a child of one, sits in the frame of its attachment point as the
/// wearer is posed now (<see cref="AttachmentPoints"/>, as the prim layer places it). A prim someone sits on, an object not yet in the world, and a worn object
/// whose wearer is not drawn have no place: the source waits for it (see <see cref="ParticleSimulator"/>). Places are in the region's axes
/// (x east, y north, z up).
/// </summary>
public sealed class WorldParticleScene(WorldState world) : IParticleScene
{
    /// <summary>Where an attachment point is now: the avatar with this local id, the attachment point id; the point's frame in the region's axes (row vectors, metres). False while the avatar is not drawn or the skeleton lacks the point.</summary>
    public delegate bool AttachmentPointFrame(uint wearerLocalId, int attachmentPointId, out Matrix4x4 world);

    /// <summary>The host's answer for where a worn object's attachment point is; null: no attachment has a place (its source waits).</summary>
    public AttachmentPointFrame? AttachmentPoints { get; set; }

    /// <summary>The visibility test of a group of particles (the centre and the radius of its box); the host sets it from the camera. Null: every group is visible.</summary>
    public Func<Vector3, float, bool>? GroupVisible { get; set; }

    public bool TryGetSourceFrame(uint localId, out ParticleSourceFrame frame)
    {
        frame = default;
        int epoch = world.Epoch;
        var id = new ObjectId(epoch, localId);
        if (world.Object(id) is not { } o)
            return false;
        if (world.Attachment(id) is { } worn)
            return TryWornFrame(worn, out frame);
        if (o.AttachmentPoint is not null)
            return false;
        if (o.ParentLocalId == 0)
        {
            frame = new ParticleSourceFrame(o.Position, o.Rotation, false);
            return true;
        }
        // a prim someone sits on has an avatar for a parent; its place needs the avatar's, which this does not know
        if (world.Object(new ObjectId(epoch, o.ParentLocalId)) is not { } root || root.AttachmentPoint is not null || root.ParentLocalId != 0)
            return false;
        frame = new ParticleSourceFrame(root.Position + Vector3.Transform(o.Position, root.Rotation), Quaternion.Normalize(root.Rotation * o.Rotation), false);
        return true;
    }

    /// <summary>A worn object's place: its own offset and rotation in the attachment point's frame, then the point's frame as the wearer is posed now (the way the prim layer places it).</summary>
    private bool TryWornFrame(AttachedPlacement worn, out ParticleSourceFrame frame)
    {
        frame = default;
        if (AttachmentPoints is not { } points || !points(worn.WearerLocalId, worn.Point, out var point))
            return false;
        var placed = Viewer.Core.Avatars.AttachmentPlacement.ObjectInPoint(worn.Position, worn.Rotation) * point;
        Quaternion rotation;
        if (Matrix4x4.Decompose(placed, out _, out var decomposed, out _))
            rotation = decomposed;
        else
        {
            // a skew the decomposition refuses: the rotation of the matrix's three axes, each taken at unit length
            var x = Vector3.Normalize(new Vector3(placed.M11, placed.M12, placed.M13));
            var y = Vector3.Normalize(new Vector3(placed.M21, placed.M22, placed.M23));
            var z = Vector3.Normalize(new Vector3(placed.M31, placed.M32, placed.M33));
            rotation = Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
        }
        frame = new ParticleSourceFrame(placed.Translation, Quaternion.Normalize(rotation), false);
        return true;
    }

    public bool TryGetObjectPosition(Guid id, out Vector3 position)
    {
        if (world.ObjectByFullId(id) is { } o && TryGetSourceFrame(o.Id.LocalId, out var frame))
        {
            position = frame.Position;
            return true;
        }
        if (world.AvatarByAgentId(id) is { } a)
        {
            position = a.Position;
            return true;
        }
        position = default;
        return false;
    }

    public Vector3 GetWind(ulong regionKey, Vector3 positionAgent)
    {
        if (world.Wind is not { } wind || world.Region is not { } region)
            return Vector3.Zero;
        return wind.At(positionAgent.X, positionAgent.Y, region.SizeX, region.SizeY);
    }

    public bool IsGroupVisible(Vector3 center, float radius) => GroupVisible?.Invoke(center, radius) ?? true;
}
