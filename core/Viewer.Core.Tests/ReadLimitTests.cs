// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;

namespace Viewer.Core.Tests;

/// <summary>The limit the model-reading tests wait under: a busy machine cannot reach it, and a read that never ends does.</summary>
public class ReadLimitTests
{
    [Fact]
    public void A_read_that_does_not_end_fails_at_the_limit()
    {
        using var gate = new ManualResetEventSlim();
        try
        {
            var failed = Record.Exception(() => ReadLimit.Ends(() => gate.Wait(TimeSpan.FromSeconds(20)), TimeSpan.FromMilliseconds(200)));
            Assert.Contains("the read did not end", failed?.Message ?? "");
        }
        finally { gate.Set(); }
    }

    [Fact]
    public void A_read_that_throws_fails_with_what_it_threw() =>
        Assert.Throws<InvalidOperationException>(() => ReadLimit.Ends(() => { throw new InvalidOperationException(); }));

    [Fact]
    public void The_limit_is_beyond_any_busy_machine() => Assert.True(ReadLimit.Endless >= TimeSpan.FromMinutes(10));
}
