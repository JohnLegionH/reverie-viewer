// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Net;
using System.Text;
using Viewer.Core.Media.Helper;

namespace Viewer.Core.Tests.Media;

/// <summary>The token the tests of the gate's other rules give their gates, and how their clients present it.</summary>
internal static class TestGate
{
    public const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    public static WebProxy Proxy(SiteGate gate) => new(gate.Proxy) { Credentials = new NetworkCredential("reverie", Token) };

    /// <summary>The header line a request written by hand carries.</summary>
    public static readonly string Header = "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("reverie:" + Token)) + "\r\n";
}
