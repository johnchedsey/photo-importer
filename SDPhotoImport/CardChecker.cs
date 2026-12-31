namespace SDPhotoImport;

public enum CheckStatus
{
    /// <summary>The PC copy is identical to the file on the card. Only these may be deleted.</summary>
    Match,
    NotImported,
    Missing,
    Changed,
    OnlineOnly,
    Unreadable
}

/// <param name="Copy">The PC copy that was compared, or null if there isn't one.</param>
public sealed record CheckedFile(MediaFile Source, CheckStatus Status, PlannedCopy? Copy);

/// <summary>Checks that every file on the card has an identical copy on the PC.</summary>
public static class CardChecker
{
    /// <remarks>
    /// Normally only the PC copy is read, and compared with the fingerprint taken from the card during the import.
    /// Files imported some other way have no fingerprint, so those are read from the card as well.
    /// </remarks>
    public static List<CheckedFile> Check(IReadOnlyList<MediaFile> card, string destination, ImportHistory history,
        IProgress<ImportProgress>? progress = null, CancellationToken cancel = default)
    {
        var copies = FindCopies(card, destination, history);
        var results = new List<CheckedFile>();
        long total = card.Sum(f => copies.ContainsKey(f) ? f.Size : 0), done = 0;
        var estimate = new TimeEstimator(total);
        var sameKey = card.CountBy(f => f.Key).ToDictionary();
        foreach (var file in card)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report(new ImportProgress(results.Count, card.Count, done, total, estimate.Update(done)));
            var record = history.Find(file);
            // If two files on the card look alike, one fingerprint can't speak for both, so read them from the card.
            var hash = sameKey[file.Key] == 1 ? record?.Hash : null;
            if (!copies.TryGetValue(file, out var copy))
            {
                results.Add(new CheckedFile(file, record == null ? CheckStatus.NotImported : CheckStatus.Missing, null));
                continue;
            }
            results.Add(new CheckedFile(file, Compare(file, copy, hash, cancel),
                new PlannedCopy(file, copy.DirectoryName!, copy.Name)));
            done += file.Size;
        }
        progress?.Report(new ImportProgress(card.Count, card.Count, total, total, TimeSpan.Zero));
        return results;
    }

    /// <summary>Uses the place each file was saved, or else looks for the same photo in its date folder.</summary>
    static Dictionary<MediaFile, FileInfo> FindCopies(IReadOnlyList<MediaFile> card, string destination, ImportHistory history)
    {
        var found = new Dictionary<MediaFile, FileInfo>();
        foreach (var file in card)
            if (history.Find(file)?.Path is { } path && new FileInfo(path) is { Exists: true } copy) found[file] = copy;

        var claimed = found.Values.Select(c => c.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var day in card.Where(f => !found.ContainsKey(f)).GroupBy(f => f.Day))
        {
            var existing = ImportPlanner.ExistingFiles(ImportPlanner.DayFolder(destination, day.Key));
            existing.RemoveAll(e => claimed.Contains(e.FullName));
            var sizes = day.CountBy(f => f.Size).ToDictionary();
            foreach (var file in day)
                if (ImportPlanner.TakeSamePhoto(file, existing, sizes[file.Size] == 1) is { } copy) found[file] = copy;
        }
        return found;
    }

    static CheckStatus Compare(MediaFile file, FileInfo copy, string? hash, CancellationToken cancel)
    {
        if (copy.Length != file.Size) return CheckStatus.Changed;
        if (ImportPlanner.IsOnlineOnly(copy)) return CheckStatus.OnlineOnly; // reading it would download it
        try
        {
            hash ??= Convert.ToHexString(Importer.HashFromDisk(file.Path, cancel));
            var same = Convert.ToHexString(Importer.HashFromDisk(copy.FullName, cancel)).Equals(hash, StringComparison.OrdinalIgnoreCase);
            return same ? CheckStatus.Match : CheckStatus.Changed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return CheckStatus.Unreadable; }
    }
}
