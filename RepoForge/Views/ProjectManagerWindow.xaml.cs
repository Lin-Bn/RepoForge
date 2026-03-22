using System.Windows;

namespace RepoForge.Views;

public partial class ProjectManagerWindow : Window
{
    public ProjectManagerWindow()
    {
        InitializeComponent();
    }

    private void OnOK(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
