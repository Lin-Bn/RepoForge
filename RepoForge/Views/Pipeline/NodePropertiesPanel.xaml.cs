using System.Windows.Controls;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Views.Pipeline;

public partial class NodePropertiesPanel : UserControl
{
    public NodePropertiesPanel()
    {
        InitializeComponent();
    }

    private PipelineCanvasViewModel VM => (PipelineCanvasViewModel)DataContext;

    private void OnBrowseProjectClick(object sender, System.Windows.RoutedEventArgs e)
    {
        VM.BrowseAndLoadProject();
    }

    private void OnBrowseVersionFileClick(object sender, System.Windows.RoutedEventArgs e)
    {
        VM.BrowseVersionFile();
    }
}
