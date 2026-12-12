// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media.Helper;

namespace Viewer.Core.Media.Video;

/// <summary>
/// The sound of the playing surfaces on its way to the speakers. Each surface has its own queue of mono samples (the helper's
/// 16-bit blocks at <see cref="HelperWire.SoundRate"/>); a mix takes what each queue has, adds it up and keeps it inside the range. A queue
/// is bounded: a sound that arrives faster than it is played loses its oldest part. Used from one thread.
/// </summary>
public sealed class MediaSoundMixer
{
    /// <summary>The most one surface keeps queued, in samples (1.5 seconds).</summary>
    public int Limit => HelperWire.SoundRate * 3 / 2;

    private sealed class Queue(int capacity)
    {
        public readonly float[] Samples = new float[capacity];
        public int Head, Count;
    }

    private readonly Dictionary<string, Queue> _queues = new(StringComparer.Ordinal);
    private float[] _sum = [];

    /// <summary>The root mean square of the block mixed last (after the gain), 0 before any.</summary>
    public double LastLevel { get; private set; }

    public bool HasSound
    {
        get
        {
            foreach (var queue in _queues.Values)
                if (queue.Count > 0) return true;
            return false;
        }
    }

    /// <summary>Queues a block of 16-bit little-endian samples; a last odd byte is ignored.</summary>
    public void Push(string key, ReadOnlySpan<byte> s16)
    {
        if (!_queues.TryGetValue(key, out var queue))
            _queues[key] = queue = new Queue(Limit);
        int count = s16.Length / 2;
        // a block longer than the queue keeps only its end
        int from = Math.Max(0, count - queue.Samples.Length);
        for (int i = from; i < count; i++)
        {
            if (queue.Count == queue.Samples.Length)
            {
                queue.Head = (queue.Head + 1) % queue.Samples.Length;   // the oldest sample goes
                queue.Count--;
            }
            queue.Samples[(queue.Head + queue.Count++) % queue.Samples.Length] = (short)(s16[i * 2] | s16[i * 2 + 1] << 8) / 32768f;
        }
    }

    public void Drop(string key) => _queues.Remove(key);

    /// <summary>Empties every queue: what was waiting when playback stopped does not play when it resumes.</summary>
    public void Clear() => _queues.Clear();

    /// <summary>Takes up to <paramref name="into"/>'s length of samples from every queue, adds them, scales by <paramref name="gain"/>; the number written.</summary>
    public int Mix(Span<float> into, float gain)
    {
        int written = 0;
        foreach (var queue in _queues.Values)
            written = Math.Max(written, Math.Min(queue.Count, into.Length));
        if (written == 0)
        {
            LastLevel = 0;
            return 0;
        }
        if (_sum.Length < written) _sum = new float[written];
        Array.Clear(_sum, 0, written);
        foreach (var queue in _queues.Values)
        {
            int take = Math.Min(queue.Count, written);
            for (int i = 0; i < take; i++)
                _sum[i] += queue.Samples[(queue.Head + i) % queue.Samples.Length];
            queue.Head = (queue.Head + take) % queue.Samples.Length;
            queue.Count -= take;
        }
        double squares = 0;
        for (int i = 0; i < written; i++)
        {
            float v = Math.Clamp(_sum[i] * gain, -1f, 1f);
            into[i] = v;
            squares += (double)v * v;
        }
        LastLevel = Math.Sqrt(squares / written);
        return written;
    }
}
