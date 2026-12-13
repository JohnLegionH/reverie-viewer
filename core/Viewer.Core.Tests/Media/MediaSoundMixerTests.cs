// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media.Video;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The sound of the playing surfaces on its way to the speakers: queued per surface, added together, bounded.</summary>
public sealed class MediaSoundMixerTests
{
    private static byte[] Block(params short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    [Fact]
    public void Samples_come_out_as_floats_in_the_order_they_went_in_and_only_once()
    {
        var mixer = new MediaSoundMixer();
        mixer.Push("a", Block(16384, -16384, 0));
        var into = new float[8];
        Assert.Equal(3, mixer.Mix(into, 1f));
        Assert.Equal([0.5f, -0.5f, 0f], into[..3]);
        Assert.Equal(0, mixer.Mix(into, 1f));
    }

    [Fact]
    public void The_gain_scales_what_comes_out_and_zero_is_silence_that_still_uses_up_the_queue()
    {
        var mixer = new MediaSoundMixer();
        mixer.Push("a", Block(16384, 16384));
        var into = new float[4];
        Assert.Equal(2, mixer.Mix(into, 0.5f));
        Assert.Equal(0.25f, into[0]);
        mixer.Push("a", Block(16384, 16384));
        Assert.Equal(2, mixer.Mix(into, 0f));
        Assert.Equal(0f, into[0]);
        Assert.Equal(0, mixer.Mix(into, 1f));   // the muted sound is gone, not saved for when the mute ends
    }

    [Fact]
    public void Two_surfaces_are_added_and_the_sum_is_kept_inside_the_range()
    {
        var mixer = new MediaSoundMixer();
        mixer.Push("a", Block(16384, 30000));
        mixer.Push("b", Block(8192, 30000, 100));
        var into = new float[4];
        Assert.Equal(3, mixer.Mix(into, 1f));
        Assert.Equal(0.75f, into[0]);
        Assert.Equal(1f, into[1]);   // two loud sounds do not leave the range
        Assert.Equal(100f / 32768f, into[2], 6);
    }

    [Fact]
    public void A_surface_that_is_dropped_takes_its_queued_sound_with_it()
    {
        var mixer = new MediaSoundMixer();
        mixer.Push("a", Block(1000, 1000));
        mixer.Drop("a");
        Assert.Equal(0, mixer.Mix(new float[4], 1f));
        Assert.False(mixer.HasSound);
    }

    [Fact]
    public void A_sound_that_comes_faster_than_it_is_played_is_bounded_and_the_newest_is_kept()
    {
        var mixer = new MediaSoundMixer();
        int limit = mixer.Limit;
        for (int i = 0; i < 4; i++)
            mixer.Push("a", Block(Enumerable.Range(0, limit).Select(n => (short)(i + 1)).ToArray()));
        var into = new float[limit * 2];
        Assert.Equal(limit, mixer.Mix(into, 1f));
        Assert.Equal(4f / 32768f, into[limit - 1]);   // the oldest blocks went, the last one stayed
        Assert.Equal(4f / 32768f, into[0]);
    }

    [Fact]
    public void The_level_of_what_was_mixed_is_kept_for_a_check_and_a_cut_off_odd_byte_is_ignored()
    {
        var mixer = new MediaSoundMixer();
        var bytes = Block(16384, -16384, 16384, -16384).Concat(new byte[] { 7 }).ToArray();
        mixer.Push("a", bytes);
        Assert.Equal(0, mixer.LastLevel);
        Assert.Equal(4, mixer.Mix(new float[8], 1f));
        Assert.Equal(0.5, mixer.LastLevel, 6);   // root mean square of +-0.5
        Assert.Equal(0, mixer.Mix(new float[8], 1f));
    }

    [Fact]
    public void Nothing_queued_costs_no_allocation_and_has_no_sound()
    {
        var mixer = new MediaSoundMixer();
        Assert.False(mixer.HasSound);
        Assert.Equal(0, mixer.Mix(new float[16], 1f));
    }

    [Fact]
    public void Clearing_empties_every_queue_so_old_sound_does_not_play_when_playback_resumes()
    {
        var mixer = new MediaSoundMixer();
        mixer.Push("a", Block(16384, 16384));
        mixer.Push("b", Block(16384));
        mixer.Clear();
        Assert.False(mixer.HasSound);
        Assert.Equal(0, mixer.Mix(new float[8], 1f));
    }
}
