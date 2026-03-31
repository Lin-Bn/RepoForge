using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using RepoForge.ViewModels;

namespace RepoForge.Views;

public partial class ProjectDetailWindow : Window
{
    public ProjectDetailWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProjectDetailViewModel vm) return;
        vm.BuildOutput.CollectionChanged += (_, _) => ScrollToEnd(BuildOutputList);
        vm.ScriptOutput.CollectionChanged += (_, _) => ScrollToEnd(ScriptOutputList);
        vm.GitOutput.CollectionChanged += (_, _) => ScrollToEnd(GitOutputList);
    }

    private void ScrollToEnd(ListBox listBox)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ScrollToEnd(listBox));
            return;
        }
        if (listBox.Items.Count > 0)
            listBox.ScrollIntoView(listBox.Items[^1]);
    }
}
