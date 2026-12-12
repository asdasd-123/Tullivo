using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Tullivo.Prototype;

[SupportedOSPlatform("windows")]
internal static class ExplorerChecks
{
    // Only close a window if it still displays our unique generated directory
    // and has the one generated file selected. Leave other windows untouched.
    public static int Run()
    {
        if (AppFiles.CheckDirectory == null) return 1;
        var root = AppFiles.NewCheckFolder("explorer");
        var log = new FamilyCheckLog(root);
        var folder = Path.Combine(root, "Test camera, bluebells");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "Tullivo test, robin ü.txt");
        File.WriteAllText(file, "Tullivo Explorer selection check.", Encoding.UTF8);
        try
        {
            DesktopIntegration.ShowFile(file);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            try
            {
                var watch = Stopwatch.StartNew();
                while (watch.Elapsed < TimeSpan.FromSeconds(15))
                {
                    dynamic windows = shell.Windows();
                    try
                    {
                        foreach (dynamic window in windows)
                        {
                            try
                            {
                                string url = window.LocationURL;
                                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile ||
                                    !string.Equals(uri.LocalPath, folder, StringComparison.OrdinalIgnoreCase)) continue;
                                dynamic items = window.Document.SelectedItems();
                                if (items.Count == 1 && string.Equals((string)items.Item(0).Path, file, StringComparison.OrdinalIgnoreCase))
                                {
                                    log.Check(true, "Windows Explorer selected the requested file in a folder containing a comma and spaces");
                                    if (string.Equals((string)window.LocationURL, url, StringComparison.Ordinal)) window.Quit();
                                    log.Log("PASS");
                                    return 0;
                                }
                            }
                            catch (COMException) { }
                            finally { if (window != null && Marshal.IsComObject(window)) Marshal.FinalReleaseComObject(window); }
                        }
                    }
                    finally { Marshal.FinalReleaseComObject(windows); }
                    Thread.Sleep(150);
                }
                throw new TimeoutException("Windows did not report the expected selection.");
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
        catch (Exception ex) { log.Log("FAIL    " + ex); return 1; }
    }
}
