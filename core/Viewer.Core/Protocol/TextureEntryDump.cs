// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Viewer.Core.Protocol;

/// <summary>One texture entry exactly as an object update carried it: the bytes of the packet block, before any library parsing.</summary>
public sealed record RawTextureEntry(Guid FullId, uint LocalId, byte[] Bytes);

/// <summary>A transport that reports the raw texture entry bytes of every full object update it receives.</summary>
public interface IRawTextureEntryTransport
{
    event Action<RawTextureEntry>? RawTextureEntrySeen;
}

/// <summary>One face's texture entry fields as stored on the wire (offsets and rotation as the signed 16-bit values sent).</summary>
public readonly record struct TextureEntryFace(
    Guid TextureId, byte R, byte G, byte B, byte A,
    float RepeatU, float RepeatV, short OffsetUShort, short OffsetVShort, short RotationShort,
    byte BumpShinyFullbright, byte MediaTexGen, byte Glow, Guid MaterialId)
{
    public int Bump => BumpShinyFullbright & 0x1F;
    public int Fullbright => (BumpShinyFullbright >> 5) & 1;
    public int Shiny => (BumpShinyFullbright >> 6) & 3;
    public int MediaFlags => MediaTexGen & 0x01;
    public int TexGen => (MediaTexGen >> 1) & 0x03;
    public double OffsetU => OffsetUShort / 32767.0;
    public double OffsetV => OffsetVShort / 32767.0;
    public double RotationDegrees => RotationShort / 32768.0 * 360.0;
}

/// <summary>A decoded texture entry: the default face, and the faces that override it (by face index).</summary>
public sealed record TextureEntryDecoded(TextureEntryFace Default, IReadOnlyDictionary<int, TextureEntryFace> Overrides, bool HasMaterialSection, string? Problem)
{
    /// <summary>The face as the entry gives it: its own override, else the default.</summary>
    public TextureEntryFace Face(int index) => Overrides.TryGetValue(index, out var f) ? f : Default;

    /// <summary>One more than the highest face the entry names (0 when it names none).</summary>
    public int NamedFaceCount => Overrides.Count == 0 ? 0 : Overrides.Keys.Max() + 1;
}

/// <summary>
/// Reads a texture entry the way the viewer-side formats define it (the SL wiki's TextureEntry layout; Linden Lab's
/// llprimitive.cpp unpackTEMessage): per field a default value, then (face bit field, value) pairs until a zero bit field.
/// The fields in order: texture id (16), colour (4, each byte inverted), repeat U and V (float each), offset U and V
/// (signed 16 bit each), rotation (signed 16 bit), bump/shiny/fullbright (1), media/tex-gen (1), glow (1), and, when
/// bytes remain, the material id (16). A face bit field is 7 bits per byte, most significant group first, with the high bit
/// set on every byte but the last. No library parsing is involved, so nothing is normalised: the bytes are what the server sent.
/// </summary>
public static class TextureEntryDump
{
    public static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    public static byte[] FromHex(string hex) => Convert.FromHexString(hex.Trim());

    public static TextureEntryDecoded Decode(ReadOnlySpan<byte> d)
    {
        var tex = new Section<Guid>(16, s => new Guid(s[..16], bigEndian: true));
        var col = new Section<uint>(4, s => BinaryPrimitives.ReadUInt32LittleEndian(s));
        var ru = new Section<float>(4, s => BinaryPrimitives.ReadSingleLittleEndian(s));
        var rv = new Section<float>(4, s => BinaryPrimitives.ReadSingleLittleEndian(s));
        var ou = new Section<short>(2, s => BinaryPrimitives.ReadInt16LittleEndian(s));
        var ov = new Section<short>(2, s => BinaryPrimitives.ReadInt16LittleEndian(s));
        var rot = new Section<short>(2, s => BinaryPrimitives.ReadInt16LittleEndian(s));
        var bsf = new Section<byte>(1, s => s[0]);
        var med = new Section<byte>(1, s => s[0]);
        var glw = new Section<byte>(1, s => s[0]);
        var mat = new Section<Guid>(16, s => new Guid(s[..16], bigEndian: true));
        int at = 0;
        string? problem = null;
        bool hasMat = false;
        try
        {
            tex.Read(d, ref at); col.Read(d, ref at); ru.Read(d, ref at); rv.Read(d, ref at); ou.Read(d, ref at);
            ov.Read(d, ref at); rot.Read(d, ref at); bsf.Read(d, ref at); med.Read(d, ref at); glw.Read(d, ref at);
            if (at < d.Length)
            {
                mat.Read(d, ref at);
                hasMat = true;
            }
        }
        catch (FormatException e)
        {
            problem = e.Message;
        }
        if (problem is null && at < d.Length)
            problem = $"{d.Length - at} byte(s) left after the last section";

        TextureEntryFace Build(int? face)
        {
            uint c = col.Get(face);
            return new TextureEntryFace(tex.Get(face), (byte)(~c & 0xFF), (byte)(~(c >> 8) & 0xFF), (byte)(~(c >> 16) & 0xFF), (byte)(~(c >> 24) & 0xFF),
                ru.Get(face), rv.Get(face), ou.Get(face), ov.Get(face), rot.Get(face), bsf.Get(face), med.Get(face), glw.Get(face),
                hasMat ? mat.Get(face) : Guid.Empty);
        }
        var faces = new SortedSet<int>(new ISection[] { tex, col, ru, rv, ou, ov, rot, bsf, med, glw }.SelectMany(s => s.Faces).Concat(hasMat ? mat.Faces : []));
        var overrides = faces.ToDictionary(f => f, f => Build(f));
        return new TextureEntryDecoded(Build(null), overrides, hasMat, problem);
    }

