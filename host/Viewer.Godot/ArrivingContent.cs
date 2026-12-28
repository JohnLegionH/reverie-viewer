// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Godot;

/// <summary>A window's content whose details can come after the window has opened. While they are on the way the window is not
/// sized down to the little it holds, only to grow again when they are there.</summary>
public interface IArrivingContent
{
    bool Arriving { get; }
}
