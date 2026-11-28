using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;

namespace TorTunes.Core.Audio;

/// <summary>
/// Computes a hash of a file's audio only, ignoring tag blocks, so tag edits never change it (SPEC §7.4).
/// FLAC: the STREAMINFO MD5 of the decoded audio. Others: xxHash128 over the audio data regions.
/// </summary>
public static class AudioHasher
{
    private const int BufferSize = 1 << 20;

    public static string Compute(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            BufferSize, FileOptions.SequentialScan);
        return Compute(fs, Path.GetExtension(path));
    }

    public static string Compute(Stream s, string extension)
    {
        var magic = new byte[12];
        s.Position = 0;
        int n = ReadFull(s, magic, 0, magic.Length);
        s.Position = 0;

        if (n >= 4 && (Ascii(magic, 0, 4) == "fLaC" || (Ascii(magic, 0, 3) == "ID3" && extension.Equals(".flac", StringComparison.OrdinalIgnoreCase))))
            return Flac(s);
        if (n >= 12 && Ascii(magic, 0, 4) == "RIFF" && Ascii(magic, 8, 4) == "WAVE")
            return Chunks(s, littleEndian: true, "fmt ", "data");
        if (n >= 12 && Ascii(magic, 0, 4) == "FORM" && Ascii(magic, 8, 3) == "AIF")
            return Chunks(s, littleEndian: false, "COMM", "SSND");
        if (n >= 8 && Ascii(magic, 4, 4) == "ftyp")
            return Mp4(s);
        if (n >= 4 && Ascii(magic, 0, 4) == "OggS")
            return Ogg(s);
        return Stripped(s);
    }

    // ---------- FLAC ----------

    private static string Flac(Stream s)
    {
        long start = SkipId3v2(s);
        s.Position = start;
        var hdr = new byte[4];
        ReadExact(s, hdr);
        if (Ascii(hdr, 0, 4) != "fLaC") return Stripped(s);

        byte[]? md5 = null;
        bool last = false;
        while (!last)
        {
            ReadExact(s, hdr);
            last = (hdr[0] & 0x80) != 0;
            int type = hdr[0] & 0x7F;
            int len = (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];
            if (type == 0 && len >= 34)
            {
                var info = new byte[len];
                ReadExact(s, info);
                md5 = info[18..34];
            }
            else
            {
                s.Position += len;
            }
        }

        if (md5 != null && md5.Any(b => b != 0))
            return "flacmd5:" + Convert.ToHexStringLower(md5);

        // Encoder did not store an MD5: hash the frames instead.
        long audioStart = s.Position;
        long audioEnd = EndWithoutTrailingTags(s);
        var h = new XxHash128();
        HashRange(s, audioStart, audioEnd - audioStart, h);
        return "xx:" + Convert.ToHexStringLower(h.GetCurrentHash());
    }

    // ---------- RIFF / AIFF ----------

    private static string Chunks(Stream s, bool littleEndian, params string[] wanted)
    {
        var h = new XxHash128();
        var hdr = new byte[8];
        s.Position = 12;
        bool any = false;
        while (s.Position + 8 <= s.Length)
        {
            ReadExact(s, hdr);
            string id = Ascii(hdr, 0, 4);
            long size = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(4)) : BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(4));
            long dataStart = s.Position;
            size = Math.Min(size, s.Length - dataStart);
            if (wanted.Contains(id))
            {
                h.Append(hdr.AsSpan(0, 4));
                HashRange(s, dataStart, size, h);
                any = true;
            }
            s.Position = dataStart + size + (size & 1); // chunks are word-aligned
        }
        return any ? "xx:" + Convert.ToHexStringLower(h.GetCurrentHash()) : Stripped(s);
    }

    // ---------- MP4 / M4A ----------

    private static string Mp4(Stream s)
    {
        var h = new XxHash128();
        var hdr = new byte[8];
        var ext = new byte[8];
        s.Position = 0;
        bool any = false;
        while (s.Position + 8 <= s.Length)
        {
            long boxStart = s.Position;
            ReadExact(s, hdr);
            long size = BinaryPrimitives.ReadUInt32BigEndian(hdr);
            string type = Ascii(hdr, 4, 4);
            long headerLen = 8;
            if (size == 1)
            {
                ReadExact(s, ext);
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(ext);
                headerLen = 16;
            }
            else if (size == 0)
            {
                size = s.Length - boxStart;
            }
            if (size < headerLen) break;
            if (type == "mdat")
            {
                HashRange(s, boxStart + headerLen, Math.Min(size - headerLen, s.Length - boxStart - headerLen), h);
                any = true;
            }
            s.Position = boxStart + size;
        }
        return any ? "xx:" + Convert.ToHexStringLower(h.GetCurrentHash()) : Stripped(s);
    }

    // ---------- Ogg (Vorbis / Opus) ----------

    private static string Ogg(Stream s)
    {
        var h = new XxHash128();
        var hdr = new byte[27];
        var seg = new byte[255];
        s.Position = 0;
        int headerPackets = -1; // unknown until first packet is seen
        int packetsDone = 0;
        bool firstPage = true;

        while (s.Position + 27 <= s.Length)
        {
            ReadExact(s, hdr);
            if (Ascii(hdr, 0, 4) != "OggS") break;
            int nSeg = hdr[26];
            ReadExact(s, seg.AsSpan(0, nSeg));
            int payload = 0;
            int packetEnds = 0;
            for (int i = 0; i < nSeg; i++)
            {
                payload += seg[i];
                if (seg[i] < 255) packetEnds++;
            }
            long payloadStart = s.Position;

            if (firstPage)
            {
                var peek = new byte[Math.Min(payload, 8)];
                ReadExact(s, peek);
                string sig = Encoding.ASCII.GetString(peek);
                headerPackets = sig.StartsWith("OpusHead") ? 2 : sig.Length >= 7 && sig[1..7] == "vorbis" ? 3 : 0;
                firstPage = false;
            }

            if (packetsDone >= headerPackets)
            {
                // Audio pages: hash payload only (page headers hold checksums/sequence numbers that change on retag).
                HashRange(s, payloadStart, payload, h);
            }
            packetsDone += packetEnds;
            s.Position = payloadStart + payload;
        }
        return "xx:" + Convert.ToHexStringLower(h.GetCurrentHash());
    }

    // ---------- MP3 and anything else: strip ID3v2 / APE / ID3v1 ----------

    private static string Stripped(Stream s)
    {
        long start = SkipId3v2(s);
        long end = EndWithoutTrailingTags(s);
        var h = new XxHash128();
        if (end > start) HashRange(s, start, end - start, h);
        return "xx:" + Convert.ToHexStringLower(h.GetCurrentHash());
    }

    /// <summary>Returns the offset just past any leading ID3v2 tags (there can be more than one).</summary>
    private static long SkipId3v2(Stream s)
    {
        long pos = 0;
        var hdr = new byte[10];
        while (true)
        {
            s.Position = pos;
            if (ReadFull(s, hdr, 0, 10) < 10 || Ascii(hdr, 0, 3) != "ID3") return pos;
            int size = (hdr[6] & 0x7F) << 21 | (hdr[7] & 0x7F) << 14 | (hdr[8] & 0x7F) << 7 | (hdr[9] & 0x7F);
            bool footer = (hdr[5] & 0x10) != 0;
            pos += 10 + size + (footer ? 10 : 0);
        }
    }

    /// <summary>Returns the end offset of audio data, excluding a trailing ID3v1 tag and APEv2 tag.</summary>
    private static long EndWithoutTrailingTags(Stream s)
    {
        long end = s.Length;
        var buf = new byte[32];

        // ID3v1 "TAG" (128 bytes), possibly preceded by an extended "TAG+" block (227 bytes)
        if (end >= 128)
        {
            s.Position = end - 128;
            ReadFull(s, buf, 0, 3);
            if (Ascii(buf, 0, 3) == "TAG")
            {
                end -= 128;
                if (end >= 227)
                {
                    s.Position = end - 227;
                    ReadFull(s, buf, 0, 4);
                    if (Ascii(buf, 0, 4) == "TAG+") end -= 227;
                }
            }
        }

        // APEv2 footer
        if (end >= 32)
        {
            s.Position = end - 32;
            ReadFull(s, buf, 0, 32);
            if (Ascii(buf, 0, 8) == "APETAGEX")
            {
                long tagSize = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(12)); // items + footer
                uint flags = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(20));
                bool hasHeader = (flags & 0x80000000) != 0;
                long total = tagSize + (hasHeader ? 32 : 0);
                if (total <= end) end -= total;
            }
        }
        return end;
    }

    // ---------- helpers ----------

    private static void HashRange(Stream s, long start, long length, XxHash128 h)
    {
        if (length <= 0) return;
        s.Position = start;
        var buf = System.Buffers.ArrayPool<byte>.Shared.Rent((int)Math.Min(BufferSize, length));
        try
        {
            long remaining = length;
            while (remaining > 0)
            {
                int want = (int)Math.Min(buf.Length, remaining);
                int got = s.Read(buf, 0, want);
                if (got <= 0) break;
                h.Append(buf.AsSpan(0, got));
                remaining -= got;
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buf);
        }
    }

    private static string Ascii(byte[] b, int offset, int count) => Encoding.ASCII.GetString(b, offset, count);

    private static int ReadFull(Stream s, byte[] buf, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int got = s.Read(buf, offset + total, count - total);
            if (got <= 0) break;
            total += got;
        }
        return total;
    }

    private static void ReadExact(Stream s, Span<byte> buf)
    {
        s.ReadExactly(buf);
    }
}
