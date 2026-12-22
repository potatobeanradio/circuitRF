// brief-wsc — a TrueType font cut down to the glyphs one capture uses, for embedding in its SVG.
//
// Glyph ids are kept as they are: every glyph the capture does not use is left in place with no outline, so cmap, hmtx
// and every other table indexed by glyph id stay valid unchanged. Only glyf and loca are rewritten. The layout tables
// (GSUB, GPOS, kern and their kin) are dropped, because the SVG positions every character itself, and a version-2 post
// table loses its glyph names. A composite glyph keeps the glyphs it is built from.
//
// Framework-free, so the test suite runs it with no UI platform.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CircuitRF.Ui.Capture;

public static class TrueTypeSubset
{
    /// <summary>Tables a viewer does not need when every character's position is given.</summary>
    private static readonly HashSet<string> Dropped =
        ["GSUB", "GPOS", "GDEF", "kern", "DSIG", "hdmx", "LTSH", "VDMX", "morx", "kerx", "JSTF", "BASE", "MATH", "STAT"];

    /// <summary>
    /// <paramref name="font"/> holding only <paramref name="glyphs"/> (and the empty glyph 0), or null when it is not an
    /// outline-in-glyf TrueType font, cannot be read, or its embedding permission is restricted.
    /// </summary>
    public static byte[]? Subset(byte[] font, IEnumerable<ushort> glyphs)
    {
        try
        {
            var tables = ReadTables(font);
            if (tables is null || !tables.ContainsKey("glyf") || !tables.ContainsKey("loca")
                || !tables.TryGetValue("head", out var head) || !tables.TryGetValue("maxp", out var maxp)) return null;
            if (!Embeddable(tables)) return null;

            bool longLoca = BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(50)) == 1;
            int count = BinaryPrimitives.ReadUInt16BigEndian(maxp.AsSpan(4));
            var loca = ReadLoca(tables["loca"], count, longLoca);
            byte[] glyf = tables["glyf"];

            var keep = new HashSet<int> { 0 };
            var pending = new Stack<int>(glyphs.Select(g => (int)g).Where(g => g < count));
            while (pending.Count > 0)
            {
                int g = pending.Pop();
                if (!keep.Add(g) && g != 0) continue;
                foreach (int part in Components(glyf, loca[g], loca[g + 1]))
                    if (part < count && !keep.Contains(part)) pending.Push(part);
            }

            var newGlyf = new MemoryStream();
            var offsets = new int[count + 1];
            for (int g = 0; g < count; g++)
            {
                offsets[g] = (int)newGlyf.Length;
                if (!keep.Contains(g) || loca[g + 1] <= loca[g]) continue;
                newGlyf.Write(glyf, loca[g], loca[g + 1] - loca[g]);
                while (newGlyf.Length % 4 != 0) newGlyf.WriteByte(0);
            }
            offsets[count] = (int)newGlyf.Length;

            tables["glyf"] = newGlyf.ToArray();
            tables["loca"] = WriteLoca(offsets, longLoca);
            foreach (var tag in Dropped) tables.Remove(tag);
            if (tables.TryGetValue("post", out var post) && post.Length >= 32
                && BinaryPrimitives.ReadUInt32BigEndian(post) == 0x00020000)
            {
                var v3 = post[..32];
                BinaryPrimitives.WriteUInt32BigEndian(v3, 0x00030000);
                tables["post"] = v3;
            }
            return Write(tables);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>OS/2 fsType: a restricted-licence font (bits 0-3 equal to 2) may not be embedded.</summary>
    private static bool Embeddable(Dictionary<string, byte[]> tables)
        => !tables.TryGetValue("OS/2", out var os2) || os2.Length < 10
           || (BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(8)) & 0x000F) != 0x0002;

    private static Dictionary<string, byte[]>? ReadTables(byte[] font)
    {
        uint version = BinaryPrimitives.ReadUInt32BigEndian(font);
        if (version != 0x00010000 && version != 0x74727565) return null;  // 1.0 or 'true'; not CFF, not a collection
        int n = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var tables = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            int rec = 12 + 16 * i;
            string tag = System.Text.Encoding.ASCII.GetString(font, rec, 4);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(rec + 8));
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(rec + 12));
            tables[tag] = font.AsSpan(offset, length).ToArray();
        }
        return tables;
    }

    private static int[] ReadLoca(byte[] loca, int count, bool longLoca)
    {
        var offsets = new int[count + 1];
        for (int i = 0; i <= count; i++)
            offsets[i] = longLoca
                ? (int)BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan(4 * i))
                : BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan(2 * i)) * 2;
        return offsets;
    }

    private static byte[] WriteLoca(int[] offsets, bool longLoca)
    {
        var bytes = new byte[offsets.Length * (longLoca ? 4 : 2)];
        for (int i = 0; i < offsets.Length; i++)
            if (longLoca) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4 * i), (uint)offsets[i]);
            else BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2 * i), (ushort)(offsets[i] / 2));
        return bytes;
    }

    /// <summary>The glyphs a composite glyph is built from; none for a simple or empty one.</summary>
    private static IEnumerable<int> Components(byte[] glyf, int start, int end)
    {
        if (end - start < 10 || BinaryPrimitives.ReadInt16BigEndian(glyf.AsSpan(start)) >= 0) yield break;
        int p = start + 10;
        ushort flags;
        do
        {
            flags = BinaryPrimitives.ReadUInt16BigEndian(glyf.AsSpan(p));
            yield return BinaryPrimitives.ReadUInt16BigEndian(glyf.AsSpan(p + 2));
            p += 4 + ((flags & 0x0001) != 0 ? 4 : 2);
            if ((flags & 0x0008) != 0) p += 2;
            else if ((flags & 0x0040) != 0) p += 4;
            else if ((flags & 0x0080) != 0) p += 8;
        } while ((flags & 0x0020) != 0 && p < end);
    }

    private static byte[] Write(Dictionary<string, byte[]> tables)
    {
        var tags = tables.Keys.OrderBy(t => t, StringComparer.Ordinal).ToList();
        int n = tags.Count;
        int entrySelector = (int)Math.Floor(Math.Log2(n));
        int searchRange = (1 << entrySelector) * 16;

        int offset = 12 + 16 * n;
        var placed = new List<(string Tag, int Offset, byte[] Data)>();
        foreach (var tag in tags)
        {
            placed.Add((tag, offset, tables[tag]));
            offset += (tables[tag].Length + 3) & ~3;
        }

        var font = new byte[offset];
        BinaryPrimitives.WriteUInt32BigEndian(font, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(4), (ushort)n);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(6), (ushort)searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(8), (ushort)entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(10), (ushort)(n * 16 - searchRange));

        int headOffset = -1;
        for (int i = 0; i < n; i++)
        {
            var (tag, at, data) = placed[i];
            if (tag == "head")
            {
                headOffset = at;
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 0);  // checkSumAdjustment, set below
            }
            data.CopyTo(font, at);
            int rec = 12 + 16 * i;
            System.Text.Encoding.ASCII.GetBytes(tag, 0, 4, font, rec);
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(rec + 4), Checksum(font.AsSpan(at, (data.Length + 3) & ~3)));
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(rec + 8), (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(rec + 12), (uint)data.Length);
        }
        if (headOffset >= 0)
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(headOffset + 8), unchecked(0xB1B0AFBA - Checksum(font)));
        return font;
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (int i = 0; i + 3 < data.Length; i += 4) sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data[i..]));
        return sum;
    }
}
