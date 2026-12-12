using System.Text.Json;

namespace Tullivo.Prototype;

internal sealed record KnownCard(string Key, string Name, string[] UsualTags);
internal sealed record LibrarySettings(string? Folder = null, bool LowMemory = true, KnownCard[]? Cards = null,
    ScanProfile Detector = ScanProfile.Thorough, ScanDevice Device = ScanDevice.Automatic, int SamplesPerSecond = 2)
{
    public static string DefaultFolder
    {
        get
        {
            if (AppFiles.CheckDirectory is { } check) return Path.Combine(check, "Pictures", "Tullivo");
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (pictures.Length == 0) pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
            return Path.Combine(pictures, "Tullivo");
        }
    }
    private static string SettingsFile => Path.Combine(AppFiles.FamilyRoot, "settings.json");
    public string LibraryFolder() => Folder ?? DefaultFolder;
    public KnownCard? Lookup(string? key) => key == null ? null : Cards?.FirstOrDefault(c => c.Key == key);
    public LibrarySettings Remember(KnownCard card) => this with
    {
        Cards = (Cards ?? []).Where(c => c.Key != card.Key).Append(card).ToArray()
    };
    public LibrarySettings Forget(string key) => this with
    {
        Cards = (Cards ?? []).Where(c => c.Key != key).ToArray()
    };

    public static LibrarySettings Read()
    {
        if (!File.Exists(SettingsFile)) return new LibrarySettings();
        var settings = JsonSerializer.Deserialize<LibrarySettings>(File.ReadAllBytes(SettingsFile))
            ?? throw new InvalidDataException("The settings file is empty.");
        if (settings.Folder != null)
        {
            if (!Path.IsPathFullyQualified(settings.Folder)) throw new InvalidDataException("Choose your library folder again in Settings.");
            _ = LibraryPaths.Normal(settings.Folder);
        }
        if (settings.Cards?.Any(c => c == null || string.IsNullOrWhiteSpace(c.Key) || c.UsualTags == null) == true)
            throw new InvalidDataException("The list of remembered cards could not be read.");
        return settings with
        {
            Detector = Enum.IsDefined(settings.Detector) ? settings.Detector : ScanProfile.Thorough,
            Device = Enum.IsDefined(settings.Device) ? settings.Device : ScanDevice.Automatic,
            SamplesPerSecond = settings.SamplesPerSecond is 1 or 2 or 4 or 8 ? settings.SamplesPerSecond : 2
        };
    }

    public LibrarySettings Save()
    {
        Directory.CreateDirectory(AppFiles.FamilyRoot);
        var temp = SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, SettingsFile, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return this;
    }
}
