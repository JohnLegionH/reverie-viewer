// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Building;

/// <summary>
/// Counts what a model file's text holds, byte by byte and making nothing, before an XML or JSON reader takes it apart: a list of a hundred
/// million numbers fits in a file under the size limit and would cost gigabytes to read. A file far past what any model needs is refused.
/// </summary>
internal static class ModelMeasure
{
    /// <summary>The most values a glTF file's JSON may hold (its numbers are mostly in binary buffers); each costs the JSON reader memory of
    /// its own.</summary>
    public const long MaxJsonValues = 8_000_000;

    /// <summary>The most elements, attributes, comments and the like an XML model file may hold; the reader makes an object of each.</summary>
    public const long MaxXmlNodes = 2_000_000;

    /// <summary>Refuses XML that holds more than <see cref="MaxXmlNodes"/> nodes, or whose text (CDATA sections included) holds more words than
    /// a model file may cause work for. A character reference and a byte that is not ASCII count as a gap between words, so that a list is not
    /// hidden behind either.</summary>
    public static void Xml(ReadOnlySpan<byte> file)
    {
        long words = 0, nodes = 0;
        int at = 0;
        bool inWord = false, inData = false;
        while (at < file.Length)
        {
            byte b = file[at];
            if (inData && file[at..].StartsWith("]]>"u8)) { inData = false; inWord = false; at += 3; continue; }
            if (!inData && b == '<')
            {
                inWord = false;
                var rest = file[at..];
                if (!rest.StartsWith("</"u8) && ++nodes > MaxXmlNodes) throw new ModelFileTooLargeException();
                if (rest.StartsWith("<![CDATA["u8)) { inData = true; at += 9; continue; }
                if (rest.StartsWith("<!--"u8) || rest.StartsWith("<?"u8))
                {
                    var end = rest[1] == '!' ? "-->"u8 : "?>"u8;
                    int skip = rest[2..].IndexOf(end);
                    if (skip < 0) return;   // not XML: the reader says so
                    at += 2 + skip + end.Length;
                    continue;
                }
                // a tag, to its end: each quoted value in it is an attribute, and may itself hold the character that ends a tag
                for (at++; at < file.Length && file[at] != '>'; at++)
                {
                    if (file[at] is not ((byte)'"' or (byte)'\'')) continue;
                    if (++nodes > MaxXmlNodes) throw new ModelFileTooLargeException();
                    int close = file[(at + 1)..].IndexOf(file[at]);
                    if (close >= 0) at += close + 1;
                }
                at++;
                continue;
            }
            at++;
            if (b == 0) continue;   // every other byte of a UTF-16 file
            if (b is (byte)' ' or (>= 9 and <= 13) or (byte)'&' or (byte)';' or >= 0x80) { inWord = false; continue; }
            if (inWord) continue;
            inWord = true;
            if (++words > ModelWork.Limit) throw new ModelFileTooLargeException();
        }
    }

    /// <summary>Refuses JSON that holds more than <see cref="MaxJsonValues"/> values.</summary>
    public static void Json(ReadOnlySpan<byte> json)
    {
        long values = 0;
        bool inString = false;
        for (int i = 0; i < json.Length; i++)
        {
            byte b = json[i];
            if (inString)
            {
                if (b == '\\') i++;
                else if (b == '"') inString = false;
            }
            else if (b == '"') inString = true;
            else if (b is (byte)',' or (byte)'[' or (byte)'{' && ++values > MaxJsonValues)
                throw new ModelFileTooLargeException();
        }
    }
}
