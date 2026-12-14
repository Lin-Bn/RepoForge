using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    /// 把真实键盘焦点交给编辑器（不是只设 <see cref="FocusManager"/> 逻辑焦点）：
    /// 优先落在首个编辑分区（依赖）的页签头，该页签无法聚焦时退回到分区内第一个
    /// 可聚焦输入控件。宿主应在可见性绑定与布局完成后调用（见 MainWindow）。
    /// </summary>
    /// <returns>键盘焦点是否确实落在本编辑器内部。</returns>
    public bool FocusFirstControl()
    {
        // 折叠/未挂进可视化树时不设焦点：Keyboard.Focus 会失败，甚至把焦点留在旧位置。
        if (!IsLoaded || PresentationSource.FromVisual(this) is null) return false;
        UpdateLayout();
        if (!IsVisible) return false;

        if (Keyboard.Focus(DependenciesTab) == DependenciesTab && IsKeyboardFocusWithin)
            return true;

        var fallback = FindFirstFocusable(EditorRoot);
        if (fallback == null) return false;

        Keyboard.Focus(fallback);
        return IsKeyboardFocusWithin;
    }

    /// <summary>按可视化树顺序找第一个能接收键盘焦点的真实控件（跳过装饰元素与折叠分支）。</summary>
    private static IInputElement? FindFirstFocusable(DependencyObject root)
    {
        if (root is Control { Focusable: true, IsVisible: true, IsEnabled: true, IsTabStop: true } control)
            return control;

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is not UIElement { IsVisible: true, IsEnabled: true }) continue;

            var found = FindFirstFocusable(child);
            if (found != null) return found;
        }

        return null;
    }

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
