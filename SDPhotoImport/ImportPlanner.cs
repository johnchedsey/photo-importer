using System.Globalization;
using System.Text.RegularExpressions;

namespace SDPhotoImport;

public sealed record PlannedCopy(MediaFile Source, string Folder, string Name)
{
    public string Destination => Path.Combine(Folder, Name);
}

public static class ImportPlanner
{
    // Windows marks files that OneDrive keeps online only. Opening one would download it.
    const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    static readonly EnumerationOptions AllFiles = new() { AttributesToSkip = 0 };

    public static bool IsOnlineOnly(FileInfo file) => (file.Attributes & OnlineOnly) != 0;

    public static string DayName(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string DayFolder(string destination, DateOnly day) => Path.Combine(destination, DayName(day));

    /// <summary>Splits a card's files into those still to import and those already on the PC.</summary>
    public static (List<MediaFile> New, List<MediaFile> Imported) SplitNew(
        IEnumerable<MediaFile> files, string destination, ImportHistory history)
    {
        var fresh = new List<MediaFile>();
        var imported = new List<MediaFile>();
        foreach (var day in files.GroupBy(f => f.Day))
        {
            var unknown = new List<MediaFile>();
            foreach (var file in day) (history.Contains(file) ? imported : unknown).Add(file);

            var existing = ExistingFiles(DayFolder(destination, day.Key));
            var sizesOnCard = unknown.CountBy(f => f.Size).ToDictionary();
            foreach (var file in unknown)
            {
                var match = TakeSamePhoto(file, existing, sizesOnCard[file.Size] == 1);
                (match != null ? imported : fresh).Add(file);
            }
        }
        return (fresh, imported);
    }

    /// <summary>
    /// Finds the PC copy of a file and takes it off the list, since each can account for only one file on the card.
    /// </summary>
    public static FileInfo? TakeSamePhoto(MediaFile file, List<FileInfo> existing, bool sizeIsUnique)
    {
        int match = existing.FindIndex(e => IsSamePhoto(file, e, sizeIsUnique));
        if (match < 0) return null;
        var found = existing[match];
        existing.RemoveAt(match);
        return found;
    }

    public static List<FileInfo> ExistingFiles(string folder) =>
        Directory.Exists(folder) ? [.. new DirectoryInfo(folder).EnumerateFiles("*", AllFiles)] : [];

    static bool IsSamePhoto(MediaFile file, FileInfo existing, bool sizeIsUnique)
    {
        if (existing.Length != file.Size
            || !existing.Extension.Equals(Path.GetExtension(file.Path), StringComparison.OrdinalIgnoreCase)) return false;
        // Without a date to compare, trust an exact size match only if no other file on the card shares it.
        if (file.DateFromFile || IsOnlineOnly(existing)) return sizeIsUnique;
        try { return CaptureDate.Read(existing.FullName) == file.Taken; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Decides the folder and name for each file. Never returns a path that already exists.</summary>
    /// <param name="promised">Names files should get if they're still free, by file key. Used when resuming.</param>
    public static List<PlannedCopy> Plan(IEnumerable<MediaFile> files, string destination, bool rename,
        ImportHistory history, IReadOnlyDictionary<string, string>? promised = null)
    {
        promised ??= new Dictionary<string, string>();
        var plan = new List<PlannedCopy>();
        foreach (var day in files.GroupBy(f => f.Day).OrderBy(g => g.Key))
        {
            var folder = DayFolder(destination, day.Key);
            var taken = new HashSet<string>(ExistingFiles(folder).Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            var keep = day.Select(f => (File: f, Name: promised.GetValueOrDefault(f.Key)))
                .Where(k => k.Name != null && taken.Add(k.Name))
                .ToDictionary(k => k.File, k => k.Name!);

            int number = rename ? HighestNumber(folder, day.Key, history) : 0;
            foreach (var name in keep.Values)
                if (ParseNumber(name) is var (d, n) && d == day.Key) number = Math.Max(number, n);

            // A raw file and JPEG of one shot sit side by side with the same base name, and share a number.
            var shots = day
                .GroupBy(f => Path.ChangeExtension(f.Path, null), StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s.Min(f => f.Taken))
                .ThenBy(s => s.Key, StringComparer.OrdinalIgnoreCase);

            foreach (var shot in shots)
            {
                if (!shot.All(keep.ContainsKey)) number++;
                foreach (var file in shot.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (keep.TryGetValue(file, out var kept))
                    {
                        plan.Add(new PlannedCopy(file, folder, kept));
                        continue;
                    }
                    var name = rename
                        ? $"{DayName(day.Key)} {number:000}{Path.GetExtension(file.Path)}"
                        : file.Name;
                    name = MakeUnique(name, taken);
                    taken.Add(name);
                    plan.Add(new PlannedCopy(file, folder, name));
                }
            }
        }
        return plan;
    }

    static string MakeUnique(string name, HashSet<string> taken)
    {
        var candidate = name;
        for (int i = 2; taken.Contains(candidate); i++)
            candidate = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
        return candidate;
    }

    /// <summary>Reads the day and number from a name like "2026-12-30 023".</summary>
    public static (DateOnly Day, int Number)? ParseNumber(string name) =>
        Regex.Match(name, @"^(\d{4}-\d{2}-\d{2}) (\d{3,6})(?!\d)") is { Success: true } m
        && DateOnly.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? (day, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
            : null;

    /// <summary>
    /// Highest number used for the day: by files in the folder, by edits saved in its subfolders,
    /// or by an earlier transfer whose last photos have since been deleted.
    /// </summary>
    static int HighestNumber(string folder, DateOnly day, ImportHistory history)
    {
        if (!Directory.Exists(folder)) return 0;
        int inFolder = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = true })
            .Select(p => ParseNumber(Path.GetFileName(p)))
            .Select(n => n is var (d, number) && d == day ? number : 0)
            .DefaultIfEmpty(0).Max();
        return Math.Max(inFolder, history.LastNumber(day));
    }

    /// <summary>Turns "jpg, other edits" into folder names. Throws FormatException on a name Windows can't use.</summary>
    public static List<string> ParseSubfolders(string text)
    {
        var names = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var name in names)
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.'))
                throw new FormatException($"\"{name}\" can't be used as a folder name.");
        return names;
    }
}
