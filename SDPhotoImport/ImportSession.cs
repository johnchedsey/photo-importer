using System.Text.Json;

namespace SDPhotoImport;

/// <summary>
/// The list of files in an import that hasn't finished, with the names they were given.
/// It is saved when an import starts and removed when it ends, so if it is still there, something went wrong.
/// </summary>
public sealed class ImportSession
{
    public required string Destination { get; init; }
    public required bool Rename { get; init; }
    /// <summary>False after a deliberate cancel. The names are still kept for the remaining files.</summary>
    public bool AutoResume { get; init; } = true;
    /// <summary>File key to path inside the destination, such as "2026-12-30\2026-12-30 012.CR3".</summary>
    public required Dictionary<string, string> Files { get; init; }

    static string FilePath(string folder) => Path.Combine(folder, "session.json");

    public static ImportSession For(IEnumerable<PlannedCopy> plan, string destination, bool rename, bool autoResume = true) => new()
    {
        Destination = destination,
        Rename = rename,
        AutoResume = autoResume,
        Files = plan.GroupBy(p => p.Source.Key).ToDictionary(g => g.Key, g => Path.GetRelativePath(destination, g.First().Destination))
    };

    public static ImportSession? Load(string folder)
    {
        try { return JsonSerializer.Deserialize<ImportSession>(File.ReadAllText(FilePath(folder))); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var temp = FilePath(folder) + ".new";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(stream, this);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, FilePath(folder), overwrite: true); // replaces the old list in one step
    }

    /// <summary>
    /// Keeps the list on disk while an import runs. A crash or power failure leaves it there, ready to resume.
    /// </summary>
    /// <param name="previous">The unfinished import being resumed, if any, so its finished files stay counted.</param>
    public static ImportResult Track(string folder, IReadOnlyList<PlannedCopy> plan, string destination, bool rename,
        ImportSession? previous, Func<ImportResult> run)
    {
        ImportSession Current(bool autoResume)
        {
            var session = For(plan, destination, rename, autoResume);
            foreach (var (key, path) in previous?.Files ?? []) session.Files.TryAdd(key, path);
            return session;
        }

        try { Current(autoResume: true).Save(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // import anyway, just without resume

        var result = run();

        try
        {
            if (result.Cancelled) Current(autoResume: false).Save(folder);
            else if (result.StoppedBecause == null) Clear(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return result;
    }

    public static void Clear(string folder) => File.Delete(FilePath(folder));

    /// <summary>True if the user hasn't chosen a different folder or naming since the import started.</summary>
    public bool Fits(Settings settings) =>
        Rename == settings.Rename && Destination.Equals(settings.Destination, StringComparison.OrdinalIgnoreCase);

    public List<MediaFile> FilesOn(IEnumerable<MediaFile> card) => [.. card.Where(f => Files.ContainsKey(f.Key))];

    /// <summary>The names promised to the files, by file key.</summary>
    public Dictionary<string, string> Names() => Files.ToDictionary(f => f.Key, f => Path.GetFileName(f.Value));

    /// <summary>Removes half-written copies left by a crash or power failure. Touches only names on this list.</summary>
    public void RemoveLeftovers()
    {
        foreach (var file in Files.Values)
        {
            try { File.Delete(Path.Combine(Destination, file) + Importer.TempSuffix); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
