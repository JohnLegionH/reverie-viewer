// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Diagnostics;
using Viewer.Core.Assets;
using Viewer.Core.Protocol;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// <see cref="QuitGate"/>: background work calls into the engine only while the gate is open, closing waits for a call already
/// running, and every gate closed during one quit shares one <see cref="QuitWait"/>.
/// </summary>
public class QuitGateTests
{
    [Fact]
    public void No_call_runs_once_the_gate_is_closed()
    {
        var gate = new QuitGate();
        int calls = 0;
        Assert.True(gate.Run(() => calls++));
        Assert.Equal(0, gate.Close(new QuitWait(QuitWait.Limit)));
        Assert.False(gate.Run(() => calls++));
        Assert.Equal(1, calls);
    }

    /// <summary>A call queued while the gate was open can run on the main thread after the quit; it is skipped then.</summary>
    [Fact]
    public void A_call_made_through_the_gate_before_Close_is_skipped_when_it_runs_after_Close()
    {
        var gate = new QuitGate();
        int calls = 0;
        Action queued = null!;
        Assert.True(gate.Run(() => queued = gate.Guard(() => calls++)));
        queued();                       // runs while the gate is open
        Assert.Equal(1, calls);
        Assert.Equal(0, gate.Close(new QuitWait(QuitWait.Limit)));
        queued();                       // runs after Close
        Assert.Equal(1, calls);
    }

    /// <summary>The veto handlers run on whatever thread submits an action; the notices they raise wait for the main thread's frame.</summary>
    [Fact]
    public void A_post_from_a_pool_thread_runs_only_when_the_main_thread_drains_the_queue()
    {
        var queue = new MainThreadQueue();
        int main = Environment.CurrentManagedThreadId;
        var ranOn = new List<int>();
        Task.Run(() => { queue.Post(() => ranOn.Add(Environment.CurrentManagedThreadId)); queue.Post(() => ranOn.Add(-1)); }).Wait(TimeSpan.FromSeconds(20));
        Assert.Empty(ranOn);            // nothing ran on the pool thread
        Assert.Equal(2, queue.Drain());
        Assert.Equal([main, -1], ranOn);
        Assert.Equal(0, queue.Drain());
    }

    [Fact]
    public void Close_returns_only_after_a_call_already_running_has_finished()
    {
        var gate = new QuitGate();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var call = Task.Run(() => gate.Run(() => { entered.Set(); release.Wait(TimeSpan.FromSeconds(20)); }));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(20)));
        var closing = Task.Run(() => gate.Close(new QuitWait(TimeSpan.FromSeconds(20))));
        // a fixed window, because it proves something does NOT happen: Close has not returned while the call runs
        Assert.False(closing.Wait(TimeSpan.FromMilliseconds(300)), "Close returned while a call was still running");
        release.Set();
        Assert.True(closing.Wait(TimeSpan.FromSeconds(20)), "Close did not return once the call finished");
        Assert.Equal(0, closing.Result);
        Assert.True(call.Wait(TimeSpan.FromSeconds(20)));
    }

    /// <summary>A stuck background call and a stuck texture prepare in the same quit: both waits come out of the one limit, in
    /// either order, so the quit is held for the limit once and not once for each.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_stuck_call_and_a_stuck_texture_prepare_hold_the_quit_for_one_limit_together(bool callsFirst)
    {
        using var inCall = new ManualResetEventSlim();
        using var inPrepare = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var gate = new QuitGate();
        byte[] codestream = LmvTexture.Encode(64, 64, new byte[64 * 64 * 4], false);
        var textures = new TextureSource(new SessionAssets(new SharedAssetStore(), _ => true, (_, _) => Task.FromResult(AssetFetchResult.Ok(codestream))))
        {
            Prepare = _ => { inPrepare.Set(); release.Wait(TimeSpan.FromSeconds(30)); return null; },
        };
        textures.TryGetLevel(Guid.NewGuid(), 0, out _);
        var call = Task.Run(() => gate.Run(() => { inCall.Set(); release.Wait(TimeSpan.FromSeconds(30)); }));
        try
        {
            Assert.True(inCall.Wait(TimeSpan.FromSeconds(20)));
            Assert.True(inPrepare.Wait(TimeSpan.FromSeconds(20)));
            var wait = new QuitWait(QuitWait.Limit);
            textures.Quit = wait;
            var clock = Stopwatch.StartNew();
            if (callsFirst) { gate.Close(wait); textures.Dispose(); }
            else { textures.Dispose(); gate.Close(wait); }
            clock.Stop();
            Assert.Equal(TimeSpan.FromSeconds(2), QuitWait.Limit);
            // it waited for the stuck work (the limit, less a timer tick), and only once: two waits would be 4 s
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(3.5));
        }
        finally
        {
            release.Set();
            call.Wait(TimeSpan.FromSeconds(20));
        }
    }
}
