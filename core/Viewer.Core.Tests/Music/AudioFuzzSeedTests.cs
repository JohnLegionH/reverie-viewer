// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;

namespace Viewer.Core.Tests.Music;

/// <summary>
/// The seed files of the audio fuzz targets, made here from our own test tones and from frames built in code, and each decoded in the probe.
/// With NV_AUDIO_SEEDS_DIR set the seeds are written there, for <c>audio-fuzz --sources</c>.
/// </summary>
public sealed class AudioFuzzSeedTests
{
    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static IEnumerable<(string Name, byte[] Bytes)> Seeds()
    {
        foreach (var name in new[] { "tone.mp3", "tone-stereo.mp3", "tone.aac", "tone.ogg" })
            yield return (name, TestRadioServer.Data(name));
        yield return ("silence.mp3", HostileStreamTests.SilentMp3());
        // an ID3v2 tag of 16 bytes before the frames
        yield return ("tagged.mp3", Join([(byte)'I', (byte)'D', (byte)'3', 4, 0, 0, 0, 0, 0, 16], new byte[16], HostileStreamTests.SilentMp3()));
        yield return ("chained.ogg", Join(TestRadioServer.Data("tone.ogg"), TestRadioServer.Data("tone.ogg")));
    }

    /// <summary>Found by the fuzz target: a damaged Vorbis stream the decoder loops on, inside one read, without reading or allocating.</summary>
    [Fact]
    public void A_stream_the_vorbis_decoder_loops_on_is_stopped_by_the_step_limit()
    {
        var (exit, output) = ChildProcess.Run(ChildProcess.DotnetHost,
            new[] { Probe(), "audio-play", Path.Combine(AppContext.BaseDirectory, "Music", "Data", "loop-vorbis.ogg") }, TimeSpan.FromMinutes(2));
        Assert.True(exit == 0, output);
        Assert.Contains("PLAY Failed a decoding step took too long", output);
    }

    /// <summary>The probe's own executable is what <c>dotnet run</c> starts; the driver's children must run their cases from there too.</summary>
    [Fact]
    public void The_fuzz_driver_started_as_its_own_executable_runs_cases()
    {
        var (exit, output) = Drive("5");
        Assert.DoesNotContain("HIT crash", output);
        Assert.DoesNotContain("\"cases\": 0,", output);
        Assert.True(exit == 0, output);
    }

    [Fact]
    public void A_fuzz_run_that_runs_no_case_fails()
    {
        var (exit, output) = Drive("0");
        Assert.Contains("\"cases\": 0,", output);
        Assert.True(exit != 0, output);
    }

    private static (int Exit, string Output) Drive(string seconds)
    {
        string executable = Path.ChangeExtension(Probe(), OperatingSystem.IsWindows() ? ".exe" : null);
        var work = Directory.CreateTempSubdirectory("audio-fuzz-").FullName;
        return ChildProcess.Run(executable, new[] { "audio-fuzz", "--format", "mp3", "--sources", Path.Combine(AppContext.BaseDirectory, "Music", "Data", "tone.mp3"),
            "--seconds", seconds, "--batch", "5", "--work", work }, TimeSpan.FromMinutes(2));
    }

    private static string Probe() => Path.Combine(typeof(AudioFuzzSeedTests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(a => a.Key == "DecodeProbeDir").Value!, "Viewer.Core.DecodeProbe.dll");

    [Fact]
    public void Every_seed_decodes_in_the_probe()
    {
        string folder = Environment.GetEnvironmentVariable("NV_AUDIO_SEEDS_DIR") is { Length: > 0 } wanted ? wanted : Directory.CreateTempSubdirectory("audio-seeds-").FullName;
        Directory.CreateDirectory(folder);
        var files = new List<string>();
        foreach (var (name, bytes) in Seeds())
        {
            files.Add(Path.Combine(folder, name));
            File.WriteAllBytes(files[^1], bytes);
        }
        string probe = Probe();
        var (exit, output) = ChildProcess.Run(ChildProcess.DotnetHost, new[] { probe, "audio-decode" }.Concat(files), TimeSpan.FromMinutes(2));
        Assert.True(exit == 0, output);
        var results = output.Split('\n').Where(l => l.StartsWith("RESULT ", StringComparison.Ordinal)).Select(l => l.Split(' ')).ToList();
        Assert.Equal(files.Count, results.Count);
        Assert.All(results, r => Assert.Equal("ok", r[2]));
    }
}
