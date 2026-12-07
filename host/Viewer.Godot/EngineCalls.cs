// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

/// <summary>How the panels' background work hands its result to the main thread. Making the deferred call is itself a call into
/// the engine, so it goes through a <see cref="QuitGate"/> the viewer closes before it tears down: work that finishes after
/// that is dropped.</summary>
internal static class EngineCalls
{
    private static readonly QuitGate Gate = new();

    /// <summary>Runs <paramref name="action"/> on the main thread later; from any thread. Nothing happens once the gate is closed, and
    /// an action still queued when it closes is skipped when it comes up.</summary>
    /// <returns>False when the gate was closed and the action will never run.</returns>
    public static bool Post(Action action) => Gate.Run(() => Callable.From(Gate.Guard(action)).CallDeferred());

    /// <summary>Quit: no further post is made, and one already being made is waited for.</summary>
    public static int Close(QuitWait wait) => Gate.Close(wait);
}
