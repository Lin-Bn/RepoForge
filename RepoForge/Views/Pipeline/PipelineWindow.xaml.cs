using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RepoForge.Models.Pipeline;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Views.Pipeline;

public partial class PipelineWindow : Window
{
    private bool _toolboxDragStarted;

    public PipelineWindow()
    {
        DataContext = new PipelineWindowViewModel();
        InitializeComponent();
    }

    private PipelineWindowViewModel VM => (PipelineWindowViewModel)DataContext;

    private void OnToolboxItemMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (sender is not FrameworkElement fe || fe.Tag is not PipelineNodeKind kind) return;

        _toolboxDragStarted = false;

        // Let the mouse move first before starting drag
        fe.PreviewMouseMove += OnToolboxDragMove;

        var data = new DataObject("PipelineNodeKind", kind);
        var result = DragDrop.DoDragDrop(fe, data, DragDropEffects.Copy);

        fe.PreviewMouseMove -= OnToolboxDragMove;

        // If drag didn't result in a valid drop (user clicked without moving),
        // add node at a default visible position
        if (!_toolboxDragStarted)
        {
            var cx = (400 - VM.Canvas.ViewportX) / VM.Canvas.Zoom;
            var cy = (200 - VM.Canvas.ViewportY) / VM.Canvas.Zoom;
            cx += VM.Canvas.Nodes.Count * 60 % 400;
            cy += VM.Canvas.Nodes.Count * 40 % 300;
            VM.Canvas.AddNode(kind, Math.Max(0, cx), Math.Max(0, cy));
        }
    }

    private void OnToolboxDragMove(object sender, MouseEventArgs e)
    {
        _toolboxDragStarted = true;
    }
}
