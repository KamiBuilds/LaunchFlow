using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using LaunchFlow.Services;

namespace LaunchFlow;

public sealed class DesktopApp : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows()) return 1; // The Windows package uses WPF.
        var root = VaultDatabase.Current.DataDirectory;
        if (!Path.IsPathFullyQualified(root)) return 1;
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH",
            Path.Combine(AppContext.BaseDirectory, "browsers"));
        Environment.SetEnvironmentVariable("PLAYWRIGHT_NODEJS_PATH", null);
        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            Environment.SetEnvironmentVariable("MOZ_ENABLE_WAYLAND","0");
        FileStream instance;
        try { instance = File.Open(Path.Combine(root,"desktop.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { Console.Error.WriteLine("LaunchFlow is already open or the vault directory is unavailable."); return 2; }
        using (instance)
            return AppBuilder.Configure<DesktopApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new Shell(VaultDatabase.Current,watchSession:true);
        base.OnFrameworkInitializationCompleted();
    }
}
