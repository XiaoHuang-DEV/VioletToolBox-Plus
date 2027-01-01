using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using VioletToolBox.Core.Host;

namespace VioletToolBox.Desktop;

public class App : Application
{
    /// <summary>Initial SPA route passed through <c>--page=&lt;route&gt;</c>, if any.</summary>
    public static string? StartPage { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (!ConsentStore.IsAccepted())
            {
                var gate = new DisclaimerWindow();
                // The disclaimer is the only window until the user decides, so the
                // default OnLastWindowClose shutdown mode would exit the process before
                // the main window can be shown. Keep the lifetime alive explicitly.
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                desktop.MainWindow = gate;
                gate.Closed += (_, _) =>
                {
                    if (gate.Accepted)
                    {
                        ConsentStore.TryAccept();
                        var main = new MainWindow();
                        desktop.MainWindow = main;
                        desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
                        main.Show();
                    }
                    else
                    {
                        desktop.Shutdown();
                    }
                };
            }
            else
            {
                desktop.MainWindow = new MainWindow();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
