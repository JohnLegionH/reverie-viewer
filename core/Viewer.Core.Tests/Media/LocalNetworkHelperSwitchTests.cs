// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

extern alias MediaHelperProgram;

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using MediaHelperProgram::Viewer.Core.Media.Helper;
using MediaHelperProgram::Viewer.MediaHelper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// The helper's side of "Allow media from my own network", with no video pack: the gate its engine fetches through, made by the helper's
/// own code, against a real server on loopback. The switch is static in the helper's assembly; only this class touches it in this process.
/// </summary>
public sealed class LocalNetworkHelperSwitchTests : IDisposable
{
    private readonly TcpListener _site = new(IPAddress.Loopback, 0);
    private readonly ConcurrentQueue<GateRefusal> _refused = new();
    private int _connections;

    public LocalNetworkHelperSwitchTests()
    {
        _site.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await _site.AcceptTcpClientAsync();
                    Interlocked.Increment(ref _connections);
                    var stream = client.GetStream();
                    var head = new StringBuilder();
                    var buffer = new byte[1024];
                    int n;
                    while (!head.ToString().Contains("\r\n\r\n") && (n = await stream.ReadAsync(buffer)) > 0) head.Append(Encoding.ASCII.GetString(buffer, 0, n));
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray());
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or System.IO.IOException) { }
        });
    }

    public void Dispose()
    {
        Tell("local 0");
        _site.Stop();
    }

    private const string Token = "9b2d4f6a8c0e1357924680ace13579bdf02468ace13579bdf02468ace13579bd";

    private static void Tell(string line) => LocalNetworkSwitch.Told(HelperWire.Parse(line)!);

    private SiteGate NewGate()
    {
        Tell("token " + Token);
        return MakeGate();
    }

    private SiteGate MakeGate() => LocalNetworkSwitch.NewGate(_ => true, _ => { }, (_, why) => _refused.Enqueue(why), testRoots: null, judgeType: false);

    /// <summary>One GET for the loopback site through the gate, as the engine sends it; the status of the answer.</summary>
    private int Fetch(SiteGate gate, bool withToken = true)
    {
        string credentials = withToken ? "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("reverie:" + Token)) + "\r\n" : "";
        using var engine = new TcpClient();
        engine.Connect(IPAddress.Loopback, gate.Proxy.Port);
        engine.ReceiveTimeout = 15000;
        var stream = engine.GetStream();
        int port = ((IPEndPoint)_site.LocalEndpoint).Port;
        stream.Write(Encoding.ASCII.GetBytes($"GET http://127.0.0.1:{port}/clip.mp4 HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n{credentials}\r\n"));
        using var reader = new System.IO.StreamReader(stream, Encoding.ASCII);
        string? status = reader.ReadLine();
        Assert.NotNull(status);
        return int.Parse(status!.Split(' ')[1]);
    }

    [Fact]
    public void A_helper_that_has_been_told_nothing_refuses_and_connects_to_nothing()
    {
        using var gate = NewGate();
        Assert.Equal(403, Fetch(gate));
        Assert.Equal([GateRefusal.LocalAddress], _refused);
        Assert.Equal(0, Volatile.Read(ref _connections));
    }

    [Fact]
    public void A_gate_of_the_helper_refuses_a_request_without_the_token_it_was_handed()
    {
        Tell("local 1");
        using var gate = NewGate();
        Assert.Equal(407, Fetch(gate, withToken: false));
        Assert.Equal(0, Volatile.Read(ref _connections));
        Assert.Equal(200, Fetch(gate));
    }

    [Fact]
    public void Told_local_1_the_same_gate_fetches_the_address()
    {
        using var gate = NewGate();
        Tell("local 1");
        Assert.Equal(200, Fetch(gate));
        Assert.Empty(_refused);
        Assert.Equal(1, Volatile.Read(ref _connections));
    }

    [Fact]
    public void Told_local_0_again_the_same_gate_refuses_the_next_request()
    {
        using var gate = NewGate();
        Tell("local 1");
        Assert.Equal(200, Fetch(gate));
        Tell("local 0");
        Assert.Equal(403, Fetch(gate));
        Assert.Equal([GateRefusal.LocalAddress], _refused);
        Assert.Equal(1, Volatile.Read(ref _connections));
    }

    // The engine's session needs libvlc from the pack and the command loop is the program's top level, so their two calls are read from the source.
    [Fact]
    public void The_engine_takes_its_gate_from_the_switch_and_the_command_loop_tells_the_switch()
    {
        string helper = Path.Combine(TestPaths.RepoRoot, "host", "Viewer.MediaHelper");
        string engine = File.ReadAllText(Path.Combine(helper, "VlcEngine.cs"));
        Assert.Matches(new Regex(@"\n\s*_sites = LocalNetworkSwitch\.NewGate\("), engine);
        Assert.DoesNotContain("new SiteGate(", engine);
        Assert.DoesNotContain("allowLocal:", engine);
        string program = File.ReadAllText(Path.Combine(helper, "Program.cs"));
        Assert.Matches(new Regex(@"case ""local"":\s*\n(\s*//[^\n]*\n)*\s*LocalNetworkSwitch\.Told\(command\);\s*\n\s*break;"), program);
    }
}
