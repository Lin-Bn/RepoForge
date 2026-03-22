using System.Windows;

namespace RepoForge.Views;

public partial class RunScriptsWindow : Window
{
    public RunScriptsWindow()
    {
        InitializeComponent();
    }

    private void OnRun(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
