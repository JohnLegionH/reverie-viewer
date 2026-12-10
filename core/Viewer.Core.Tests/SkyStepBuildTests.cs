// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.IO;
using System.Linq;
using System.Threading;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A day-cycle step of the sky must not build the sky's tables on the thread that draws.</summary>
public class SkyStepBuildTests
{
    [Fact]
    public void Ten_day_steps_build_nothing_on_the_asking_thread()
    {
        var step = new SkyStepBuild<int>();
        int asking = Environment.CurrentManagedThreadId, onAsking = 0, taken = 0;
        for (int i = 0; i < 10; i++)
        {
            int n = i;
            step.Start(() => { if (Environment.CurrentManagedThreadId == asking) Interlocked.Increment(ref onAsking); return n; });
            int got = -1;
            Assert.True(SpinWait.SpinUntil(() => step.TryTake(out got), TimeSpan.FromSeconds(30)));
            Assert.Equal(n, got);
            taken++;
        }
        Assert.Equal(10, taken);
        Assert.Equal(0, onAsking);
    }

    [Fact]
    public void Nothing_is_built_or_taken_until_the_worker_runs_and_a_failed_build_throws_on_the_taker()
    {
        Action? queued = null;
        var step = new SkyStepBuild<int>(work => queued = work);
        int built = 0;
        step.Start(() => ++built);
        Assert.True(step.Pending);
        Assert.False(step.TryTake(out _));
        Assert.Equal(0, built);
        queued!();
        Assert.True(step.TryTake(out int got));
        Assert.Equal(1, got);
        step.Start(() => throw new InvalidOperationException("no sky"));
        queued!();
        Assert.Throws<InvalidOperationException>(() => step.TryTake(out _));
    }

    [Fact]
    public void A_cancelled_build_is_never_taken()
    {
        var step = new SkyStepBuild<int>(work => work());
        step.Start(() => 1);
        step.Cancel();
        Assert.False(step.Pending);
        Assert.False(step.TryTake(out _));
    }

    [Fact]
    public void The_tables_built_for_a_step_are_the_sky_and_cloud_profiles()
    {
        var f = RegionEnvironment.Default.Sky[0];
        var t = SkyTables.Build(f, hdr: false, clouds: true, world: null);
        int texels = SkyLighting.DomeElevations * SkyLighting.DomeAzimuths;
        var dome = SkyLighting.DomeProfile(f);
        Assert.Equal(texels * 16, t.Dome.Length);
        Assert.Equal(dome[texels / 2].X, BitConverter.ToSingle(t.Dome, texels / 2 * 16));
        var terms = CloudLighting.VertexTerms(f, SkyLighting.DomeElevation(0, SkyLighting.DomeElevations), SkyLighting.DomeAzimuth(0, SkyLighting.DomeAzimuths));
        Assert.Equal(terms.Sun.X, BitConverter.ToSingle(t.CloudSun!, 0));
        Assert.Equal(terms.Ambient.X, BitConverter.ToSingle(t.CloudAmbient!, 0));
        Assert.Null(t.ProbeAtlas);
        Assert.Null(SkyTables.Build(f, hdr: false, clouds: false, world: null).CloudSun);
    }

    [Fact]
    public void The_presenter_sends_a_day_step_to_the_background_build()
    {
        string host = Path.Combine(Root(), "host", "Viewer.Godot", "Presentation");
        string presenter = File.ReadAllText(Path.Combine(host, "WorldPresenter.cs"));
        string layer = File.ReadAllText(Path.Combine(host, "EnvironmentLayer.cs"));
        Assert.Contains("_environment.StartStep(", presenter);
        Assert.Contains("_environment.TryApplyStep(", presenter);
        Assert.Contains("_step.Start(() => SkyTables.Build(", layer);   // built on the worker, not before it is handed over
        // the tables are made in one place, the core's, whether on the drawing thread or off it
        Assert.DoesNotContain("SkyLighting.DomeProfile(", layer);
        Assert.DoesNotContain("SkyLighting.DomeProfileHdr(", layer);
        Assert.DoesNotContain("CloudLighting.VertexTerms(", layer);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Viewer.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
