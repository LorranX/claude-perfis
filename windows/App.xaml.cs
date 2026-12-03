using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ClaudePerfis;

public partial class App : Application
{
    private const int CaptionColorAttribute = 35;
    private const int TextColorAttribute = 36;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(ApplyCaptionTheme));
        var profiles = new ProfileStore(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        if (e.Args is ["--watch-history", var name, var pidText, var startedText, var mode] &&
            int.TryParse(pidText, out var pid) && long.TryParse(startedText, out var started) &&
            mode is "first-login" or "open")
        {
            var profile = profiles.List().FirstOrDefault(profile => !profile.IsPrimary && profile.Name == name);
            if (profile is not null)
                AutomaticHistory.Watch(profile, pid, started, mode == "first-login");
            Shutdown();
            return;
        }
        if (e.Args.Length == 0)
            MainWindow = new Dashboard(profiles);
        else if (e.Args is ["--link", var link] && Desktop.IsValidLink(link))
            MainWindow = new LinkWindow(profiles, link);
        else
        {
            MessageBox.Show("O Windows enviou um link que o Claude Perfis não reconhece.",
                "Claude Perfis", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(2);
            return;
        }

        MainWindow.Show();
    }

    private static void ApplyCaptionTheme(object sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || SystemParameters.HighContrast ||
            sender is not Window window || e.OriginalSource != window)
            return;

        var handle = new WindowInteropHelper(window).Handle;
        var background = 0x181514;
        var foreground = 0xF5F3F2;
        DwmSetWindowAttribute(handle, CaptionColorAttribute, ref background, sizeof(int));
        DwmSetWindowAttribute(handle, TextColorAttribute, ref foreground, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint handle, int attribute, ref int value, int size);
}
