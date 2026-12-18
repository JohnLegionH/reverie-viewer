// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;

namespace Viewer.Core.Music;

/// <summary>
/// What the Vorbis decoder reads: the stream's Ogg pages, taken apart and checked. Only whole pages with a right checksum go on. Each logical stream
/// must begin with its first page and come after the one before it (the decoder keeps the pages of a stream it is not playing), and each one's
/// comment header is replaced by an empty one: the player shows no tags, and the decoder allocates whatever counts and lengths a comment header claims.
/// </summary>
internal sealed class OggPages(Stream inner) : Stream
{
    private const int HeaderSize = 27;
    private const byte Continued = 1, Begins = 2, Ends = 4;

    private readonly byte[] _page = new byte[HeaderSize + 255 + 255 * 255];
    private byte[] _ready = [];
    private int _readyAt, _readyEnd, _streams, _serial, _sequenceShift;
    private bool _lastBegan, _firstPageSent, _over;
    // the header packets of the stream that is beginning; null once they went on
    private List<byte[]>? _packets;
    private MemoryStream? _packet;
    private int _headerPages, _headerBytes, _firstSequence;

    public override int Read(byte[] buffer, int offset, int count)
    {
        while (_readyAt >= _readyEnd)
            if (!NextPage())
                return 0;
        int n = Math.Min(count, _readyEnd - _readyAt);
        Array.Copy(_ready, _readyAt, buffer, offset, n);
        _readyAt += n;
        return n;
    }

    private Exception Broken(string why)
    {
        (inner as GuardedStream)?.Fail(why);
        return new StreamBroken(why);
    }

    private bool Fill(int at, int count)
    {
        while (count > 0)
        {
            int n = inner.Read(_page, at, count);
            if (n <= 0)
                return false;
            at += n;
            count -= n;
        }
        return true;
    }

    /// <summary>Reads the next page and puts what is to go on in the ready buffer (nothing, while headers are gathered); false at the end.</summary>
    private bool NextPage()
    {
        // "OggS", version 0; anything else between pages is dropped
        if (_over)
            return false;
        ReadOnlySpan<byte> first = "OggS\0"u8;
        for (int matched = 0; matched < first.Length;)
        {
            if (!Fill(matched, 1))
                return false;
            byte b = _page[matched];
            matched = b == first[matched] ? matched + 1 : b == first[0] ? 1 : 0;
            if (matched == 1)
                _page[0] = first[0];
        }
        if (!Fill(5, HeaderSize - 5))
            return false;
        int segments = _page[26], body = 0;
        if (!Fill(HeaderSize, segments))
            return false;
        for (int i = 0; i < segments; i++)
            body += _page[HeaderSize + i];
        if (!Fill(HeaderSize + segments, body))
            return false;
        int length = HeaderSize + segments + body;
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(_page.AsSpan(22));
        _page.AsSpan(22, 4).Clear();
        if (Checksum(_page.AsSpan(0, length)) != crc)
            return true;   // a damaged page: the decoder would drop it too
        BinaryPrimitives.WriteUInt32LittleEndian(_page.AsSpan(22), crc);

        byte flags = _page[5];
        int serial = BinaryPrimitives.ReadInt32LittleEndian(_page.AsSpan(14));
        bool begins = (flags & Begins) != 0;
        if (begins)
        {
            if (_lastBegan)
                throw Broken("interleaved Ogg streams");
            if (++_streams > AudioLimits.OggStreams)
            {
                _over = true;   // not a fault: a station that has played for many hours. The player connects afresh, which frees what the decoder kept
                return false;
            }
            _serial = serial;
            _packets = [];
            _packet = new MemoryStream();
            _headerPages = _headerBytes = 0;
            _sequenceShift = 0;
            _firstPageSent = false;
            _firstSequence = BinaryPrimitives.ReadInt32LittleEndian(_page.AsSpan(18));
        }
        else if (_streams == 0)
            throw Broken("an Ogg stream with no beginning");
        else if (serial != _serial)
            throw Broken("interleaved Ogg streams");
        _lastBegan = begins;

        if (_packets is null)
        {
            if (_sequenceShift != 0)
                Number(_page.AsSpan(0, length), BinaryPrimitives.ReadInt32LittleEndian(_page.AsSpan(18)) + _sequenceShift);
            (_ready, _readyAt, _readyEnd) = (_page, 0, length);
            return true;
        }
        Gather(segments, flags);
        return true;
    }

