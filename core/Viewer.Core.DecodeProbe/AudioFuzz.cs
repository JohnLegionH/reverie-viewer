// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Viewer.Core.Music;

namespace Viewer.Core.DecodeProbe;

/// <summary>
/// The fuzz targets of the music decoders, in the manner of <see cref="DecodeFuzz"/>.
///   audio-fuzz --format mp3|ogg|aac --sources FILE|DIR --seconds N --work DIR [--deadline-ms 10000] [--mem-cap-mib 768] [--batch N]
///   audio-mutate --format F --source FILE --seeds A-B      the child: each mutation through the viewer's guarded decoder
///   audio-play FILE [--step-ms N]                          one file through the viewer's player
///   audio-decode FILE...                                   each file through the guarded decoder, the format told from its extension
/// Lines: "START seed:kind", then "RESULT seed:kind outcome ms alloc_mib". An outcome is "ok", "limit:why" (a limit stopped it) or
/// "decoder:ExceptionType" (the decoder threw, which the viewer turns into a stopped stream). A hit is what the guard did not stop:
/// a case past the deadline, a child past the memory cap or ended, or a case that allocated more than 256 MiB.
/// Only the inputs of the hits and summary.json are written to DIR. A run of audio-fuzz that ran no case exits 1.
/// </summary>
public static class AudioFuzz
{
    private const int RunawayMib = 256;

    private sealed record Hit(string Source, int Seed, string Case, string What, string Detail);

    private static AudioFormat Format(string name) => name switch
    {
        "mp3" or ".mp3" => AudioFormat.Mp3,
        "ogg" or ".ogg" => AudioFormat.OggVorbis,
        "aac" or ".aac" => AudioFormat.Aac,
        _ => throw new ArgumentException("unknown format " + name),
    };

    /// <summary>One input through the guard and the decoder, step by step as the player does it.</summary>
    private static string Decode(AudioFormat format, byte[] bytes)
    {
        using var input = new PrefixedStream([], new MemoryStream(bytes));
        var guard = new GuardedStream(input, format);
        try
        {
            guard.BeginStep();
            using var reader = AudioReaders.Open(format, guard);
            guard.EndStep(0);
            int channels = reader.Channels;
            if (channels is < 1 or > AudioLimits.Channels || reader.SampleRate is < AudioLimits.LowestRate or > AudioLimits.HighestRate)
                return "limit:format";
            var samples = new float[2048 * channels];
            long total = 0;
            while (total < 4_000_000)
            {
                guard.BeginStep();
                int n = reader.Read(samples, samples.Length);
                guard.EndStep(n);
                if (n <= 0)
                    break;
                total += n;
            }
            return "ok";
        }
        catch (Exception e)
        {
            return guard.Breach is { } breach ? "limit:" + breach.Replace(' ', '_') : "decoder:" + e.GetType().Name;
        }
    }

    private static void Case(string name, AudioFormat format, byte[] bytes)
    {
        Console.Out.WriteLine("START " + name);
        Console.Out.Flush();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        string outcome = Decode(format, bytes);
        Console.Out.WriteLine($"RESULT {name} {outcome} {clock.ElapsedMilliseconds} {(GC.GetAllocatedBytesForCurrentThread() - before) >> 20}");
        Console.Out.Flush();
    }

    public static int Mutate(Dictionary<string, string?> o)
    {
        var source = File.ReadAllBytes(o["source"]!);
        var format = Format(o["format"]!);
        var (a, b) = Program.Range(o["seeds"]!);
        for (int seed = a; seed <= b; seed++)
        {
            var bytes = Make(source, seed, format, out var kind);
            Case($"{seed}:{kind}", format, bytes);
        }
        return 0;
    }

    public static int Files(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            Case(Path.GetFileName(path), Format(Path.GetExtension(path)), File.ReadAllBytes(path));
        return 0;
    }

