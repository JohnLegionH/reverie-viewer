// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

public class ParticleTextureAttemptsTests
{
    private static readonly Guid Id = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid Other = Guid.Parse("66666666-7777-4888-8999-aaaaaaaaaaaa");

    [Fact]
    public void An_upload_that_fails_is_not_tried_again_and_is_reported_once()
    {
        int tries = 0;
        var reports = new List<(Guid, string)>();
        var attempts = new ParticleTextureAttempts { Failed = (id, why) => reports.Add((id, why)) };

        for (int frame = 0; frame < 100; frame++)
            Assert.Null(attempts.Upload<object>(Id, () => { tries++; return null; }));

        Assert.Equal(1, tries);
        Assert.Single(reports);
        Assert.True(attempts.GaveUp(Id));
        Assert.Equal(1, attempts.Failures);
    }

    [Fact]
    public void An_upload_that_throws_is_given_up_with_the_reason()
    {
        int tries = 0;
        var reasons = new List<string>();
        var attempts = new ParticleTextureAttempts { Failed = (_, why) => reasons.Add(why) };

        for (int frame = 0; frame < 3; frame++)
            Assert.Null(attempts.Upload<object>(Id, () => { tries++; throw new InvalidOperationException("no"); }));

        Assert.Equal(1, tries);
        Assert.Equal(["InvalidOperationException"], reasons);
    }

    [Fact]
    public void A_texture_given_up_for_want_of_a_picture_is_reported_once()
    {
        int reports = 0;
        var attempts = new ParticleTextureAttempts { Failed = (_, _) => reports++ };

        for (int frame = 0; frame < 100; frame++)
            attempts.GiveUp(Id, "NotFound");

        Assert.Equal(1, reports);
    }

    [Fact]
    public void One_texture_failing_does_not_stop_another()
    {
        var attempts = new ParticleTextureAttempts();
        var made = new object();
        attempts.Upload<object>(Id, () => null);

        Assert.Same(made, attempts.Upload(Other, () => made));
        Assert.False(attempts.GaveUp(Other));
        Assert.Equal(1, attempts.Failures);
    }
}
