using Avalonia.Controls;
using Avalonia.Threading;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tullivo.Prototype;

internal sealed partial class FamilyWindow
{
    private IReadOnlyList<CameraCard>? _watchFixture;

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostTestArrival(IntPtr window, uint message, IntPtr eventType, IntPtr data);

    private async Task RunWatchChecks()
    {
        if (!OperatingSystem.IsWindows() || AppFiles.CheckDirectory == null)
            throw new InvalidOperationException("These checks require an isolated Windows session.");
        var log = new FamilyCheckLog(AppFiles.CheckDirectory);
        int result = 0;
        try
        {
            log.Check(Path.GetDirectoryName(DesktopIntegration.StartLink) == Path.Combine(AppFiles.CheckDirectory, "TestStartup"),
                "Shortcut location is isolated");
            DesktopIntegration.SetWatchAtSignIn(true);
            log.Check(DesktopIntegration.WatchingAtSignIn && CheckShortcut(), "Windows shortcut points at the packaged executable with --watch");
            SetupTray();
            log.Check(_tray is { IsVisible: true } && !IsVisible, "Quiet start with tray icon");
            var folder = Path.Combine(AppFiles.CheckDirectory, "Card");
            var dcim = Path.Combine(folder, "DCIM");
            Directory.CreateDirectory(dcim);
            File.WriteAllText(Path.Combine(dcim, "IM_00001.JPG"), "simulated card entry");
            var card = new CameraCard(folder, "AC099BA9", "Camera card", dcim, true);
            var usb = new CameraCard(folder, "AB115906", "USB", folder, false);
            await ReceiveCards([usb]);
            log.Check(!IsVisible, "An unrelated removable drive did not trigger the app");
            _watchFixture = [card];
            var handle = this.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            log.Check(handle != IntPtr.Zero && PostTestArrival(handle, 0x0219, 0x0007, IntPtr.Zero), "Device notification sent only to the hidden test window");
            await FamilyCheckLog.Until(() => IsVisible && _sourceCard == card && !Busy, "Device notification did not reveal the hidden window");
            _arrivedTimer.Stop();
            _watchFixture = null;
            log.Check(IsVisible && _sourceCard == card && _items.Count == 1 && _report == null, "Card insertion opened an offer without starting an import");
            Close();
            await Task.Delay(150);
            log.Check(!IsVisible && _tray is { IsVisible: true }, "Closing the window leaves the opted-in watcher ready");
            await ReceiveCards([card]);
            log.Check(!IsVisible, "No repeated prompt for the same insertion");
            using (var duplicate = new DesktopInstance(false))
            {
                log.Check(!duplicate.IsFirst, "Second launch detected the original app");
                await FamilyCheckLog.Until(() => IsVisible && _initialised, "Second launch did not reveal the first window");
            }
            await ReceiveCards([]);
            Close();
            await Task.Delay(150);
            await ReceiveCards([card]);
            log.Check(IsVisible && _items.Count == 1, "Card reinsertion opened the previously hidden app");
            await ReceiveCards([]);
            log.Check(_source == null && _items.Count == 0, "Removing a card clears its pending import");
            DesktopIntegration.SetWatchAtSignIn(false);
            SetupTray();
            log.Check(_tray == null && !File.Exists(DesktopIntegration.StartLink), "Opting out removed the isolated shortcut and tray icon");
            log.Log("PASS");
        }
        catch (Exception ex) { result = 1; log.Log("FAIL    " + ex); }
        RequestExit(result);
    }

    [SupportedOSPlatform("windows")]
    private static bool CheckShortcut()
    {
        var type = Type.GetTypeFromProgID("WScript.Shell")!;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(DesktopIntegration.StartLink);
            try
            {
                return string.Equals((string)shortcut.TargetPath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) &&
                    shortcut.Arguments == "--watch" && Directory.Exists((string)shortcut.WorkingDirectory);
            }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }
}
