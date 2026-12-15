// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.MediaHelper;

/// <summary>What the helper accepts on its command line. The viewer starts it with no arguments at all.</summary>
public static class HelperOptions
{
    /// <summary>
    /// Why the arguments are refused, or null when they are accepted. A release build accepts none: it does not even know the names of the
    /// switches a test build takes, so no string of them is in the program that ships.
    /// </summary>
    public static string? Refusal(string[] args, bool testBuild)
    {
        if (args.Length == 0) return null;
#if DEBUG
        if (testBuild)
        {
            // a test build: one more trusted root named by a file, and a switch that keeps the helper on after its input ends
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--ignore-input-end") continue;
                if (args[i] == "--test-trust-root" && i + 1 < args.Length) { i++; continue; }
                return "the media helper does not take the argument " + args[i];
            }
            return null;
        }
#endif
        return "the media helper takes no arguments";
    }
}
