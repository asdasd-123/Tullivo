using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tullivo.Prototype;

public sealed record PersonalLabels(string[] Tags, bool Favourite, string Note);
public sealed record ReviewSession(string Root, string? Current, Dictionary<string, Decision> Decisions,
    Dictionary<string, CaptureTags>? Tags = null, Dictionary<string, PersonalLabels>? Labels = null, string? Volume = null)
{
    public void Restore(IEnumerable<MediaItem> items)
    {
        foreach (var item in items)
        {
            item.Decision = Decisions.GetValueOrDefault(item.Identity);
            item.Tags = Tags?.GetValueOrDefault(item.Identity) ?? new CaptureTags();
            if (Labels?.GetValueOrDefault(item.Identity) is { } personal)
            {
                item.Labels = personal.Tags;
                item.Favourite = personal.Favourite;
                item.Caption = personal.Note;
            }
        }
    }

    public static ReviewSession Snapshot(string root, string? current, IEnumerable<MediaItem> items) =>
        new(root, current,
            items.Where(x => x.Decision != Decision.Unreviewed).ToDictionary(x => x.Identity, x => x.Decision),
            items.Where(x => !x.Tags.IsEmpty).ToDictionary(x => x.Identity, x => x.Tags),
            items.Where(x => x.Labels.Length > 0 || x.Favourite || x.Caption.Length > 0)
                .ToDictionary(x => x.Identity, x => new PersonalLabels(x.Labels, x.Favourite, x.Caption)));
}

public static class SessionStore
{
    // Keep original folder-keyed files for older installs. A card with a volume
    // ID also gets a stable session key so a different drive letter works.
    internal static string? CardKey(string root)
    {
        if (!OperatingSystem.IsWindows() || AppFiles.CheckDirectory != null || !Path.IsPathFullyQualified(root)) return null;
        try
        {
            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Removable) return null;
            return CameraCard.VolumeId(drive.Name);
        }
        catch (Exception e) when (e is ArgumentException or UnauthorizedAccessException or IOException) { return null; }
    }

    internal static string ForCard(string root, string volume)
    {
        var relative = Path.GetRelativePath(Path.GetPathRoot(root)!, Path.GetFullPath(root)).ToUpperInvariant();
        var key = AnalysisStore.Key(volume + "|" + relative)[..24];
        return Path.Combine(AppFiles.Root, "Sessions", "card-" + key + ".json");
    }

    public static string GetPath(string root)
    {
        var normalized = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) normalized = normalized.ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..24];
        return Path.Combine(AppFiles.Root, "Sessions", hash + ".json");
    }

    public static ReviewSession? Read(string root) => Read(root, CardKey(root));
    internal static ReviewSession? Read(string root, string? volume)
    {
        var path = GetPath(root);
        if (volume != null && File.Exists(ForCard(root, volume))) path = ForCard(root, volume);
        if (!File.Exists(path)) return null;
        var saved = JsonSerializer.Deserialize<ReviewSession>(File.ReadAllText(path));
        return saved?.Volume != null && saved.Volume != volume ? null : saved;
    }

    // A reader may offer the whole drive while earlier reviews were rooted at
    // DCIM. Reuse exact file identities without editing the original session.
    internal static (string Source, List<MediaItem> Files, ReviewSession? Session) RestoreCard(
        string folder, List<MediaItem> files, bool wholeCard)
    {
        var exact = Read(folder);
        if (exact != null || !wholeCard || files.Count == 0)
        {
            exact?.Restore(files);
            return (folder, files, exact);
        }
        string prefix = "DCIM" + Path.DirectorySeparatorChar;
        var subfolder = Path.Combine(folder, "DCIM");
        var cameraFiles = files.Where(x => x.RelativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (cameraFiles.Length == 0) return (folder, files, null);
        var dcim = Read(subfolder);
        if (dcim == null && cameraFiles.Length != files.Count) return (folder, files, null);
        var nested = cameraFiles.Select(x => x with { RelativePath = x.RelativePath[prefix.Length..] }).ToList();
        dcim?.Restore(nested);
        if (cameraFiles.Length == files.Count) return (subfolder, nested, dcim);
        if (dcim == null) return (folder, files, null);
        for (var i = 0; i < nested.Count; ++i)
        {
            var item = cameraFiles[i];
            var previous = nested[i];
            item.Decision = previous.Decision;
            item.Tags = previous.Tags;
            item.Labels = previous.Labels;
            item.Favourite = previous.Favourite;
            item.Caption = previous.Caption;
        }
        return (folder, files, dcim with { Root = folder, Current = dcim.Current == null ? null : prefix + dcim.Current });
    }

    public static void Write(ReviewSession snapshot)
    {
        var path = GetPath(snapshot.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(snapshot);
        if (snapshot.Volume is { } volume)
        {
            WriteAtomic(ForCard(snapshot.Root, volume), json);
            // Do not replace a historical path-based review with another
            // card's choices when Windows reuses its drive letter.
            return;
        }
        WriteAtomic(path, json);
    }

    private static void WriteAtomic(string path, string json)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, json);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
