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
        HintText.Text   = $"将处理以下 {items.Count} 个仓库：";
        ItemsList.ItemsSource = items;
    }

    private void OnApply(object sender, RoutedEventArgs e) => DialogResult = true;
}
