using System.Runtime.InteropServices;

namespace Tullivo.Prototype;

internal sealed record CameraCard(string Root, string? Key, string Label, string Source, bool IsCamera)
{
    public string Name(LibrarySettings settings)
    {
        var friendly = settings.Lookup(Key)?.Name;
        return string.IsNullOrWhiteSpace(friendly) ? Label : friendly;
    }
    public string DriveLabel => Path.GetPathRoot(Root)?.TrimEnd('\\', '/') ?? "";

    public static IReadOnlyList<CameraCard> Scan()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var cards = new List<CameraCard>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Removable && drive.DriveType != DriveType.Fixed) continue;
                if (string.Equals(drive.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase)) continue;
                if (!drive.IsReady) continue;
                var dcim = Path.Combine(drive.Name, "DCIM");
                var hasDcim = Directory.Exists(dcim);
                if (drive.DriveType != DriveType.Removable && !hasDcim) continue;
                var serial = VolumeId(drive.Name);
                var label = drive.VolumeLabel;
                if (string.IsNullOrWhiteSpace(label)) label = "Memory card";
                bool camera = hasDcim || Directory.Exists(Path.Combine(drive.Name, "PHOTO")) ||
                              Directory.Exists(Path.Combine(drive.Name, "MOVIE"));
                if (!camera)
                {
                    camera = Directory.EnumerateFiles(drive.Name, "*", SearchOption.TopDirectoryOnly)
                        .Take(80).Any(MediaScanner.Supported);
                }
                // Some cameras use DCIM for photos and a sibling directory
                // for movies. Never scan an entire fixed disk for this reason.
                var source = drive.DriveType == DriveType.Removable ? drive.Name : dcim;
                cards.Add(new CameraCard(drive.Name, serial, label, source, camera));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        }
        return cards;
    }

    public static string? VolumeId(string root)
    {
        if (OperatingSystem.IsWindows() &&
            GetVolumeInformationW(root, IntPtr.Zero, 0, out uint serial, out _, out _, IntPtr.Zero, 0) && serial != 0)
            return serial.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeInformationW(string root, IntPtr label, uint labelLength,
        out uint serial, out uint maxComponent, out uint flags, IntPtr fileSystem, uint fileSystemLength);
}

// One prompt per insertion. A card with no serial can be offered, but never
// remembered by drive letter alone. Formatting a volume generally changes its ID.
internal sealed class CardArrivals
{
    private HashSet<string> _present = [];
    public CameraCard[] Update(IReadOnlyList<CameraCard> cards, LibrarySettings settings)
    {
        static string Key(CameraCard card) => $"{card.Root}|{card.Key}|{card.Source}";
        var visible = cards.Where(card => card.IsCamera || settings.Lookup(card.Key) != null).ToArray();
        var inserted = visible.Where(card => !_present.Contains(Key(card))).ToArray();
        _present = visible.Select(Key).ToHashSet();
        return inserted;
    }
}
