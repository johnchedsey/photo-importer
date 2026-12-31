using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace SDPhotoImport.Tests;

/// <summary>A temporary pretend card and PC folder, removed after each test.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("sdimport-").FullName;
    public string Card => Path.Combine(Root, "card");
    public string Pc => Path.Combine(Root, "pc");
    public string Data => Path.Combine(Root, "data");

    public Sandbox()
    {
        Directory.CreateDirectory(Path.Combine(Card, "DCIM", "100CANON"));
        Directory.CreateDirectory(Pc);
    }

    public string OnCard(string name, byte[] content, string folder = "100CANON")
    {
        var path = Path.Combine(Card, "DCIM", folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    public string OnPc(string relative, byte[]? content = null)
    {
        var path = Path.Combine(Pc, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content ?? [1]);
        return path;
    }

    public ImportHistory History() => new(Data);

    public List<PlannedCopy> Plan(bool rename = true) => ImportPlanner.Plan(CardScanner.Scan(Card), Pc, rename, History());

    public string[] PcFiles() => [.. Directory.GetFiles(Pc, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(Pc, p)).Order(StringComparer.Ordinal)];

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(Root, true);
    }
}

/// <summary>Builds tiny files with the same structure cameras use.</summary>
public static class Samples
{
    public static byte[] Tiff(string date, string? subSec = null, bool little = true, bool viaExifPointer = true)
    {
        var ms = new MemoryStream();
        void U16(int v) { var b = new byte[2]; if (little) BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v); else BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)v); ms.Write(b); }
        void U32(int v) { var b = new byte[4]; if (little) BinaryPrimitives.WriteInt32LittleEndian(b, v); else BinaryPrimitives.WriteInt32BigEndian(b, v); ms.Write(b); }

        ms.Write(little ? "II"u8 : "MM"u8); U16(42); U32(8);
        if (viaExifPointer) { U16(1); U16(0x8769); U16(4); U32(1); U32(26); U32(0); }
        int entries = subSec == null ? 1 : 2;
        int dataAt = (int)ms.Position + 2 + entries * 12 + 4;
        U16(entries);
        U16(0x9003); U16(2); U32(20); U32(dataAt);
        if (subSec != null) { U16(0x9291); U16(2); U32(subSec.Length + 1); ms.Write(Encoding.ASCII.GetBytes(subSec.PadRight(4, '\0'))); }
        U32(0);
        ms.Write(Encoding.ASCII.GetBytes(date + "\0"));
        return ms.ToArray();
    }

    public static byte[] Jpeg(string date, int padding = 100, string? subSec = null)
    {
        var tiff = Tiff(date, subSec, little: false);
        int length = tiff.Length + 8;
        return [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 9, 9, 0xFF, 0xE1, (byte)(length >> 8), (byte)length,
            .. "Exif\0\0"u8, .. tiff, 0xFF, 0xDA, .. Filler(padding, date)];
    }

    public static byte[] Cr3(string date, int padding = 100, string? subSec = null)
    {
        byte[] canon = [.. Convert.FromHexString("85C0B687820F11E08111F4CE462B6A48"),
            .. Box("CNCV", new byte[30]), .. Box("CMT1", Tiff("2001:01:01 01:01:01", viaExifPointer: false)[..8]),
            .. Box("CMT2", Tiff(date, subSec, viaExifPointer: false))];
        return [.. Box("ftyp", "crx isom"u8.ToArray()), .. Box("moov", [.. Box("free", new byte[5]), .. Box("uuid", canon)]),
            .. Box("mdat", Filler(padding, date))];
    }

    static byte[] Box(string type, byte[] content)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, content.Length + 8);
        return [.. size, .. Encoding.ASCII.GetBytes(type), .. content];
    }

    static byte[] Filler(int n, string seed)
    {
        var b = new byte[n];
        new Random(seed.Sum(c => c) + n).NextBytes(b);
        return b;
    }

    public static DateTime Date(string s) => DateTime.ParseExact(s, "yyyy:MM:dd HH:mm:ss.FFF", CultureInfo.InvariantCulture);
}
