using System.Windows;
using RepoForge.ViewModels;

namespace RepoForge.Views;

public partial class ApplyConfirmWindow : Window
{
    public ApplyConfirmWindow(
        IReadOnlyList<RepoApplyRow> items,
        IReadOnlyList<string> operations)
    {
        InitializeComponent();
        OpsText.Text    = string.Join("  ·  ", operations);
        HintText.Text   = $"The following {items.Count} repositor{(items.Count == 1 ? "y" : "ies")} will be processed:";
        ItemsList.ItemsSource = items;
    }

    private void OnApply(object sender, RoutedEventArgs e) => DialogResult = true;
}
