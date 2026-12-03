using System.Windows;

namespace WpfApp1
{
    /// <summary>
    /// Consent gate shown before the main shell is created. It deliberately stays a native
    /// WPF window so the terms are readable even when WebView2 fails to initialize.
    /// Any close path other than "同意并继续" leaves <see cref="System.Windows.Window.DialogResult"/>
    /// unset or false, which the startup path treats as a refusal.
    /// </summary>
    public partial class DisclaimerWindow : Window
    {
        public DisclaimerWindow()
        {
            InitializeComponent();
        }

        private void Accept_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void Decline_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
