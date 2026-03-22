using System.Collections.Specialized;
using System.Windows;

namespace RepoForge.Views;

public partial class VersionManagerWindow : Window
{
    public VersionManagerWindow()
    {
        InitializeComponent();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (DataContext is ViewModels.VersionManagerViewModel vm)
            vm.OutputLines.CollectionChanged += OutputLines_CollectionChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (DataContext is ViewModels.VersionManagerViewModel vm)
            vm.OutputLines.CollectionChanged -= OutputLines_CollectionChanged;
    }

    private void OutputLines_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (OutputListBox.Items.Count > 0)
            Dispatcher.InvokeAsync(() => OutputListBox.ScrollIntoView(OutputListBox.Items[^1]));
    }
}
