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

    public static string Progress(ImportProgress p) =>
        $"{p.Done:N0} transferred, {p.Total - p.Done:N0} remaining, {TimeLeft(p.TimeLeft)}";
}