    /// <summary>The entry as text: its hex, then the default and every face up to <paramref name="faceCount"/> (or the highest named face).</summary>
    public static string Format(ReadOnlySpan<byte> bytes, int faceCount = 0)
    {
        var e = Decode(bytes);
        var sb = new StringBuilder();
        sb.Append("TE-HEX ").Append(Hex(bytes)).Append('\n');
        sb.Append("TE-BYTES ").Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if (e.Problem is not null)
            sb.Append("TE-PROBLEM ").Append(e.Problem).Append('\n');
        sb.Append("TE-DEFAULT ").Append(Line(e.Default)).Append('\n');
        int n = Math.Max(faceCount, e.NamedFaceCount);
        for (int i = 0; i < n; i++)
            sb.Append("TE-FACE ").Append(i.ToString(CultureInfo.InvariantCulture)).Append(e.Overrides.ContainsKey(i) ? " own " : " default ").Append(Line(e.Face(i))).Append('\n');
        return sb.ToString();
    }

    /// <summary>One face on one line, every field as stored (the signed shorts first, the derived value after).</summary>
    public static string Line(TextureEntryFace f)
    {
        var c = CultureInfo.InvariantCulture;
        return string.Create(c, $"texture={f.TextureId:D} colour={f.R:x2}{f.G:x2}{f.B:x2}{f.A:x2} repeatU={f.RepeatU:R} repeatV={f.RepeatV:R} " +
            $"offsetUShort={f.OffsetUShort} offsetVShort={f.OffsetVShort} rotationShort={f.RotationShort} rotationDeg={f.RotationDegrees:0.####} " +
            $"bump={f.Bump} shiny={f.Shiny} fullbright={f.Fullbright} mediaFlags={f.MediaFlags} texGen={f.TexGen} glowByte={f.Glow} material={f.MaterialId:D}");
    }

    private interface ISection { IEnumerable<int> Faces { get; } }

    private sealed class Section<T>(int size, Func<ReadOnlySpan<byte>, T> read) : ISection
    {
        private T _default = default!;
        private readonly List<(uint Bits, T Value)> _pairs = [];

        public IEnumerable<int> Faces => _pairs.SelectMany(p => Enumerable.Range(0, 32).Where(i => (p.Bits & (1u << i)) != 0));

        public void Read(ReadOnlySpan<byte> d, ref int at)
        {
            if (at + size > d.Length)
                throw new FormatException($"the entry ends inside a {typeof(T).Name} default at byte {at}");
            _default = read(d.Slice(at, size));
            at += size;
            while (true)
            {
                uint bits = 0;
                byte b;
                int groups = 0;
                do
                {
                    if (at >= d.Length)
                        return;   // an entry that ends where a bit field would start: the section has no more pairs
                    b = d[at++];
                    bits = (bits << 7) | (uint)(b & 0x7F);
                    if (++groups > 5)
                        throw new FormatException($"a face bit field is longer than 5 bytes at byte {at}");
                } while ((b & 0x80) != 0);
                if (bits == 0)
                    return;
                if (at + size > d.Length)
                    throw new FormatException($"the entry ends inside a {typeof(T).Name} value at byte {at}");
                _pairs.Add((bits, read(d.Slice(at, size))));
                at += size;
            }
        }

        /// <summary>The value for a face (the last pair that names it wins, as in the viewer), or the default.</summary>
        public T Get(int? face)
        {
            if (face is null)
                return _default;
            for (int i = _pairs.Count - 1; i >= 0; i--)
                if ((_pairs[i].Bits & (1u << face.Value)) != 0)
                    return _pairs[i].Value;
            return _default;
        }
    }
}
