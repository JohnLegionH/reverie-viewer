// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.World;

namespace Viewer.Shell;

/// <summary>Says when the agent is in another region, by either way there: a walk across a border puts another world in place of the
/// current one, and a teleport begins the current world anew. The local numbers of the region left mean other objects from then on.</summary>
public sealed class RegionWatch
{
    private (WorldState? World, int Epoch) _at;

    /// <summary>True once each time the region is not the one of the last call; no world (no session) counts as a region of its own.</summary>
    public bool Moved(WorldState? world)
    {
        (WorldState? World, int Epoch) now = world is null ? default : (world, world.Epoch);
        if (now == _at)
            return false;
        _at = now;
        return true;
    }
}
