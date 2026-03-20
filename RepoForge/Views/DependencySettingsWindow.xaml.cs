using System.Windows;

namespace RepoForge.Views;

public partial class DependencySettingsWindow : Window
{
    public DependencySettingsWindow()
    {
        InitializeComponent();
    }

    private void OnOK(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
