using System.Windows.Controls;

namespace RepoForge.Views.Pipeline;

/// <summary>
/// 节点属性面板：内容完全由数据驱动（见 XAML 中绑定 <c>SelectedParameterGroups</c> 的 ItemsControl），
/// 因此代码后置文件不再需要任何节点专属的事件处理。
/// </summary>
public partial class NodePropertiesPanel : UserControl
{
    public NodePropertiesPanel()
    {
        InitializeComponent();
    }
}
