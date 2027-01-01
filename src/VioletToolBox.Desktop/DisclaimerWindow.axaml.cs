using Avalonia.Controls;
using Avalonia.Interactivity;

namespace VioletToolBox.Desktop;

/// <summary>
/// Consent gate shown before the main shell is created, mirroring the WPF host.
/// Closing through any path other than "同意并继续" counts as a refusal.
/// </summary>
public partial class DisclaimerWindow : Window
{
    public bool Accepted { get; private set; }

    public DisclaimerWindow() => InitializeComponent();

    private void Accept_Click(object? sender, RoutedEventArgs e)
    {
        Accepted = true;
        Close(true);
    }

    private void Decline_Click(object? sender, RoutedEventArgs e) => Close(false);
}
