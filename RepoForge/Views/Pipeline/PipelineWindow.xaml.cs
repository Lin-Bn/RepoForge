using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RepoForge.Models.Pipeline;
using RepoForge.Plugins;
using RepoForge.Views;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Views.Pipeline;

public partial class PipelineWindow : Window
{
    /// <summary>超过这个位移（设备无关像素）才算「拖拽」而不是「点击」。</summary>
    private const double DragThreshold = 4;

    public PipelineWindow(string? templateDirectory = null, PluginLoader? pluginLoader = null)
    {
        DataContext = new PipelineWindowViewModel(templateDirectory, pluginLoader);
        InitializeComponent();
        InputBindings.Add(new KeyBinding(VM.SaveCommand, Key.S, ModifierKeys.Control));
        Closing += OnEditorClosing;
    }

    private PipelineWindowViewModel VM => (PipelineWindowViewModel)DataContext;

    /// <summary>有未保存改动时先确认，避免画布编辑被静默丢弃。</summary>
    private void OnEditorClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 无头测试/宿主没有 Application 时不要弹模态框（会阻塞 STA 测试线程）
        if (Application.Current is null) return;
        if (!VM.IsDirty) return;

        var result = AppMessageBox.Show(
            this,
            "当前模板有未保存的改动。\n\n是：保存后关闭；否：放弃改动；取消：继续编辑。",
            "关闭流水线编辑器",
            AppMessageSeverity.Warning,
            AppMessageButtons.YesNoCancel,
            primaryButtonText: "保存",
            secondaryButtonText: "放弃",
            cancelButtonText: "取消");

        switch (result)
        {
            case AppMessageResult.Primary:
                VM.SaveCommand.Execute(null);
                break;
            case AppMessageResult.Secondary:
                break; // 放弃改动，允许关闭
            case AppMessageResult.Cancel:
            case AppMessageResult.None:
                e.Cancel = true;
                break;
        }
    }

    /// <summary>
    /// 工具箱条目的「点击 = 加节点 / 拖拽 = 落到画布」。
    /// <para>
    /// 关键点：**必须先在 MouseMove 里判断位移，再调用 <see cref="DragDrop.DoDragDrop"/>**。
    /// 一旦 DoDragDrop 开始，鼠标就被 OLE 的中间窗口捕获，本元素再也收不到 MouseMove/MouseUp ——
    /// 旧实现先启动拖拽再等 MouseMove 置位标志，导致标志永远为 false，
    /// 每次成功拖放后还会在默认位置**多补一个节点**。
    /// </para>
    /// </summary>
    private void OnToolboxItemMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (sender is not FrameworkElement fe || fe.Tag is not PipelineNodeKind kind) return;

        var origin = e.GetPosition(fe);
        bool dragged = false;

        void Detach()
        {
            fe.PreviewMouseMove -= OnMove;
            fe.PreviewMouseUp -= OnUp;
            fe.LostMouseCapture -= OnLostCapture;
            fe.ReleaseMouseCapture();
        }

        void OnMove(object? s, MouseEventArgs args)
        {
            if (dragged) return;

            var p = args.GetPosition(fe);
            if (Math.Abs(p.X - origin.X) < DragThreshold && Math.Abs(p.Y - origin.Y) < DragThreshold)
                return;

            dragged = true;
            Detach();   // 拖拽开始后不再需要「点击」回退

            var data = new DataObject("PipelineNodeKind", kind);
            DragDrop.DoDragDrop(fe, data, DragDropEffects.Copy);
        }

        void OnUp(object? s, MouseButtonEventArgs args)
        {
            // 鼠标捕获会把**所有**按键事件都路由过来：不滤按钮的话，
            // 「左键按住 + 右键抬起」也会走下面加节点的分支
            if (args.ChangedButton != MouseButton.Left) return;

            Detach();

            if (dragged) return;   // 这是拖拽：节点已由画布的 Drop 处理

            // 真正的「点击」（按下即抬起、没有位移）→ 在默认位置加一个节点
            var cx = (400 - VM.Canvas.ViewportX) / VM.Canvas.Zoom;
            var cy = (200 - VM.Canvas.ViewportY) / VM.Canvas.Zoom;
            cx += VM.Canvas.Nodes.Count * 60 % 400;
            cy += VM.Canvas.Nodes.Count * 40 % 300;
            VM.Canvas.AddNode(kind, Math.Max(0, cx), Math.Max(0, cy));
        }

        // 捕获可能在没收到 MouseUp 的情况下丢失（Alt+Tab / WM_CANCELMODE / 别的元素抢走捕获）。
        // 不在这里收尾的话，处理器会一直挂着，下一次 MouseDown 又挂一对 → 一次点击加两个节点。
        void OnLostCapture(object? s, MouseEventArgs args) => Detach();

        fe.CaptureMouse();
        fe.PreviewMouseMove += OnMove;
        fe.PreviewMouseUp += OnUp;
        fe.LostMouseCapture += OnLostCapture;
    }
}
