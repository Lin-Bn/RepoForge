using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RepoForge.Models;

namespace RepoForge.Views;

/// <summary>
/// 工程详情内联 Inspector：<see cref="FrameworkElement.DataContext"/> 为
/// <see cref="ProjectItem"/>（允许为 null，此时显示「未选择工程」空态）。
///
/// <para>
/// 底部两个按钮通过本控件上的命令依赖属性对外挂接，控件自身不引用
/// <c>MainWindow</c> / <c>MainViewModel</c>，因此可以单独渲染测试，也可以在
/// 其他宿主里复用。root 集成示例（MainWindow.xaml）：
/// </para>
/// <code>
/// &lt;views:ProjectInspectorView
///     Grid.Column="4"
///     DataContext="{Binding SelectedProject}"
///     EditProjectCommand="{Binding OpenProjectManagerCommand}"
///     CloseCommand="{Binding CloseInspectorCommand}"/&gt;
/// </code>
/// <para>
/// 其中 <c>OpenProjectManagerCommand</c> / <c>CloseInspectorCommand</c> 来自
/// MainWindow 的 DataContext（MainViewModel）。「编辑完整工程…」会以当前
/// <see cref="ProjectItem"/>（即控件的 DataContext）作为 CommandParameter 调用，
/// 宿主可据此打开模态工程管理器；「关闭」不带参数，宿主可清空 SelectedProject
/// 或折叠右侧面板。
/// </para>
/// </summary>
public partial class ProjectInspectorView : UserControl
{
    /// <summary>宿主「打开完整工程管理器」命令挂点；为空时按钮只是无操作。</summary>
    public static readonly DependencyProperty EditProjectCommandProperty =
        DependencyProperty.Register(
            nameof(EditProjectCommand),
            typeof(ICommand),
            typeof(ProjectInspectorView),
            new PropertyMetadata(null));

    /// <summary>宿主「关闭内联详情」命令挂点；为空时按钮只是无操作。</summary>
    public static readonly DependencyProperty CloseCommandProperty =
        DependencyProperty.Register(
            nameof(CloseCommand),
            typeof(ICommand),
            typeof(ProjectInspectorView),
            new PropertyMetadata(null));

    public ProjectInspectorView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        UpdateEmptyState(DataContext);
    }

    public ICommand? EditProjectCommand
    {
        get => (ICommand?)GetValue(EditProjectCommandProperty);
        set => SetValue(EditProjectCommandProperty, value);
    }

    public ICommand? CloseCommand
    {
        get => (ICommand?)GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => UpdateEmptyState(e.NewValue);

    /// <summary>
    /// 只接受 <see cref="ProjectItem"/>：null 或其他类型的 DataContext 都显示空态，
    /// 避免绑定错误时把一堆空字段当成「已选工程」。
    /// </summary>
    private void UpdateEmptyState(object? dataContext)
    {
        var hasProject = dataContext is ProjectItem;
        EmptyStateText.Visibility = hasProject ? Visibility.Collapsed : Visibility.Visible;
        DetailRoot.Visibility = hasProject ? Visibility.Visible : Visibility.Collapsed;
    }
}
