using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace Tullivo.Prototype;

internal static class DesktopIntegration
{
    private const string LinkName = "Tullivo card watcher.lnk";
    internal static string StartLink
    {
        get
        {
            var path = AppFiles.CheckDirectory != null ? Path.Combine(AppFiles.CheckDirectory, "TestStartup")
                : Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            return string.IsNullOrWhiteSpace(path) ? "" : Path.Combine(path, LinkName);
        }
    }
    internal static bool WatchingAtSignIn => OperatingSystem.IsWindows() && File.Exists(StartLink);

    // After upgrading from a portable build, point an existing opt-in at
    // the installed copy. Never create a startup entry on first launch.
    [SupportedOSPlatform("windows")]
    internal static void RefreshInstalledWatcher()
    {
        if (AppFiles.CheckDirectory != null || !WatchingAtSignIn) return;
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Tullivo", "Tullivo.exe");
        if (!string.Equals(Environment.ProcessPath, installed, StringComparison.OrdinalIgnoreCase)) return;
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("Windows shortcuts are unavailable.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic link = shell.CreateShortcut(StartLink);
            try
            {
                string target = link.TargetPath;
                if (link.Arguments == "--watch" && string.Equals(Path.GetFileName(target), "Tullivo.exe", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(target, installed, StringComparison.OrdinalIgnoreCase)) WriteShortcut(StartLink, installed, "--watch");
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    // Only an explicit setting in the app calls this. It is per user, reversible
    // and all normal imports work without a shortcut or elevated permissions.
    [SupportedOSPlatform("windows")]
    internal static void SetWatchAtSignIn(bool enabled)
    {
        if (AppFiles.CheckDirectory != null && !Path.GetFileName(AppFiles.CheckDirectory).StartsWith("watch-", StringComparison.Ordinal))
            throw new InvalidOperationException("System settings are disabled during checks.");
        if (!enabled) { if (File.Exists(StartLink)) File.Delete(StartLink); return; }
        var exe = Environment.ProcessPath ?? throw new IOException("Cannot find Tullivo.exe.");
        if (Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use the packaged Tullivo app to enable opening at sign-in.");
        var folder = Path.GetDirectoryName(StartLink);
        if (string.IsNullOrWhiteSpace(folder)) throw new IOException("Windows could not locate the Startup folder.");
        Directory.CreateDirectory(folder);
        WriteShortcut(StartLink, exe, "--watch");
    }

    [SupportedOSPlatform("windows")]
    internal static void WriteShortcut(string path, string exe, string arguments)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("Windows shortcuts are unavailable on this computer.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(path);
            try
            {
                shortcut.TargetPath = exe;
                shortcut.Arguments = arguments;
                shortcut.WorkingDirectory = Path.GetDirectoryName(exe);
                shortcut.Description = "Offer to import when a camera card is connected";
                shortcut.IconLocation = exe + ",0";
                shortcut.Save();
            }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    public static void ShowFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The file has been moved or its drive is disconnected.");
        if (OperatingSystem.IsWindows())
        {
            // PIDL selection handles commas, quotes in surrounding commands and spaces.
            var id = ILCreateFromPathW(Path.GetFullPath(path));
            if (id != IntPtr.Zero)
            {
                try { if (SHOpenFolderAndSelectItems(id, 0, IntPtr.Zero, 0) >= 0) return; }
                finally { ILFree(id); }
            }
        }
        OpenFolder(Path.GetDirectoryName(path)!);
    }

    public static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("Reconnect the drive or choose the library folder again.");
        Process.Start(new ProcessStartInfo { FileName = Path.GetFullPath(path), UseShellExecute = true });
    }

    internal static async Task CopyFiles(Window owner, IEnumerable<string> paths)
    {
        var clipboard = owner.Clipboard ?? throw new IOException("The clipboard is unavailable.");
        var files = new List<IStorageFile>();
        foreach (var path in paths)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("A selected file has moved or its drive is disconnected.");
            var item = await owner.StorageProvider.TryGetFileFromPathAsync(path);
            if (item == null) throw new IOException("Windows could not find the file. Use Show in Explorer to check it.");
            files.Add(item);
        }
        if (files.Count > 0) await clipboard.SetFilesAsync(files);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr ILCreateFromPathW(string path);
    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr children, uint flags);
    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);
}

internal sealed class DesktopInstance : IDisposable
{
    private readonly EventWaitHandle _open;
    private readonly RegisteredWaitHandle? _listener;
    public bool IsFirst { get; }
    public event Action? OpenRequested;

    public DesktopInstance(bool quietly)
    {
        var name = @"Local\Tullivo.Library." + AnalysisStore.Key(AppFiles.FamilyRoot)[..16];
        _open = new EventWaitHandle(false, EventResetMode.AutoReset, name, out var first);
        IsFirst = first;
        if (first)
            _listener = ThreadPool.RegisterWaitForSingleObject(_open, (_, _) => OpenRequested?.Invoke(), null, -1, false);
        else if (!quietly) _open.Set();
    }

    public void Dispose()
    {
        _listener?.Unregister(null);
        _open.Dispose();
    }
}
