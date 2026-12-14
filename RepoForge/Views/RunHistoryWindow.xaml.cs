using System.Windows;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Views;

/// <summary>
/// 运行历史窗口：搜索、状态筛选、清空与导出。
/// 视图模型负责过滤/命令，窗口只负责构造与加载；确认与「另存为」可通过构造参数替换，
/// 便于测试在不弹真实模态框的情况下驱动同样的路径。
/// </summary>
public partial class RunHistoryWindow : Window
{
    public RunHistoryWindow(
        RunHistoryService service,
        Func<bool>? confirmClear = null,
        Func<string?>? chooseExportPath = null)
    {
        ArgumentNullException.ThrowIfNull(service);

        InitializeComponent();

        ViewModel = new RunHistoryViewModel(service, confirmClear, chooseExportPath);
        ViewModel.Load();
        DataContext = ViewModel;
    }

    public RunHistoryViewModel ViewModel { get; }
}
