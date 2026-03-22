using System.Windows;

namespace RepoForge.Views;

public partial class ScriptManagerWindow : Window
{
    public ScriptManagerWindow()
    {
        InitializeComponent();
    }

    private void OnOK(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
