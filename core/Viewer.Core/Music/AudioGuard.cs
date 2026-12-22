// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Diagnostics;

namespace Viewer.Core.Music;

/// <summary>
/// What one music stream may use. A healthy station is far below each of these: an MP3 or AAC frame is under 8 KiB and decodes in well under a
/// millisecond, an Ogg Vorbis track starts with headers of some tens of KiB (a few MiB with cover art), and playlists are a few hundred bytes.
/// </summary>
public static class AudioLimits
{
    /// <summary>The longest one step (opening the decoder, or one read of samples) may take, waiting for the network included. The socket's
    /// own limit of 15 seconds without a byte comes first for a station that stalls; this one is for a stream that trickles or a decoder that loops.</summary>
    public static readonly TimeSpan StepTime = TimeSpan.FromSeconds(30);
    /// <summary>The most bytes a decoder may take in without giving any sound.</summary>
    public const long InputWithoutSound = 4 * 1024 * 1024;
    /// <summary>The most samples (all channels together) a decoder may give without taking any byte in: a whole Ogg page holds some
    /// two million at the most.</summary>
    public const long SamplesWithoutInput = 2_500_000;
    /// <summary>The most one step may allocate.</summary>
    public const long AllocatedInStep = 64 * 1024 * 1024;
    /// <summary>The most Ogg logical streams (a station starts one for each track) on one connection: the decoder keeps something for each. Past it
    /// the connection is ended and made again; this is not a fault.</summary>
    public const int OggStreams = 512;
    /// <summary>The most AAC frames in a row the decoder may fail on.</summary>
    public const int BadFramesInARow = 64;
    /// <summary>The size of a playlist.</summary>
    public const int PlaylistBytes = 64 * 1024;
    /// <summary>The fewest bytes of audio between two station title blocks (stations use 8192 or 16000).</summary>
    public const int MetadataInterval = 256;
    public const int Channels = 8;
    public const int LowestRate = 8000, HighestRate = 192000;
    /// <summary>The most decoding threads that may be left stuck in a decoder before no more are started.</summary>
    public const int StuckDecoders = 3;
}

/// <summary>The stream is broken or passes a limit of <see cref="AudioLimits"/>: it is stopped and not tried again by itself.</summary>
internal sealed class StreamBroken(string why) : Exception(why);

/// <summary>
/// What a decoder reads through. It counts what the decoder takes in, takes and allocates in the current step, and throws <see cref="StreamBroken"/>
/// from the read that passes a limit; the breach is also kept, so a decoder that swallows the exception does not hide it. It remembers whether the
/// source ended or failed, which tells a dropped connection from a decoder's own fault. Reads and steps are on the decoding thread;
/// <see cref="StepElapsed"/> and <see cref="Abandon"/> may be used from another.
/// </summary>
internal sealed class GuardedStream(Stream inner, AudioFormat format) : Stream
{
    private long _sinceSound, _allocatedAtStep, _stepStarted, _input, _inputAtSound, _samplesSince;
    private int _empty, _matched;
    private long _size;
    private volatile bool _abandoned;

    /// <summary>The limit that was passed, or null.</summary>
    public string? Breach { get; private set; }

    /// <summary>The source gave its end, or a read of it failed.</summary>
    public bool Ended { get; private set; }

    /// <summary>How long the step under way has run; zero between steps.</summary>
    public TimeSpan StepElapsed => Interlocked.Read(ref _stepStarted) is var at && at != 0 ? Stopwatch.GetElapsedTime(at) : TimeSpan.Zero;

    /// <summary>Every later read throws: the decoding was given up.</summary>
    public void Abandon() => _abandoned = true;

    public void BeginStep()
    {
        _allocatedAtStep = GC.GetAllocatedBytesForCurrentThread();
        Interlocked.Exchange(ref _stepStarted, Stopwatch.GetTimestamp());
    }

    /// <summary>Ends a step that gave <paramref name="samples"/> samples. Throws when a limit was passed during it.</summary>
    public void EndStep(int samples)
    {
        Interlocked.Exchange(ref _stepStarted, 0);
        CheckAllocation();
        if (Breach is { } breach)
            throw new StreamBroken(breach);
        if (samples <= 0)
            return;
        _sinceSound = 0;
        if (_input != _inputAtSound)
            (_inputAtSound, _samplesSince) = (_input, 0);
        if ((_samplesSince += samples) > AudioLimits.SamplesWithoutInput)
            Fail("sound without end from nothing read");
    }

    private void CheckAllocation()
    {
        if (GC.GetAllocatedBytesForCurrentThread() - _allocatedAtStep > AudioLimits.AllocatedInStep)
            Breach ??= "a decoding step allocated too much";
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_abandoned)
            throw new StreamBroken("the decoding was given up");
        CheckAllocation();
        if (StepElapsed > AudioLimits.StepTime)
            Breach ??= "a decoding step took too long";
        if (Breach is { } breach)
            throw new StreamBroken(breach);
        int n;
        try { n = inner.Read(buffer, offset, count); }
        catch
        {
            Ended = true;
            throw;
        }
        if (n <= 0)
        {
            if (count > 0)
            {
                Ended = true;
                if (++_empty > 1000)
                    throw new StreamBroken(Breach = "the decoder keeps reading past the end");
            }
            return n;
        }
        _sinceSound += n;
        _input += n;
        if (_sinceSound > AudioLimits.InputWithoutSound)
            throw new StreamBroken(Breach = "too much data without sound");
        if (format == AudioFormat.Mp3)
            CheckTags(buffer.AsSpan(offset, n));
        return n;
    }

    /// <summary>Records a breach found by a reader above this one, and throws.</summary>
    public void Fail(string why) => throw new StreamBroken(Breach ??= why);

    // an ID3v2 tag ("ID3", version 2 to 4, revision 0, flags, four size bytes): the MP3 decoder takes the whole size it claims into memory
    private void CheckTags(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            bool fits = _matched switch { 0 => b == 'I', 1 => b == 'D', 2 => b == '3', 3 => b is >= 2 and <= 4, 4 => b == 0, _ => true };
            if (!fits)
            {
                _matched = b == 'I' ? 1 : 0;
                continue;
            }
            _matched++;
            if (_matched <= 6)
                continue;
            _size = _size << 7 | b;
            if (_matched < 10)
                continue;
            if (_size > AudioLimits.InputWithoutSound)
                Fail("a tag claims too much");
            _matched = 0;
            _size = 0;
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
