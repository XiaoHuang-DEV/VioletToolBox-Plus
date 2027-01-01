using Avalonia.Controls;
using Avalonia.Interactivity;
using VioletToolBox.Core.Host;

namespace VioletToolBox.Desktop;

/// <summary>
/// Modal about dialog. The version comes from the shipped Version.json through
/// <see cref="BuildInfo"/>; no separate version constant is kept here.
/// </summary>
public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();
        VersionText.Text = $"版本 {BuildInfo.Version}";
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
