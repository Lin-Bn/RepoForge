using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RepoForge.Models.Pipeline;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Views.Pipeline;

public partial class PipelineCanvasView : UserControl
{
    private PipelineCanvasViewModel VM => (PipelineCanvasViewModel)DataContext;

    // Interaction state
    private bool _isPanning;
    private Point _panStartScreen;
    private double _panStartVX, _panStartVY;

    private bool _isDraggingNode;
    private PipelineNodeModel? _draggingNode;
    private Point _nodeDragStartCanvas;
    private double _nodeStartX, _nodeStartY;

    private bool _isConnecting;
    private PipelineNodeModel? _connectSource;

    private bool _isSelecting;
    private Point _selectStartScreen;

    private Point _lastMouseScreen;

    public PipelineCanvasView()
    {
        InitializeComponent();
        Focusable = true;

        PreviewMouseLeftButtonDown += OnCanvasMouseDown;
        PreviewMouseMove += OnCanvasMouseMove;
        PreviewMouseLeftButtonUp += OnCanvasMouseUp;
        PreviewMouseWheel += OnCanvasMouseWheel;
        PreviewKeyDown += OnCanvasKeyDown;
        PreviewKeyUp += OnCanvasKeyUp;
        DragOver += OnCanvasDragOver;
        Drop += OnCanvasDrop;
        PreviewMouseRightButtonUp += OnCanvasRightClick;

        DataContextChanged += (_, _) =>
        {
            if (DataContext is not PipelineCanvasViewModel) return;
            ContextMenu = BuildContextMenu();
            VM.Nodes.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(
                new Action(UpdateEdges), System.Windows.Threading.DispatcherPriority.Background);
            VM.Edges.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(
                new Action(UpdateEdges), System.Windows.Threading.DispatcherPriority.Background);
            UpdateEdges();
        };
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        foreach (var item in VM.ToolboxItems)
        {
            var mi = new MenuItem { Header = $"Add {item.Label}", Tag = item.Kind };
            mi.Click += (s, e) =>
            {
                if (s is MenuItem m && m.Tag is PipelineNodeKind kind)
                {
                    VM.AddNode(kind, Math.Max(0, _lastContextCanvas.X), Math.Max(0, _lastContextCanvas.Y));
                    UpdateEdges();
                }
            };
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var clearItem = new MenuItem { Header = "Clear All Nodes" };
        clearItem.Click += (_, _) => { VM.ClearAll(); UpdateEdges(); };
        menu.Items.Add(clearItem);
        return menu;
    }

    private Point _lastContextCanvas;

    private void OnCanvasRightClick(object sender, MouseButtonEventArgs e)
    {
        // With LayoutTransform, GetPosition(EdgesCanvas) gives canvas coordinates directly
        _lastContextCanvas = e.GetPosition(EdgesCanvas);
        if (HitTestNode(_lastContextCanvas) == null)
        {
            ContextMenu!.IsOpen = true;
            e.Handled = true;
        }
    }

    // ── Coord helpers ──────────────────────────────────────────────────────

    /// <summary>Get canvas-local position from mouse event (LayoutTransform aware).</summary>
    private Point ToCanvas(MouseEventArgs e) => e.GetPosition(EdgesCanvas);

    /// <summary>Get raw screen position (for pan/zoom math).</summary>
    private Point ToScreen(MouseEventArgs e) => e.GetPosition(this);

    // ── Mouse down ────────────────────────────────────────────────────────

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        Keyboard.Focus(this);

        // Ctrl+左键点边 = 删除该边。
        // **必须在这里**（Preview/隧道阶段）处理：下面每条分支都会 Mouse.Capture + e.Handled = true，
        // 而 WPF 的派发规则是「隧道事件被标记 Handled 后，配对的气泡事件根本不会派发」——
        // 挂在边的 Path 上的 MouseDown 处理器永远等不到事件。
        if (EdgeIdToDelete(Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl), e.OriginalSource) is { } edgeId)
        {
            VM.DeleteEdge(edgeId);
            UpdateEdges();
            e.Handled = true;
            return;
        }

        var screen = ToScreen(e);
        var canvas = ToCanvas(e);
        _lastMouseScreen = screen;

