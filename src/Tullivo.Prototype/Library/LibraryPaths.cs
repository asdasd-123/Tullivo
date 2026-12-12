namespace Tullivo.Prototype;

internal static class LibraryPaths
{
    public const string IndexFolder = ".tullivo";
    public static string Normal(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    public static string Index(string root) => Path.Combine(root, IndexFolder, "library.db");

    public static string Resolve(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            relative.Split('\\', '/').Any(x => x is "" or "." or ".." || x.Contains(':')))
            throw new InvalidDataException("The saved file location is invalid.");
        string path = Path.GetFullPath(relative, Normal(root));
        if (!Includes(root, path)) throw new InvalidDataException("This file is outside the library.");
        return path;
    }

    private static bool Includes(string folder, string other)
    {
        var relative = Path.GetRelativePath(Normal(folder), Normal(other));
        return !Path.IsPathRooted(relative) && relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static void Distinct(string source, string destination)
    {
        if (Includes(source, destination) || Includes(destination, source))
            throw new IOException("Choose a library outside the card or folder you are importing.");
        if (OperatingSystem.IsWindows() && string.Equals(Path.GetPathRoot(Normal(source)), Path.GetPathRoot(Normal(destination)),
                StringComparison.OrdinalIgnoreCase) && new DriveInfo(Normal(source)).DriveType == DriveType.Removable)
            throw new IOException("Choose a folder on the computer, away from the memory card.");
    }

    // Do not follow a junction inserted between the library and a dated subfolder.
    public static void CheckParents(string root, string path)
    {
        var rootName = Normal(root);
        for (var directory = new DirectoryInfo(Path.GetDirectoryName(path)!); directory is not null; directory = directory.Parent)
        {
            if (string.Equals(Normal(directory.FullName), rootName, StringComparison.OrdinalIgnoreCase)) return;
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0 && directory.LinkTarget != null)
                throw new IOException("A linked folder is in the way. Please choose a different library.");
        }
        throw new IOException("Invalid library path.");
    }

    public static string ShortSize(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{(double)bytes / (1L << 40):0.##} TB",
        >= 1L << 30 => $"{(double)bytes / (1L << 30):0.##} GB",
        >= 1L << 20 => $"{(double)bytes / (1L << 20):0.#} MB",
        >= 1024 => $"{(double)bytes / 1024:0.#} KB",
        _ => $"{bytes} bytes"
    };
}
