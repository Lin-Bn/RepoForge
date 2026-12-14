using System.Windows;
using System.Windows.Controls;
using RepoForge.ViewModels;

namespace RepoForge.Views;

/// <summary>
/// 右侧内联 Inspector 的完整编辑视图：<see cref="FrameworkElement.DataContext"/> 为
/// <see cref="ProjectInspectorViewModel"/>（允许为 null，此时显示「未选择工程」空态）。
///
/// <para>
/// 保存 / 取消 / 脏状态由 ViewModel 暴露，控件自身不引用 MainWindow / MainViewModel：
/// <see cref="ProjectInspectorViewModel.SaveCommand"/> 写回 <see cref="RepoForge.Models.ProjectItem"/>
/// 并调用 root 注入的保存回调，<see cref="ProjectInspectorViewModel.CancelCommand"/> 丢弃工作副本。
/// root 集成示例（MainWindow.xaml 右侧栏）：
/// </para>
/// <code>
/// &lt;views:ProjectInspectorEditorView DataContext="{Binding InspectorEditor}"/&gt;
/// </code>
/// <para>
/// 切换工程前调用 <see cref="ProjectInspectorViewModel.CanSwitchProject"/> /
/// <see cref="ProjectInspectorViewModel.RequestClose"/>，确认放弃后调用 CancelCommand。
/// </para>
/// </summary>
public partial class ProjectInspectorEditorView : UserControl
{
    public ProjectInspectorEditorView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        UpdateEmptyState(DataContext);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => UpdateEmptyState(e.NewValue);

    /// <summary>
    /// 只接受 <see cref="ProjectInspectorViewModel"/>：null 或其他类型都显示空态，
    /// 避免绑定错误时把一堆空字段当成「已选工程」。
    /// </summary>
    private void UpdateEmptyState(object? dataContext)
    {
        var hasViewModel = dataContext is ProjectInspectorViewModel;
        EmptyStateText.Visibility = hasViewModel ? Visibility.Collapsed : Visibility.Visible;
        EditorRoot.Visibility = hasViewModel ? Visibility.Visible : Visibility.Collapsed;
    }
}
