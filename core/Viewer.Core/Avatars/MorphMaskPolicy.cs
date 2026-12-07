// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Avatars;

/// <summary>
/// When a newly decoded level of a bake replaces the morph mask the body is drawn with. The official viewer builds the masks again only when the level
/// is at least three levels finer than the last one it used, or is the full picture (onBakedTextureMasksLoaded, llvoavatar.cpp:11335); this follows
/// that rule so a bake that sharpens level by level does not remake the body at every step.
/// </summary>
public static class MorphMaskPolicy
{
    /// <param name="lastLevel">the discard level of the mask in use (null: none yet).</param>
    /// <param name="level">the discard level just decoded (0 is the full picture).</param>
    public static bool ShouldApply(int? lastLevel, int level) => lastLevel is not { } last || level < last - 2 || (level == 0 && last != 0);
}
