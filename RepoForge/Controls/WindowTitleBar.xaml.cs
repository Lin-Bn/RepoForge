using System.Windows;
using System.Windows.Controls;

namespace RepoForge.Controls;

/// <summary>
/// 自绘标题栏：拖动/双击由 WindowChrome 的 Caption 区域处理，
/// 按钮放在 Chrome 的命中测试区域，窗口状态变化时切换最大化/还原图标。
/// </summary>
public partial class WindowTitleBar : UserControl
{
    private Window? _window;

    public WindowTitleBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _window = Window.GetWindow(this);
        if (_window == null) return;

        _window.StateChanged += OnWindowStateChanged;
        var canResize = _window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        MinimizeButton.Visibility = canResize ? Visibility.Visible : Visibility.Collapsed;
        MaximizeButton.Visibility = canResize ? Visibility.Visible : Visibility.Collapsed;
        UpdateMaximizeGlyph();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window != null)
            _window.StateChanged -= OnWindowStateChanged;
        _window = null;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateMaximizeGlyph();

    private void UpdateMaximizeGlyph()
        => MaximizeButton.Content = _window?.WindowState == WindowState.Maximized
            ? "\uE923"   // ChromeRestore
            : "\uE922";  // ChromeMaximize

    private void OnMinimize(object sender, RoutedEventArgs e)
    {
        if (_window != null) _window.WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestore(object sender, RoutedEventArgs e)
    {
        if (_window == null) return;
        _window.WindowState = _window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnClose(object sender, RoutedEventArgs e) => _window?.Close();
}
