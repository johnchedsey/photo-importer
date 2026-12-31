namespace SDPhotoImport;

/// <summary>Wording shared by the screens.</summary>
public static class Wording
{
    public static string Count(int n, string noun) => $"{n:N0} {noun}{(n == 1 ? "" : "s")}";

    public static string Media(IReadOnlyCollection<MediaFile> files, string adjective = "")
    {
        int photos = files.Count(f => f.Kind == MediaKind.Photo), videos = files.Count - photos;
        var parts = new List<string>();
        if (photos > 0 || videos == 0) parts.Add(Count(photos, adjective + "photo"));
        if (videos > 0) parts.Add(Count(videos, (photos > 0 ? "" : adjective) + "video"));
        return string.Join(" and ", parts);
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        _ => $"{Math.Ceiling(bytes / 1024.0):0} KB"
    };

    public static string TimeLeft(TimeSpan? left)
    {
        if (left is not { } t) return "estimating time left";
        int s = (int)Math.Ceiling(t.TotalSeconds);
        if (s < 5) return "a few seconds left";
        if (s < 60) return $"about {(s + 4) / 5 * 5} s left";
        if (s < 600) return $"about {s / 60} min {s % 60 / 10 * 10} s left".Replace(" 0 s", "");
        if (s < 3600) return $"about {(s + 59) / 60} min left";
        return $"about {s / 3600} h {s % 3600 / 60} min left";
    }

    public static string Progress(ImportProgress p, string verb = "transferred") =>
        $"{p.Done:N0} {verb}, {p.Total - p.Done:N0} remaining, {TimeLeft(p.TimeLeft)}";

    /// <summary>Title, subtitle and details for the result of a check.</summary>
    public static (string Title, string Subtitle, List<string> Details) Checked(IReadOnlyList<CheckedFile> files)
    {
        int matched = files.Count(f => f.Status == CheckStatus.Match), rest = files.Count - matched;
        var title = rest > 0 ? $"{matched:N0} of {Count(files.Count, "file")} confirmed on your PC"
            : files.Count == 1 ? "The file is safely on your PC" : $"All {files.Count:N0} files are safely on your PC";
        var subtitle = rest > 0 ? $"{Count(rest, "file")} on the card couldn't be confirmed" : "Every copy is identical to the original on the card";

        var details = files.Where(f => f.Status == CheckStatus.Match).GroupBy(f => f.Copy!.Folder)
            .Select(g => $"{Count(g.Count(), "file")} confirmed in {g.Key}").ToList();
        void List(CheckStatus status, string heading)
        {
            var group = files.Where(f => f.Status == status).ToList();
            if (group.Count == 0) return;
            if (details.Count > 0) details.Add("");
            details.Add($"{heading} ({group.Count:N0}):");
            details.AddRange(group.Select(f => "   " + f.Source.Name + (f.Copy == null ? "" : $" (on the PC: {f.Copy.Name})")));
        }
        List(CheckStatus.Missing, "Not found on the PC. Moved, renamed or deleted since the import");
        List(CheckStatus.Changed, "Different on the PC. Probably edited since the import");
        List(CheckStatus.OnlineOnly, "Stored online only by OneDrive, so not checked");
        List(CheckStatus.Unreadable, "Couldn't be read. Another program may be using it");
        List(CheckStatus.NotImported, "Not imported yet");
        return (title, subtitle, details);
    }
}
