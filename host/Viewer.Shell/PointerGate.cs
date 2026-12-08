// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>
/// The one way to the engine for anything that hides, holds, confines or moves the system pointer. A test viewer records each
/// request and passes none on: the engine clips and moves the real pointer without looking at whether its window has the focus,
/// so a scripted press would otherwise take the pointer of whoever is using the computer. Any other viewer passes each on.
/// </summary>
public sealed class PointerGate(bool testViewer, Action<bool> setCaptured, Action<float, float> warp)
{
    public bool TestViewer { get; } = testViewer;

    /// <summary>Told of each request, with whether it reached the engine.</summary>
    public Action<string, bool>? Requested { get; set; }

    public void SetCaptured(bool captured)
    {
        if (!TestViewer) setCaptured(captured);
        Requested?.Invoke(captured ? "capture" : "release", !TestViewer);
    }

    public void Warp(float x, float y)
    {
        if (!TestViewer) warp(x, y);
        Requested?.Invoke("warp", !TestViewer);
    }

    /// <summary>The engine's number box captures the pointer by itself when the left button is dragged on it, in its own code, where
    /// no request comes through here. True: the host must take that motion before the box sees it.</summary>
    public bool TakesNumberBoxDrag(bool motion, bool leftHeld)
    {
        if (!TestViewer || !motion || !leftHeld) return false;
        Requested?.Invoke("number-box-drag", false);
        return true;
    }

    /// <summary>A development build, and any run of the test harness.</summary>
    public static bool IsTestViewer(bool developmentBuild, IEnumerable<string> userArguments) =>
        developmentBuild || userArguments.Any(a => a == "--test-render" || a.StartsWith("--s1-", StringComparison.Ordinal) || a.StartsWith("--nv-test-window=", StringComparison.Ordinal));
}
