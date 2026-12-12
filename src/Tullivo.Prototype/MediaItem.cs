namespace Tullivo.Prototype;

public enum Decision { Unreviewed, Keep, Discard }

public sealed record CaptureTags(string? Scenario = null, bool Night = false, string Note = "")
{
    public bool IsEmpty => Scenario is null && !Night && string.IsNullOrWhiteSpace(Note);
}

public sealed record MediaItem(string Path, string RelativePath, long Length, DateTime ModifiedUtc, bool IsVideo)
{
    public Decision Decision { get; set; }
    public CaptureTags Tags { get; set; } = new();
    // Personal labels are independent of the original detector evaluation tags.
    public string[] Labels { get; set; } = [];
    public bool Favourite { get; set; }
    public string Caption { get; set; } = "";
    public string Identity => $"{RelativePath}|{Length}|{ModifiedUtc.Ticks}";
}

public static class MediaScanner
{
    private static readonly HashSet<string> Photos = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };
    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".avi", ".mkv", ".m4v", ".mts", ".m2ts", ".wmv", ".mpg", ".mpeg" };

    public static bool Supported(string path) => Photos.Contains(Path.GetExtension(path)) || Videos.Contains(Path.GetExtension(path));

    public static List<MediaItem> Scan(string root, CancellationToken token, Action<int>? progress = null,
        Action<string>? warning = null)
    {
        var result = new List<MediaItem>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = false, AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
        };
        var folders = new Stack<DirectoryInfo>();
        folders.Push(new DirectoryInfo(root));
        while (folders.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in directory.EnumerateFileSystemInfos("*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 && entry.LinkTarget is not null) continue;
                    if (entry is DirectoryInfo child)
                    {
                        if (!child.Name.Equals(LibraryPaths.IndexFolder, StringComparison.OrdinalIgnoreCase))
                            folders.Push(child);
                        continue;
                    }
                    if (entry is not FileInfo file || !Supported(file.Name)) continue;
                    result.Add(new(file.FullName, Path.GetRelativePath(root, file.FullName),
                        file.Length, file.LastWriteTimeUtc, Videos.Contains(file.Extension)));
                    if (result.Count % 100 == 0) progress?.Invoke(result.Count);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (directory.FullName == Path.GetFullPath(root)) throw;
                warning?.Invoke(Path.GetRelativePath(root, directory.FullName));
            }
        }
        // Camera filenames usually provide a better sequence than unreliable SD-card creation dates.
        return result.OrderBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
