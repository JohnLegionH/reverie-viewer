// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Music;
using Xunit;

namespace Viewer.Core.Tests.Music;

/// <summary>A live MP3 station is joined wherever it happens to be, usually inside a frame.</summary>
public sealed class Mp3JoinTests
{
    /// <summary>Decodes to the end through the guard, step by step as the player does it; the samples given.</summary>
    private static long Decode(GuardedStream guard)
    {
        guard.BeginStep();
        using var reader = AudioReaders.Open(AudioFormat.Mp3, guard);
        guard.EndStep(0);
        var buffer = new float[2048 * reader.Channels];
        long samples = 0;
        while (true)
        {
            guard.BeginStep();
            int n = reader.Read(buffer, buffer.Length);
            guard.EndStep(n);
            if (n <= 0)
                return samples;
            samples += n;
        }
    }

    [Fact]
    public void Five_hundred_joins_at_any_byte_all_play()
    {
        var failed = new List<string>();
        var random = new Random(2048);
        foreach (string name in new[] { "tone.mp3", "tone-stereo.mp3" })
        {
            var tone = TestRadioServer.Data(name);
            var station = Enumerable.Repeat(tone, 6).SelectMany(b => b).ToArray();
            long whole = Decode(new GuardedStream(new MemoryStream(station), AudioFormat.Mp3));
            // the first three of the mono tone are joins whose first bytes look like the header of a frame with no stated size
            int[] known = name == "tone.mp3" ? [7861, 7862, 7934] : [];
            var joins = known.Concat(Enumerable.Range(0, 250 - known.Length).Select(_ => random.Next(tone.Length)));
            foreach (int at in joins)
            {
                using var guard = new GuardedStream(new MemoryStream(station, at, station.Length - at), AudioFormat.Mp3);
                try
                {
                    long samples = Decode(guard);
                    if (samples < whole * 2 / 3)
                        failed.Add($"{name} at {at}: only {samples} of {whole} samples");
                }
                catch (Exception e) { failed.Add($"{name} at {at}: {e.GetType().Name}: {e.Message}"); }
            }
        }
        Assert.True(failed.Count == 0, $"{failed.Count} of 500 joins stopped: " + string.Join("; ", failed.Take(10)));
    }

    /// <summary>A source that never ends and holds nothing but headers of frames with no stated size, which the decoder cannot start on.</summary>
    private sealed class NothingButBadStarts : Stream
    {
        private static readonly byte[] Header = [0xFF, 0xF3, 0x00, 0xC4];
        private long _at;

        public override int Read(byte[] buffer, int offset, int count)
        {
            for (int i = 0; i < count; i++)
                buffer[offset + i] = Header[_at++ % Header.Length];
            return count;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void A_stream_that_is_nothing_but_bad_starts_is_given_up_after_the_limit()
    {
        using var guard = new GuardedStream(new NothingButBadStarts(), AudioFormat.Mp3);
        var thrown = Record.Exception(() => Decode(guard));
        Assert.IsType<InvalidDataException>(thrown);
        Assert.Null(guard.Breach);   // the count of tries ended it, not one of the stream's other limits
    }
}
