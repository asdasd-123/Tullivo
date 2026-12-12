using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace Tullivo.Prototype;

internal static class Program
{
    internal static DesktopInstance? Instance { get; private set; }
    internal static bool Advanced(string[] args) =>
        args.Any(x => x is "--advanced" or "--ui-check" or "--warm-check" or "--analysis-ui-check" or "--demo") ||
        args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal);

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            AppFiles.ConfigureChecks(args);
            if (args is ["--make-icon", var output]) { AppBrand.WriteIcon(output); return 0; }
            if (args is ["--prepare-video"]) return PlaybackEngine.GeneratePluginCache();
            if (args.Contains("--update-check")) return UpdateChecks.Run(args).GetAwaiter().GetResult();
            if (args.Contains("--shell-check") && OperatingSystem.IsWindows()) return ExplorerChecks.Run();
            if (args.Contains("--library-check")) return LibraryChecks.Run();
            if (args.Contains("--scan-check")) return Task.Run(() => ScanChecks.RunAsync(args)).GetAwaiter().GetResult();
            if (args.Contains("--scale-check")) return ScaleChecks.Run();
            if (args.Contains("--log-check")) return Task.Run(DiagnosticsChecks.RunAsync).GetAwaiter().GetResult();
            if (args.Contains("--self-test"))
            {
                BuildApp().SetupWithoutStarting();
                return Task.Run(PrototypeChecks.RunAsync).GetAwaiter().GetResult();
            }
            if (OperatingSystem.IsWindows() && !Advanced(args) &&
                (AppFiles.CheckDirectory is null || args.Contains("--watch-check")))
            {
                Instance = new DesktopInstance(args.Contains("--watch"));
                if (!Instance.IsFirst) return 0;
            }
            return BuildApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Directory.CreateDirectory(AppFiles.Root);
            File.WriteAllText(Path.Combine(AppFiles.Root, "startup-error.txt"), ex.ToString());
            return 1;
        }
        finally { Instance?.Dispose(); }
    }

    public static AppBuilder BuildApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}

public sealed class App : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            if (Program.Advanced(args)) desktop.MainWindow = new MainWindow(args);
            else
            {
                var family = new FamilyWindow(desktop, args);
                family.Start();
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}

internal static class AppFiles
{
    public static string? CheckDirectory { get; private set; }
    public static string FamilyRoot => CheckDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tullivo");
    public static string Root => Path.Combine(FamilyRoot, "Prototype");
    public static void ConfigureChecks(string[] args)
    {
        if (!args.Any(a => a.EndsWith("-check") || a == "--self-test")) return;
        if (Environment.GetEnvironmentVariable("TULLIVO_CHECK_ROOT") is { Length: > 0 } path)
            CheckDirectory = Path.GetFullPath(path);
        else if (args.Contains("--scan-check") ||
                 args.Contains("--library-check") || args.Contains("--family-check") || args.Contains("--watch-check") ||
                 args.Contains("--update-check") || args.Contains("--shell-check") || args.Contains("--scale-check"))
            CheckDirectory = Path.Combine(Path.GetTempPath(), "TullivoChecks", Guid.NewGuid().ToString("N"));
        if (args.Contains("--watch-check"))
            CheckDirectory = Path.Combine(CheckDirectory!, "watch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public static string NewCheckFolder(string label)
    {
        var path = Path.Combine(Root, "Checks", label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
