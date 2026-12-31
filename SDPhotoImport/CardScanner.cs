using System.Globalization;

namespace SDPhotoImport;

public enum MediaKind { Photo, Video }

/// <param name="Taken">When the shot was taken, in the camera's own clock.</param>
/// <param name="DateFromFile">True when there was no EXIF date and the file's timestamp was used.</param>
public sealed record MediaFile(string Path, long Size, DateTime ModifiedUtc, DateTime Taken, bool DateFromFile, MediaKind Kind)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public DateOnly Day => DateOnly.FromDateTime(Taken);

    /// <summary>Identifies the file whichever drive letter or folder the card gives it.</summary>
    public string Key => string.Create(CultureInfo.InvariantCulture, $"{Name}|{Size}|{Taken:yyyy-MM-ddTHH:mm:ss.fffffff}");
}

public static class CardScanner
{
    static readonly HashSet<string> Photos = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cr3", ".cr2", ".crw", ".jpg", ".jpeg", ".hif", ".heif", ".heic", ".dng", ".nef", ".nrw", ".arw",
        ".raf", ".orf", ".rw2", ".pef", ".srw", ".tif", ".tiff", ".png"
    };

    static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".crm", ".avi", ".mts", ".m2ts", ".mxf", ".m4v"
    };

    /// <summary>Cameras always store their photos under DCIM.</summary>
    public static bool LooksLikeCard(string root) => Directory.Exists(System.IO.Path.Combine(root, "DCIM"));

    /// <summary>Finds a removable drive holding photos, for when the app is started by hand.</summary>
    public static string? FindCard() => DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.Removable && d.IsReady)
        .Select(d => d.RootDirectory.FullName)
        .FirstOrDefault(LooksLikeCard);

    public static List<MediaFile> Scan(string root, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        var files = new List<MediaFile>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var info in new DirectoryInfo(System.IO.Path.Combine(root, "DCIM")).EnumerateFiles("*", options))
        {
            cancel.ThrowIfCancellationRequested();
            if (info.Name.StartsWith("._", StringComparison.Ordinal)) continue; // macOS leftovers, not photos

            MediaKind kind;
            if (Photos.Contains(info.Extension)) kind = MediaKind.Photo;
            else if (Videos.Contains(info.Extension)) kind = MediaKind.Video;
            else continue;

            var exif = kind == MediaKind.Photo ? CaptureDate.Read(info.FullName) : null;
            files.Add(new MediaFile(info.FullName, info.Length, info.LastWriteTimeUtc,
                exif ?? info.LastWriteTime, exif is null, kind));
            progress?.Report(files.Count);
        }
        return files;
    }
}
