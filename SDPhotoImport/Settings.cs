using System.Globalization;
using System.Text.Json;

namespace SDPhotoImport;

public sealed class Settings
{
    public string Destination { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    public bool Rename { get; set; } = true;
    public bool CreateSubfolders { get; set; } = true;
    public string Subfolders { get; set; } = "jpg, other edits";

    /// <summary>Where settings and history live. The variable lets tests use a separate folder.</summary>
    public static string DataFolder =>
        Environment.GetEnvironmentVariable("SDPHOTOIMPORT_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SDPhotoImport");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load(string folder)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path.Combine(folder, "settings.json"))) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "settings.json"), JsonSerializer.Serialize(this, Json));
    }
}

/// <summary>
/// Remembers every imported file, so it isn't offered again even after you move or edit it,
/// and the last number used each day, so a later transfer never reuses the number of a deleted photo.
/// </summary>
public sealed class ImportHistory
{
    readonly string _path;
    readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<DateOnly, int> _lastNumbers = [];

    public ImportHistory(string folder)
    {
        _path = Path.Combine(folder, "history.txt");
        if (!File.Exists(_path)) return;
        foreach (var line in File.ReadLines(_path))
            if (line.StartsWith('#')) RememberNumber(line[1..]); // "#2026-12-30 023"
            else _keys.Add(line);
    }

    static string Key(MediaFile f) => string.Create(CultureInfo.InvariantCulture, $"{f.Name}|{f.Size}|{f.Taken:yyyy-MM-ddTHH:mm:ss.fffffff}");

    public bool Contains(MediaFile file) => _keys.Contains(Key(file));

    /// <summary>Returns 0 if no numbered photo was imported for the day.</summary>
    public int LastNumber(DateOnly day) => _lastNumbers.GetValueOrDefault(day);

    public void Add(PlannedCopy copy)
    {
        var lines = new List<string>();
        if (_keys.Add(Key(copy.Source))) lines.Add(Key(copy.Source));
        var name = Path.GetFileNameWithoutExtension(copy.Name);
        if (RememberNumber(name)) lines.Add("#" + name);
        if (lines.Count == 0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.AppendAllLines(_path, lines);
    }

    /// <summary>Returns true if the name holds a higher number than any seen before for its day.</summary>
    bool RememberNumber(string name)
    {
        if (ImportPlanner.ParseNumber(name) is not var (day, number) || number <= LastNumber(day)) return false;
        _lastNumbers[day] = number;
        return true;
    }
}
