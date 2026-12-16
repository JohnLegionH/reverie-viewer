// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Security.Cryptography.X509Certificates;
using Viewer.Core.Media.Helper;

namespace Viewer.MediaHelper;

/// <summary>
/// The helper's copy of the viewer's "Allow media from my own network" switch: set by the "local" command, off until one arrives, and
/// read by every gate made here for every request, and while a gate plays from such an address, so switching it off stops that video.
/// It also holds the session's token, set by the "token" command, which every gate made here asks of its requests.
/// </summary>
public static class LocalNetworkSwitch
{
    private static volatile bool _allow;
    // until the viewer hands one over, a token nobody else knows: no gate of this process is ever without one
    private static volatile string _token = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    public static void Told(HelperCommand command)
    {
        if (command.Verb == "token") _token = command.Map;
        else _allow = command.Map == "1";
    }

    public static SiteGate NewGate(Func<string, bool> allowed, Action<Uri> blocked, Action<Uri, GateRefusal> refused, X509Certificate2Collection? testRoots, bool judgeType) =>
        new(allowed, blocked, refused: refused, testRoots: testRoots, judgeType: judgeType, allowLocal: () => _allow, token: _token);
}