    private void Gather(int segments, byte flags)
    {
        _headerPages++;
        for (int i = 0, at = HeaderSize + segments; i < segments; i++)
        {
            int size = _page[HeaderSize + i];
            _packet!.Write(_page, at, size);
            at += size;
            if ((_headerBytes += size) > AudioLimits.InputWithoutSound)
                throw Broken("Ogg headers too long");
            if (size < 255)
            {
                _packets!.Add(_packet.ToArray());
                _packet.SetLength(0);
            }
        }
        // the three headers, and nothing left half read on this page
        bool whole = segments == 0 || _page[HeaderSize + segments - 1] < 255;
        bool alone = _headerPages == 1 && _packets!.Count == 1 && whole;   // the usual first page: the identification header by itself
        if (!alone && (_packets!.Count < 3 || !whole) && (flags & Ends) == 0)
            return;
        if (alone)
        {
            // it goes on at once, as it came: a decoder is made from it
            (_ready, _readyAt, _readyEnd) = (_page, 0, HeaderSize + segments + _headerBytes);
            _firstPageSent = true;
            return;
        }
        var output = new MemoryStream();
        int sequence = _firstSequence;
        var packets = _packets!;
        if (packets.Count > 1)
            packets[1] = [3, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s', 0, 0, 0, 0, 0, 0, 0, 0, 1];
        int from = 0;
        if (_firstPageSent)
        {
            from = 1;
            sequence++;
        }
        else if (packets.Count > 0)
        {
            WritePages(output, packets, 0, 1, Begins, ref sequence);
            from = 1;
        }
        if (packets.Count > from)
            WritePages(output, packets, from, packets.Count, (byte)(flags & Ends), ref sequence);
        _sequenceShift = sequence - (_firstSequence + _headerPages);
        _packets = null;
        _packet = null;
        (_ready, _readyAt, _readyEnd) = (output.ToArray(), 0, (int)output.Length);
    }

    /// <summary>Lays packets out in pages: <paramref name="first"/> on the first page's flags.</summary>
    private void WritePages(MemoryStream output, List<byte[]> packets, int from, int to, byte first, ref int sequence)
    {
        var lacing = new List<byte>();
        var data = new MemoryStream();
        for (int i = from; i < to; i++)
        {
            for (int left = packets[i].Length; ; left -= 255)
            {
                lacing.Add((byte)Math.Min(left, 255));
                if (left < 255)
                    break;
            }
            data.Write(packets[i]);
        }
        var bytes = data.GetBuffer();
        for (int at = 0, used = 0; at < lacing.Count; at += 255)
        {
            int count = Math.Min(255, lacing.Count - at), body = 0;
            for (int i = 0; i < count; i++)
                body += lacing[at + i];
            var page = new byte[HeaderSize + count + body];
            "OggS"u8.CopyTo(page);
            page[5] = (byte)((at == 0 ? first & Begins : 0) | (at > 0 && lacing[at - 1] == 255 ? Continued : 0) | (at + count == lacing.Count ? first & Ends : 0));
            BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(14), _serial);
            lacing.CopyTo(at, page, HeaderSize, count);
            page[26] = (byte)count;
            Array.Copy(bytes, used, page, HeaderSize + count, body);
            used += body;
            Number(page, sequence++);
            output.Write(page);
        }
    }

    private static void Number(Span<byte> page, int sequence)
    {
        BinaryPrimitives.WriteInt32LittleEndian(page[18..], sequence);
        page.Slice(22, 4).Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(page[22..], Checksum(page));
    }

    // bit by bit: a stream's bytes come at tens of kilobytes a second
    private static uint Checksum(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        foreach (byte b in page)
        {
            crc ^= (uint)b << 24;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x80000000) != 0 ? crc << 1 ^ 0x04C11DB7 : crc << 1;
        }
        return crc;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
