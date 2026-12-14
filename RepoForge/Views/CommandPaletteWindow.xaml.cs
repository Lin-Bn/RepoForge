using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RepoForge.ViewModels;

namespace RepoForge.Views;

/// <summary>
/// 独立命令面板窗口：只接收命令元数据，不依赖 MainWindow / MainViewModel，
/// 方便主窗口与测试各自注入。关闭逻辑由视图模型执行成功后的 CloseRequested 驱动。
/// </summary>
public partial class CommandPaletteWindow : Window
{
    public CommandPaletteWindow(IEnumerable<PaletteCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        InitializeComponent();

        ViewModel = new CommandPaletteViewModel(commands);
        DataContext = ViewModel;
        ViewModel.CloseRequested += OnCloseRequested;
        Loaded += OnLoaded;
    }

    public CommandPaletteViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 打开即聚焦搜索框，用户可以直接输入过滤。
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
        SearchBox.SelectAll();
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                if (ViewModel.ExecuteSelected()) e.Handled = true;
                break;
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
        }
    }

    private void MoveSelection(int delta)
    {
        ViewModel.MoveSelection(delta);
        if (ViewModel.SelectedCommand is { } command)
            ResultsList.ScrollIntoView(command);
    }

    private void OnResultsDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && TryExecuteCommandAt(source))
            e.Handled = true;
    }

    /// <summary>
    /// 双击命中测试：只有双击落在真实命令行上才执行，避免双击列表空白处误触发。
    /// 独立成方法便于测试在不伪造鼠标输入的情况下覆盖命中→执行路径。
    /// </summary>
    internal bool TryExecuteCommandAt(DependencyObject? source)
    {
        if (source is null) return false;
        if (ItemsControl.ContainerFromElement(ResultsList, source) is not ListBoxItem { DataContext: PaletteCommand command })
            return false;

        ViewModel.SelectedCommand = command;
        return ViewModel.Execute(command);
    }
}
