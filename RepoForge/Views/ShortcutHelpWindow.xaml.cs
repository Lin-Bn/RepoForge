using System.Windows;
using System.Windows.Input;
using RepoForge.ViewModels;

namespace RepoForge.Views;

/// <summary>
/// 只读快捷键帮助窗口：复用命令面板的 <see cref="PaletteCommand"/> 元数据，
/// 按分类分组展示已绑定 Gesture 的命令；不依赖 MainWindow。
/// </summary>
public partial class ShortcutHelpWindow : Window
{
    public ShortcutHelpWindow(IEnumerable<PaletteCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        InitializeComponent();

        Groups = PaletteCommandGroup.FromCommands(commands);
        GroupsList.ItemsSource = Groups;
        EmptyHintText.Visibility = Groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public IReadOnlyList<PaletteCommandGroup> Groups { get; }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        Close();
        e.Handled = true;
    }
}