    /// <summary>One file served to the viewer's own player on this computer, with a step limit of <c>--step-ms</c>: prints how the player ended.
    /// For a decoder that loops: its thread cannot be ended, so it dies with this process.</summary>
    public static int Play(string path, Dictionary<string, string?> o)
    {
        var bytes = File.ReadAllBytes(path);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync("HTTP/1.0 200 OK\r\n\r\n"u8.ToArray());
            await stream.WriteAsync(bytes);
            await Task.Delay(Timeout.Infinite);
        });
        using var player = new RadioPlayer { AllowLocal = true, StepLimit = TimeSpan.FromMilliseconds(int.Parse(o.GetValueOrDefault("step-ms") ?? "2000")) };
        player.Play(new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/"));
        var drain = new float[4096 * 2];
        var clock = Stopwatch.StartNew();
        while (player.State != RadioState.Failed && clock.Elapsed < TimeSpan.FromSeconds(60))
        {
            while (player.Output.Read(drain, 4096) > 0) { }
            Thread.Sleep(20);
        }
        Console.Out.WriteLine($"PLAY {player.State} {player.Fault?.Why}");
        return 0;
    }

    /// <summary>A seeded mutation; the case is rebuilt from (source, seed) alone. Most Ogg cases get their page checksums put right again,
    /// so the damage reaches the decoder and not only the check of the page.</summary>
    public static byte[] Make(byte[] source, int seed, AudioFormat format, out string kind)
    {
        var rng = new Random(seed);
        var b = source;
        kind = "";
        for (int i = 0, n = 1 + rng.Next(3); i < n; i++)
        {
            b = Apply(b, rng, out var k);
            kind += (i == 0 ? "" : "+") + k;
        }
        if (format == AudioFormat.OggVorbis && rng.Next(8) != 0)
            FixOggChecksums(b);
        return b;
    }

    private static byte[] Apply(byte[] source, Random rng, out string kind)
    {
        var b = (byte[])source.Clone();
        if (b.Length < 16)
        {
            kind = "short";
            return b;
        }
        // half the time near the start, where the headers are
        int at = rng.Next(2) == 0 ? rng.Next(Math.Min(b.Length, 256)) : rng.Next(b.Length);
        int len = Math.Min(b.Length - at, 1 + rng.Next(rng.Next(4) == 0 ? b.Length : 64));
        switch (rng.Next(8))
        {
            case 0:
                kind = "flip";
                for (int i = 0, n = 1 + rng.Next(8); i < n; i++)
                    b[Math.Min(b.Length - 1, at + rng.Next(len))] ^= (byte)(1 << rng.Next(8));
                return b;
            case 1:
                kind = "fill";
                b.AsSpan(at, len).Fill(rng.Next(3) switch { 0 => 0, 1 => 0xFF, _ => 0x7F });
                return b;
            case 2:
                kind = "truncate";
                return b[..Math.Max(1, at)];
            case 3:
                kind = "repeat";
                var piece = b.AsSpan(at, len).ToArray();
                int times = 1 + rng.Next(Math.Max(1, Math.Min(400, (1 << 20) / piece.Length)));
                return [.. b[..at], .. Enumerable.Repeat(piece, times).SelectMany(p => p), .. b[at..]];
            case 4:
                kind = "delete";
                return [.. b[..at], .. b[(at + len)..]];
            case 5:
                kind = "noise";
                rng.NextBytes(b.AsSpan(at, len));
                return b;
            case 6:
                kind = "huge";
                if (at + 4 <= b.Length)
                    BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(at), rng.Next(2) == 0 ? 0x7F7F7F7Fu : 0xFFFFFFF0u);
                return b;
            default:
                kind = "value";
                b[at] = (byte)rng.Next(256);
                return b;
        }
    }

    private static void FixOggChecksums(byte[] b)
    {
        for (int at = 0; at + 27 <= b.Length;)
        {
            if (!b.AsSpan(at, 4).SequenceEqual("OggS"u8))
            {
                at++;
                continue;
            }
            int segments = b[at + 26], length = 27 + segments;
            if (at + length > b.Length)
                return;
            for (int i = 0; i < segments; i++)
                length += b[at + 27 + i];
            if (at + length > b.Length)
                return;
            b.AsSpan(at + 22, 4).Clear();
            uint crc = 0;
            foreach (byte value in b.AsSpan(at, length))
            {
                crc ^= (uint)value << 24;
                for (int i = 0; i < 8; i++)
                    crc = (crc & 0x80000000) != 0 ? crc << 1 ^ 0x04C11DB7 : crc << 1;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at + 22), crc);
            at += length;
        }
    }

    public static int Drive(Dictionary<string, string?> o)
    {
        string format = o["format"]!;
        var sources = o["sources"]!.Split(',').SelectMany(p => Directory.Exists(p)
            ? Directory.GetFiles(p).Where(x => x.EndsWith("." + format)).Order().ToArray() : new[] { p }).ToList();
        var work = o["work"]!;
        Directory.CreateDirectory(work);
        var until = Stopwatch.StartNew();
        var budget = TimeSpan.FromSeconds(double.Parse(o.GetValueOrDefault("seconds") ?? "60"));
        var deadline = TimeSpan.FromMilliseconds(int.Parse(o.GetValueOrDefault("deadline-ms") ?? "10000"));
        long cap = long.Parse(o.GetValueOrDefault("mem-cap-mib") ?? "768") * 1024 * 1024;
        int batch = int.Parse(o.GetValueOrDefault("batch") ?? "200");
        var next = new int[sources.Count];
        var hits = new List<Hit>();
        var outcomes = new SortedDictionary<string, long>(StringComparer.Ordinal);
        long cases = 0, slowest = 0, mostAllocated = 0, peak = 0;
        var self = typeof(Program).Assembly.Location;
        var host = Environment.ProcessPath ?? "dotnet";
        // the dotnet host is given the assembly to run; the probe's own executable (what "dotnet run" starts) is that program already
        string[] program = Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? [self] : [];
        for (int turn = 0; sources.Count > 0 && until.Elapsed < budget; turn++)
        {
            int si = turn % sources.Count;
            string src = sources[si];
            int from = next[si], to = from + batch - 1;
            var psi = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in (string[])[.. program, "audio-mutate", "--format", format, "--source", src, "--seeds", $"{from}-{to}"]) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.ErrorDataReceived += (_, _) => { };
            p.BeginErrorReadLine();
            string? current = null;
            var caseClock = Stopwatch.StartNew();
            int lastSeed = from - 1;
            Hit? hit = null;
            var lineTask = p.StandardOutput.ReadLineAsync();
            while (true)
            {
                if (lineTask.Wait(25))
                {
                    var line = lineTask.Result;
                    if (line is null) break;
                    if (line.StartsWith("START "))
                    {
                        current = line[6..];
                        caseClock.Restart();
                        lastSeed = int.Parse(current.Split(':')[0]);
                        cases++;
                    }
                    else if (line.StartsWith("RESULT "))
                    {
                        var f = line.Split(' ');
                        outcomes[f[2]] = outcomes.GetValueOrDefault(f[2]) + 1;
                        slowest = Math.Max(slowest, long.Parse(f[3]));
                        long mib = long.Parse(f[4]);
                        mostAllocated = Math.Max(mostAllocated, mib);
                        if (mib > RunawayMib)
                        {
                            hits.Add(new(src, lastSeed, f[1], "allocation", mib + " MiB"));
                            Keep(work, src, lastSeed, format, "allocation");
                        }
                        current = null;
                    }
                    lineTask = p.StandardOutput.ReadLineAsync();
                }
                if (until.Elapsed > budget + deadline) { Kill(p); break; }
                try
                {
                    p.Refresh();
                    peak = Math.Max(peak, p.WorkingSet64);
                    if (p.WorkingSet64 > cap) { hit = new(src, lastSeed, current ?? "", "memory", $"{p.WorkingSet64 >> 20} MiB"); Kill(p); break; }
                }
                catch (InvalidOperationException) { }
                if (current is not null && caseClock.Elapsed > deadline) { hit = new(src, lastSeed, current, "hang", $"over {deadline.TotalMilliseconds} ms"); Kill(p); break; }
            }
            p.WaitForExit();
            if (hit is null && p.ExitCode != 0 && until.Elapsed <= budget + deadline)
                hit = new(src, lastSeed, current ?? "", "crash", $"child exited {p.ExitCode}");
            if (hit is not null)
            {
                hits.Add(hit);
                Keep(work, src, hit.Seed, format, hit.What);
                Console.Out.WriteLine($"HIT {hit.What} {Path.GetFileName(src)} seed {hit.Seed} {hit.Case} {hit.Detail}");
                next[si] = hit.Seed + 1;
            }
            else next[si] = Math.Max(to + 1, lastSeed + 1);
        }
        var summary = new
        {
            format, seconds = Math.Round(until.Elapsed.TotalSeconds, 1), sources = sources.Select(Path.GetFileName), cases, outcomes,
            slowest_ms = slowest, most_allocated_mib = mostAllocated, child_peak_working_set_mib = peak >> 20,
            hangs = hits.Count(h => h.What == "hang"), crashes = hits.Count(h => h.What == "crash"), memory = hits.Count(h => h.What == "memory"),
            allocation = hits.Count(h => h.What == "allocation"),
            hits = hits.Take(100).Select(h => new { source = Path.GetFileName(h.Source), h.Seed, h.Case, h.What, h.Detail }),
        };
        var json = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(work, "summary.json"), json);
        Console.Out.WriteLine(json);
        if (cases > 0)
            return 0;
        Console.Error.WriteLine("audio-fuzz ran no case");
        return 1;
    }

    private static void Keep(string work, string source, int seed, string format, string what)
    {
        if (Directory.GetFiles(work, what + "-*").Length < 20)
            File.WriteAllBytes(Path.Combine(work, $"{what}-{Path.GetFileNameWithoutExtension(source)}-seed{seed}.{format}"),
                Make(File.ReadAllBytes(source), seed, Format(format), out _));
    }

    private static void Kill(Process p)
    {
        try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        p.WaitForExit();
    }
}
