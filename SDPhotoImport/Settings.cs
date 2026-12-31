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