        if ((e.LeftButton == MouseButtonState.Pressed && Keyboard.IsKeyDown(Key.Space))
            || e.MiddleButton == MouseButtonState.Pressed)
        {
            _isPanning = true;
            _panStartScreen = screen;
            _panStartVX = VM.ViewportX;
            _panStartVY = VM.ViewportY;
            Mouse.Capture(this);
            e.Handled = true;
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            var port = HitTestPort(canvas);
            if (port.HasValue)
            {
                if (_isConnecting && _connectSource != null)
                {
                    if (port.Value.node != _connectSource && port.Value.dir == PortDirection.Input)
                    {
                        VM.Connect(_connectSource.Id, port.Value.node.Id);
                        UpdateEdges();
                    }
                    TempLine.Visibility = Visibility.Collapsed;
                    _isConnecting = false;
                    _connectSource = null;
                    Mouse.Capture(null);
                }
                else
                {
                    _isConnecting = true;
                    _connectSource = port.Value.node;
                    Mouse.Capture(this);
                }
                e.Handled = true;
                return;
            }

            if (_isConnecting)
            {
                TempLine.Visibility = Visibility.Collapsed;
                _isConnecting = false;
                _connectSource = null;
                Mouse.Capture(null);
                e.Handled = true;
                return;
            }

            var node = HitTestNode(canvas);
            if (node != null)
            {
                VM.SelectedNode = node;
                _isDraggingNode = true;
                _draggingNode = node;
                _nodeDragStartCanvas = canvas;
                _nodeStartX = node.X;
                _nodeStartY = node.Y;
                Mouse.Capture(this);
                e.Handled = true;
                return;
            }

            VM.SelectedNode = null;
            _isSelecting = true;
            _selectStartScreen = screen;
            Mouse.Capture(this);
            e.Handled = true;
        }
    }

    // ── Mouse move ────────────────────────────────────────────────────────

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        var screen = ToScreen(e);
        var canvas = ToCanvas(e);
        _lastMouseScreen = screen;

        if (_isPanning)
        {
            VM.ViewportX = _panStartVX + (screen.X - _panStartScreen.X);
            VM.ViewportY = _panStartVY + (screen.Y - _panStartScreen.Y);
            UpdateEdges();
            return;
        }

        if (_isDraggingNode && _draggingNode != null)
        {
            var dx = canvas.X - _nodeDragStartCanvas.X;
            var dy = canvas.Y - _nodeDragStartCanvas.Y;
            VM.MoveNode(_draggingNode.Id, _nodeStartX + dx, _nodeStartY + dy);
            UpdateEdges();
            return;
        }

        if (_isConnecting && _connectSource != null)
        {
            DrawTempLine(_connectSource, canvas);
            return;
        }

        if (_isSelecting)
        {
            DrawSelectionRect(_selectStartScreen, screen);
            return;
        }
    }

    // ── Mouse up ──────────────────────────────────────────────────────────

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isConnecting && _connectSource != null)
        {
            var canvas = ToCanvas(e);
            var port = HitTestPort(canvas);
            if (port.HasValue && port.Value.node != _connectSource
                && port.Value.dir == PortDirection.Input)
            {
                VM.Connect(_connectSource.Id, port.Value.node.Id);
                UpdateEdges();
            }
            TempLine.Visibility = Visibility.Collapsed;
            _isConnecting = false;
            _connectSource = null;
        }

        if (_isSelecting)
        {
            SelectionRect.Visibility = Visibility.Collapsed;
            _isSelecting = false;
        }

        _isPanning = false;
        _isDraggingNode = false;
        _draggingNode = null;
        Mouse.Capture(null);
    }

    // ── Zoom ──────────────────────────────────────────────────────────────

    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var screen = ToScreen(e);
        var factor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
        var newZoom = Math.Clamp(VM.Zoom * factor, 0.2, 3.0);
        var real = newZoom / VM.Zoom;

        VM.ViewportX = screen.X - (screen.X - VM.ViewportX) * real;
        VM.ViewportY = screen.Y - (screen.Y - VM.ViewportY) * real;
        VM.Zoom = newZoom;
        UpdateEdges();
        e.Handled = true;
    }

    // ── Keyboard ──────────────────────────────────────────────────────────

    private void OnCanvasKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Delete:
            case Key.Back:
                VM.DeleteSelected();
                UpdateEdges();
                e.Handled = true;
                break;
            case Key.Space when !_isPanning:
                _isPanning = true;
                _panStartScreen = _lastMouseScreen;
                _panStartVX = VM.ViewportX;
                _panStartVY = VM.ViewportY;
                Mouse.Capture(this);
                e.Handled = true;
                break;
        }
    }

    private void OnCanvasKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _isPanning)
        {
            _isPanning = false;
            Mouse.Capture(null);
        }
    }

    // ── Drop from toolbox ─────────────────────────────────────────────────

    private void OnCanvasDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("PipelineNodeKind") ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnCanvasDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("PipelineNodeKind")) return;
        var kind = (PipelineNodeKind)e.Data.GetData("PipelineNodeKind")!;
        var canvas = e.GetPosition(EdgesCanvas);
        VM.AddNode(kind, Math.Max(0, canvas.X + 30), Math.Max(0, canvas.Y + 10));
    }

    // ── Hit testing (canvas coordinates) ──────────────────────────────────

    private (PipelineNodeModel node, PortDirection dir)? HitTestPort(Point c)
    {
        const double r = 12;
        foreach (var n in VM.Nodes)
        {
            if (Distance(c, new Point(n.X, n.Y + VM.NodeCenterY)) < r)
                return (n, PortDirection.Input);
            if (Distance(c, new Point(n.X + VM.NodeOutputX, n.Y + VM.NodeCenterY)) < r)
                return (n, PortDirection.Output);
        }
        return null;
    }

    private PipelineNodeModel? HitTestNode(Point c)
    {
        foreach (var n in VM.Nodes)
        {
            if (c.X >= n.X && c.X <= n.X + PipelineCanvasViewModel.NodeW &&
                c.Y >= n.Y && c.Y <= n.Y + PipelineCanvasViewModel.NodeH)
                return n;
        }
        return null;
    }

    // ── Drawing helpers ────────────────────────────────────────────────────

    private void DrawTempLine(PipelineNodeModel src, Point canvasEnd)
    {
        var sx = src.X + VM.NodeOutputX;
        var sy = src.Y + VM.NodeCenterY;
        TempLine.Visibility = Visibility.Visible;
        TempLine.Data = Geometry.Parse(
            $"M {sx:F1},{sy:F1} C {sx + 50:F1},{sy:F1} {canvasEnd.X - 50:F1},{canvasEnd.Y:F1} {canvasEnd.X:F1},{canvasEnd.Y:F1}");
    }

    private void DrawSelectionRect(Point startScreen, Point endScreen)
    {
        double x = Math.Min(startScreen.X, endScreen.X);
        double y = Math.Min(startScreen.Y, endScreen.Y);
        double w = Math.Abs(endScreen.X - startScreen.X);
        double h = Math.Abs(endScreen.Y - startScreen.Y);
        SelectionRect.Visibility = w > 3 || h > 3 ? Visibility.Visible : Visibility.Collapsed;
        SelectionRect.Margin = new Thickness(x, y, 0, 0);
        SelectionRect.Width = w;
        SelectionRect.Height = h;
    }

    public void UpdateEdges()
    {
        EdgesCanvas.Children.Clear();
        foreach (var edge in VM.Edges)
        {
            var s = VM.Nodes.FirstOrDefault(n => n.Id == edge.SourceNodeId);
            var t = VM.Nodes.FirstOrDefault(n => n.Id == edge.TargetNodeId);
            if (s == null || t == null) continue;

            var sx = s.X + VM.NodeOutputX; var sy = s.Y + VM.NodeCenterY;
            var tx = t.X;                  var ty = t.Y + VM.NodeCenterY;

            var path = new Path
            {
                Stroke = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66)),
                StrokeThickness = 2,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeStartLineCap = PenLineCap.Round,
                Data = Geometry.Parse(
                    $"M {sx:F1},{sy:F1} C {sx + 50:F1},{sy:F1} {tx - 50:F1},{ty:F1} {tx:F1},{ty:F1}"),
                Cursor = Cursors.Hand,
                IsHitTestVisible = true,
                Tag = edge.Id
            };

            // 2px 的曲线太难精准点中：额外叠一条透明粗线专门吃鼠标事件
            // （点击由 OnCanvasMouseDown 在 Preview 阶段接住 —— 见那里的注释）
            var hitArea = new Path
            {
                Stroke = Brushes.Transparent,
                StrokeThickness = 12,
                Data = path.Data,
                Tag = edge.Id
            };

            EdgesCanvas.Children.Add(path);
            EdgesCanvas.Children.Add(hitArea);
        }
    }

    /// <summary>
    /// 命中元素是否是一条边（边的 Path 把 <see cref="PipelineEdgeModel.Id"/> 放在 <c>Tag</c> 上）。
    /// 抽成纯函数是为了能在单测里验证（真实 Ctrl 键状态无法在单测里模拟）。
    /// </summary>
    internal static string? EdgeIdToDelete(bool ctrlPressed, object? originalSource)
        => ctrlPressed && originalSource is Path { Tag: string id } ? id : null;

    private static double Distance(Point a, Point b)
        => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
