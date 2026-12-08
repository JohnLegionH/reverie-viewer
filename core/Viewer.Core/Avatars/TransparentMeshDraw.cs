// SPDX-License-Identifier: LGPL-2.1-only
/**
 * @file llviewerjoint.cpp
 * @brief Implementation of LLViewerJoint class
 *
 * $LicenseInfo:firstyear=2001&license=viewerlgpl$
 * Second Life Viewer Source Code
 * Copyright (C) 2010, Linden Research, Inc.
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation;
 * version 2.1 of the License only.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, write to the Free Software
 * Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301  USA
 *
 * Linden Research, Inc., 945 Battery Street, San Francisco, CA  94111  USA
 * $/LicenseInfo$
 */

/* Adapted 2026 by Legion Builds
 * What changed: the passes a transparent avatar mesh is drawn in are translated to C# data from LLViewerJoint::render
 * (llviewerjoint.cpp:93-138, the pixel limit at :41); which meshes are transparent from LLAvatarAppearance::buildCharacter
 * (llavatarappearance.cpp:222-230); the order of the alpha pass from LLVOAvatar::renderTransparent (llvoavatar.cpp:5383-5430); the
 * cutoff from LLDrawPoolAvatar::sMinimumAlpha (lldrawpoolavatar.cpp:63). */

namespace Viewer.Core.Avatars;

/// <summary>Which faces a pass draws: the back faces are culled (<see cref="Back"/>, the usual), the front faces are culled so that only the inside shows
/// (<see cref="Front"/>), or none are (<see cref="None"/>).</summary>
public enum DrawCull { Back, Front, None }

/// <summary>One pass over a mesh: which faces, and whether it writes colour and depth. Every pass tests depth.</summary>
public readonly record struct DrawPass(DrawCull Cull, bool ColorWrite, bool DepthWrite);

/// <summary>
/// How the official viewer draws the avatar's alpha-blended meshes. The system hair and skirt are marked transparent and drawn in
/// two or three passes by <c>LLViewerJoint::render</c>; the eyelash is not, so it takes the plain draw, which writes depth.
/// </summary>
public static class TransparentMeshDraw
{
    /// <summary>A transparent mesh whose avatar covers more than this many screen pixels is drawn in three passes (llviewerjoint.cpp:41, 64 by 64).</summary>
    public const int ThreePassMinPixelArea = 64 * 64;

    /// <summary>The alpha-blend cutoff the avatar shader discards below (LLDrawPoolAvatar::sMinimumAlpha, lldrawpoolavatar.cpp:63).</summary>
    public const float Cutoff = BakeAlpha.Minimum;

    /// <summary>The order the alpha pass draws the blended meshes in: skirt, eyelash, hair (renderTransparent, llvoavatar.cpp:5383-5430).</summary>
    public static readonly IReadOnlyList<string> AlphaPassOrder = ["skirtMesh", "eyelashMesh", "hairMesh"];

    /// <summary>The meshes the official viewer marks transparent: hair and skirt (llavatarappearance.cpp:222-230).</summary>
    public static bool IsTransparent(string meshType) => meshType is "hairMesh" or "skirtMesh";

    /// <summary>Whether the part on this bake slot is drawn only with a bake of its own: hair and skirt are not drawn in the default skin (the official viewer
    /// draws the hair only when its bake is visible, the skirt only when a skirt is worn and its bake is visible: renderTransparent, llvoavatar.cpp:5383-5430).</summary>
    public static bool SlotNeedsBake(string slot) => slot is "hair" or "skirt";

    /// <summary>The plain draw (llviewerjoint.cpp:134-138): back faces culled, colour and depth written.</summary>
    private static readonly IReadOnlyList<DrawPass> Plain = [new(DrawCull.Back, ColorWrite: true, DepthWrite: true)];

    private static readonly IReadOnlyList<DrawPass> Three =
    [
        new(DrawCull.None, ColorWrite: true, DepthWrite: false),    // colour, no depth write (llviewerjoint.cpp:103-106)
        new(DrawCull.None, ColorWrite: false, DepthWrite: true),    // depth only (:107-110)
        new(DrawCull.None, ColorWrite: true, DepthWrite: false),    // colour again, against the depth just written (:112-117)
    ];

    private static readonly IReadOnlyList<DrawPass> Two =
    [
        new(DrawCull.Front, ColorWrite: true, DepthWrite: false),   // the inside, no depth write (:122-126)
        new(DrawCull.Back, ColorWrite: true, DepthWrite: true),     // the outside, depth written (:128-129)
    ];

    /// <summary>The passes the mesh is drawn in when its avatar covers <paramref name="pixelArea"/> screen pixels (LLViewerJoint::render,
    /// llviewerjoint.cpp:95-137). A mesh that is not transparent, the eyelash among them, is drawn once as a plain shape, depth written.</summary>
    public static IReadOnlyList<DrawPass> Passes(string meshType, double pixelArea) =>
        !IsTransparent(meshType) ? Plain : pixelArea > ThreePassMinPixelArea ? Three : Two;
}