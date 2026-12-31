using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace SDPhotoImport;

/// <summary>Reads the EXIF "date taken" from CR3, JPEG and TIFF-based raw files.</summary>
public static class CaptureDate
{
    const ushort TagExifIfd = 0x8769;
    const ushort TagDateTimeOriginal = 0x9003;
    const ushort TagSubSecOriginal = 0x9291;

    // The uuid box inside "moov" where Canon stores the CMT1..CMT4 EXIF blocks.
    static readonly byte[] CanonUuid = Convert.FromHexString("85C0B687820F11E08111F4CE462B6A48");

    /// <summary>Returns null when the file has no readable capture date.</summary>
    public static DateTime? Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024);
        return Read(stream);
    }

    public static DateTime? Read(Stream stream)
    {
        try
        {
            Span<byte> head = stackalloc byte[12];
            stream.Position = 0;
            stream.ReadExactly(head);
            if (head[0] == 0xFF && head[1] == 0xD8) return ReadJpeg(stream);
            if (head[4..8].SequenceEqual("ftyp"u8)) return ReadCr3(stream);
            if (head[..2].SequenceEqual("II"u8) || head[..2].SequenceEqual("MM"u8)) return ReadTiff(stream, 0);
            return null;
        }
        catch (EndOfStreamException) { return null; }   // truncated or damaged file
        catch (ArgumentOutOfRangeException) { return null; } // offsets that make no sense
    }

    static DateTime? ReadCr3(Stream s)
    {
        if (FindBox(s, 0, s.Length, "moov"u8) is not { } moov) return null;
        long pos = moov.Start;
        while (NextBox(s, pos, moov.End) is { } box)
        {
            if (box.Type.AsSpan().SequenceEqual("uuid"u8))
            {
                var id = new byte[16];
                s.Position = box.Start;
                s.ReadExactly(id);
                if (id.AsSpan().SequenceEqual(CanonUuid)
                    && FindBox(s, box.Start + 16, box.End, "CMT2"u8) is { } cmt2)
                    return ReadTiff(s, cmt2.Start);
            }
            pos = box.End;
        }
        return null;
    }

    readonly record struct Box(byte[] Type, long Start, long End);

    static Box? FindBox(Stream s, long pos, long end, ReadOnlySpan<byte> type)
    {
        while (NextBox(s, pos, end) is { } box)
        {
            if (box.Type.AsSpan().SequenceEqual(type)) return box;
            pos = box.End;
        }
        return null;
    }

    static Box? NextBox(Stream s, long pos, long end)
    {
        if (pos + 8 > end) return null;
        Span<byte> h = stackalloc byte[8];
        s.Position = pos;
        s.ReadExactly(h);
        long size = BinaryPrimitives.ReadUInt32BigEndian(h);
        var type = h[4..8].ToArray();
        int header = 8;
        if (size == 1)
        {
            s.ReadExactly(h);
            size = BinaryPrimitives.ReadInt64BigEndian(h);
            header = 16;
        }
        else if (size == 0) size = end - pos;
        if (size < header || size > end - pos) return null;
        return new Box(type, pos + header, pos + size);
    }

    static DateTime? ReadJpeg(Stream s)
    {
        long pos = 2;
        Span<byte> h = stackalloc byte[4];
        Span<byte> id = stackalloc byte[6];
        while (true)
        {
            s.Position = pos;
            s.ReadExactly(h);
            if (h[0] != 0xFF) return null;
            if (h[1] == 0xFF) { pos++; continue; }          // padding
            if (h[1] is 0xDA or 0xD9) return null;          // image data starts: no EXIF
            int length = BinaryPrimitives.ReadUInt16BigEndian(h[2..]);
            if (length < 2) return null;
            if (h[1] == 0xE1 && length >= 8)
            {
                s.ReadExactly(id);
                if (id.SequenceEqual("Exif\0\0"u8)) return ReadTiff(s, pos + 10);
            }
            pos += 2 + length;
        }
    }

    /// <summary>Looks for the date in the first directory, then in the EXIF directory it points to.</summary>
    static DateTime? ReadTiff(Stream s, long origin)
    {
        Span<byte> h = stackalloc byte[8];
        s.Position = origin;
        s.ReadExactly(h);
        bool little = h[0] == (byte)'I';
        long ifd = origin + U32(h[4..], little);
        for (int hop = 0; hop < 2; hop++)
        {
            var (date, subSec, exifOffset) = ReadDirectory(s, origin, ifd, little);
            if (Parse(date, subSec) is { } taken) return taken;
            if (exifOffset == 0) return null;
            ifd = origin + exifOffset;
        }
        return null;
    }

    static (string? Date, string? SubSec, long ExifOffset) ReadDirectory(Stream s, long origin, long ifd, bool little)
    {
        Span<byte> two = stackalloc byte[2];
        s.Position = ifd;
        s.ReadExactly(two);
        var entries = new byte[U16(two, little) * 12];
        s.ReadExactly(entries);

        string? date = null, subSec = null;
        long exif = 0;
        for (int i = 0; i < entries.Length; i += 12)
        {
            var e = entries.AsSpan(i, 12);
            switch (U16(e, little))
            {
                case TagExifIfd: exif = U32(e[8..], little); break;
                case TagDateTimeOriginal: date = Ascii(s, origin, e, little); break;
                case TagSubSecOriginal: subSec = Ascii(s, origin, e, little); break;
            }
        }
        return (date, subSec, exif);
    }

    static string Ascii(Stream s, long origin, ReadOnlySpan<byte> entry, bool little)
    {
        int count = (int)Math.Min(U32(entry[4..], little), 64);
        var data = new byte[count];
        if (count <= 4) entry.Slice(8, count).CopyTo(data);
        else
        {
            s.Position = origin + U32(entry[8..], little);
            s.ReadExactly(data);
        }
        return Encoding.ASCII.GetString(data).TrimEnd('\0', ' ');
    }

    static DateTime? Parse(string? date, string? subSec)
    {
        if (!DateTime.TryParseExact(date, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var taken) || taken.Year < 1980) return null;
        if (!string.IsNullOrEmpty(subSec) && subSec.Length <= 7 && subSec.All(char.IsAsciiDigit))
            taken = taken.AddTicks(long.Parse(subSec.PadRight(7, '0'), CultureInfo.InvariantCulture));
        return taken;
    }

    static ushort U16(ReadOnlySpan<byte> b, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b);

    static uint U32(ReadOnlySpan<byte> b, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b);
}
