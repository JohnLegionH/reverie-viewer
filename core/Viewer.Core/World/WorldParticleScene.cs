// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;

namespace Viewer.Core.World;

/// <summary>
/// What the particle simulation asks of the world, answered from a <see cref="WorldState"/>: where the object that carries a source is and how it is
/// turned, where an object a system names as its target is, and the region's wind. A linked child's place is its root's place plus the root's rotation
/// applied to the child's own (a child's position is local to its root). An attachment, a prim someone sits on, and an object not yet in the world have no
/// place here yet: the source waits for it (see <see cref="ParticleSimulator"/>), and attachments are drawn by a later stage. Places are in the region's axes
/// (x east, y north, z up).
/// </summary>
public sealed class WorldParticleScene(WorldState world) : IParticleScene
{
    /// <summary>The visibility test of a group of particles (the centre and the radius of its box); the host sets it from the camera. Null: every group is visible.</summary>
    public Func<Vector3, float, bool>? GroupVisible { get; set; }

    public bool TryGetSourceFrame(uint localId, out ParticleSourceFrame frame)
    {
        frame = default;
        int epoch = world.Epoch;
        if (world.Object(new ObjectId(epoch, localId)) is not { } o || o.AttachmentPoint is not null)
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
