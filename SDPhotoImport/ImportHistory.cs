using System.Text;

namespace SDPhotoImport;

/// <summary>What is known about an earlier import. Both are null for imports made before Verify existed.</summary>
public sealed record ImportRecord(string? Hash, string? Path);

/// <summary>
/// Remembers every imported file, so it isn't offered again even after you move or edit it,
/// and the last number used each day, so a later transfer never reuses the number of a deleted photo.
/// </summary>
/// <remarks>
/// One line per event, only ever added to:
///   name|size|taken|sha256|saved path    imported (older versions wrote only the first three)
///   -name|size|taken                     no longer counts as imported
///   #2026-12-30 023                      highest number used that day
/// </remarks>
public sealed class ImportHistory
{
    readonly string _path;
    readonly Dictionary<string, ImportRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<DateOnly, int> _lastNumbers = [];

    public ImportHistory(string folder)
    {
        _path = Path.Combine(folder, "history.txt");
        if (!File.Exists(_path)) return;
        foreach (var line in File.ReadLines(_path))
        {
            if (line.StartsWith('#')) { RememberNumber(line[1..]); continue; }
            bool forget = line.StartsWith('-') && line.Count(c => c == '|') == 2;
            var parts = (forget ? line[1..] : line).Split('|', 5);
            if (parts.Length < 3) continue; // cut short by a power failure
            var key = string.Join('|', parts[..3]);
            if (forget) _records.Remove(key);
            else _records[key] = parts.Length == 5 && parts[3].Length == 64 ? new(parts[3], parts[4]) : new(null, null);
        }
    }

    public bool Contains(MediaFile file) => _records.ContainsKey(file.Key);

    public ImportRecord? Find(MediaFile file) => _records.GetValueOrDefault(file.Key);

    /// <summary>Returns 0 if no numbered photo was imported for the day.</summary>
    public int LastNumber(DateOnly day) => _lastNumbers.GetValueOrDefault(day);

    public void Add(PlannedCopy copy, string hash)
    {
        var record = new ImportRecord(hash, copy.Destination);
        var lines = new List<string>();
        if (Find(copy.Source) != record) lines.Add($"{copy.Source.Key}|{hash}|{copy.Destination}");
        _records[copy.Source.Key] = record;
        var name = Path.GetFileNameWithoutExtension(copy.Name);
        if (RememberNumber(name)) lines.Add("#" + name);
        Append(lines);
    }

    /// <summary>Makes files count as new again, so they can be copied a second time.</summary>
    public void Forget(IEnumerable<MediaFile> files) =>
        Append([.. files.Where(f => _records.Remove(f.Key)).Select(f => "-" + f.Key)]);

    void Append(IReadOnlyCollection<string> lines)
    {
        if (lines.Count == 0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var stream = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        var text = string.Concat(lines.Select(l => l + Environment.NewLine));
        if (stream.Length > 0)
        {
            // If a power failure cut the last line short, don't let the new one run into it.
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n') text = Environment.NewLine + text;
        }
        stream.Write(Encoding.UTF8.GetBytes(text));
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Returns true if the name holds a higher number than any seen before for its day.</summary>
    bool RememberNumber(string name)
    {
        if (ImportPlanner.ParseNumber(name) is not var (day, number) || number <= LastNumber(day)) return false;
        _lastNumbers[day] = number;
        return true;
    }
}
