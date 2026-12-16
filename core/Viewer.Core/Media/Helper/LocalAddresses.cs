// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Net;
using System.Net.Sockets;

namespace Viewer.Core.Media.Helper;

/// <summary>
/// Which network addresses lead to the person's own network rather than to the public internet, IPv4 and IPv6: loopback, private (RFC 1918 and
/// unique local), link-local, carrier-grade shared space (100.64.0.0/10), the unspecified address, the benchmarking and protocol-assignment
/// blocks, multicast, and the reserved and broadcast space at the top of IPv4. An IPv6 address that carries an IPv4 one (IPv4-mapped, NAT64
/// 64:ff9b::/96, 6to4 2002::/16) is judged by the IPv4 address inside it. The documentation blocks (192.0.2.0/24, 2001:db8::/32) are not the
/// person's network and are not listed. This is the one classifier: a video or music address that leads to one of these is refused unless the
/// person has switched on "Allow media from my own network", and the strict mode of <c>OutboundPolicy</c> refuses the same addresses.
/// </summary>
public static class LocalAddresses
{
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork) return IsLocalV4(b[0], b[1], b[2]);
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return true;   // an address of a kind this does not know is not vouched for
        // 64:ff9b::/96 (NAT64) carries an IPv4 address in its last four bytes: the one inside is judged (the prefix itself sits in ::/8, which is local)
        if (b[0] == 0 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4..12].All(x => x == 0)) return IsLocalV4(b[12], b[13], b[14]);
        if (b[0] == 0) return true;                                // ::/8: unspecified, loopback and the old IPv4-compatible form
        if ((b[0] & 0xFE) == 0xFC) return true;                    // fc00::/7 unique local
        if (b[0] == 0xFE && (b[1] & 0x80) != 0) return true;       // fe80::/10 link-local and fec0::/10 site-local
        if (b[0] == 0xFF) return true;                             // ff00::/8 multicast
        // 6to4 (2002::/16) carries an IPv4 address in bytes 2 to 5
        if (b[0] == 0x20 && b[1] == 0x02) return IsLocalV4(b[2], b[3], b[4]);
        return false;
    }

    /// <summary>
    /// Whether an address says by itself, with nothing looked up, that it leads to the person's own network: its host is numbers that
    /// <see cref="IsLocal"/> calls local, or it is localhost or a name under it (RFC 6761 section 6.3). False for every other name: where those lead is
    /// known only once they are looked up.
    /// </summary>
    public static bool NamesOwnNetwork(Uri address, Func<IPAddress, bool>? isLocal = null)
    {
        if (address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
            return IPAddress.TryParse(address.IdnHost, out var ip) && (isLocal ?? IsLocal)(ip);
        string name = address.IdnHost.TrimEnd('.');
        return name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLocalV4(byte a, byte b, byte c) =>
        a == 0 || a == 10 || a == 127 || a >= 224
        || a == 100 && b is >= 64 and <= 127
        || a == 169 && b == 254
        || a == 172 && b is >= 16 and <= 31
        || a == 192 && (b == 168 || b == 0 && c == 0)
        || a == 198 && b is 18 or 19;
}
