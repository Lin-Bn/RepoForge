using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RepoForge.ViewModels;

namespace RepoForge.Views;

/// <summary>消息框语义：信息 / 警告 / 错误（决定徽标图标与 Token 颜色）。</summary>
public enum AppMessageSeverity
{
    Information,
    Warning,
    Error
}

/// <summary>消息框按钮组合：仅确定 / 确定+取消 / 是+否 / 是+否+取消。</summary>
public enum AppMessageButtons
{
    Ok,
    OkCancel,
    YesNo,
    YesNoCancel
}

/// <summary>消息框返回值。<see cref="None"/> 表示用户直接关闭窗口、没有做出选择。</summary>
public enum AppMessageResult
{
    None,
    Primary,
    Secondary,
    Cancel
}

/// <summary>
/// 全应用统一的 Fluent 消息框：AppTheme 窗口壳（自绘标题栏/WindowChrome）、
/// Token 语义色、主按钮 + 可选取消/次要按钮。
/// 通过 <see cref="PrimaryCommand"/> / <see cref="SecondaryCommand"/> / <see cref="CancelCommand"/>
/// 可脱离模态 <c>ShowDialog</c> 直接验证返回值（测试用）。
/// </summary>
public partial class AppMessageDialog : Window
{
    public AppMessageSeverity Severity { get; }

    public AppMessageButtons Buttons { get; }

    /// <summary>用户选择的结果；未选择（标题栏关闭）时为 <see cref="AppMessageResult.None"/>。</summary>
    public AppMessageResult Result { get; private set; } = AppMessageResult.None;

    public ICommand PrimaryCommand { get; }

    public ICommand SecondaryCommand { get; }

    public ICommand CancelCommand { get; }

    public AppMessageDialog(
        string message,
        string title = "RepoForge",
        AppMessageSeverity severity = AppMessageSeverity.Information,
        AppMessageButtons buttons = AppMessageButtons.Ok,
        string? primaryButtonText = null,
        string? secondaryButtonText = null,
        string? cancelButtonText = null)
    {
        ArgumentNullException.ThrowIfNull(message);

        InitializeComponent();

        Severity = severity;
        Buttons = buttons;

        PrimaryCommand = new RelayCommand(AcceptPrimary);
        SecondaryCommand = new RelayCommand(AcceptSecondary);
        CancelCommand = new RelayCommand(AcceptCancel);

        DataContext = this;

        Title = string.IsNullOrWhiteSpace(title) ? "RepoForge" : title;
        MessageText.Text = message;

        PrimaryButton.Content = primaryButtonText ??
            (buttons is AppMessageButtons.YesNo or AppMessageButtons.YesNoCancel ? "是" : "确定");
        SecondaryButton.Content = secondaryButtonText ?? "否";
        CancelButton.Content = cancelButtonText ?? "取消";

        SecondaryButton.Visibility = buttons is AppMessageButtons.YesNo or AppMessageButtons.YesNoCancel
            ? Visibility.Visible
            : Visibility.Collapsed;
        CancelButton.Visibility = buttons is AppMessageButtons.OkCancel or AppMessageButtons.YesNoCancel
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApplySeverity();
    }

    /// <summary>以模态方式显示并返回用户选择（不依赖 WPF 的 DialogResult）。</summary>
    public AppMessageResult ShowDialogForResult()
    {
        ShowDialog();
        return Result;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    private void AcceptPrimary()
    {
        Result = AppMessageResult.Primary;
        Close();
    }

    private void AcceptSecondary()
    {
        Result = AppMessageResult.Secondary;
        Close();
    }

    private void AcceptCancel()
    {
        Result = AppMessageResult.Cancel;
        Close();
    }

    private void Dismiss()
    {
        // 仅「确定」时 Esc/关闭等同于放弃；带取消/次要按钮时按“取消”处理，避免误确认。
        Result = Buttons == AppMessageButtons.Ok
            ? AppMessageResult.None
            : AppMessageResult.Cancel;
        Close();
    }

    private void ApplySeverity()
    {
        var (glyph, label, strongKey, softKey) = Severity switch
        {
            AppMessageSeverity.Warning => ("\uE7BA", "警告", "WarningBrush", "WarningSoftBrush"),
            AppMessageSeverity.Error => ("\uE783", "错误", "ErrorBrush", "ErrorSoftBrush"),
            _ => ("\uE946", "信息", "AccentBrush", "AccentSoftBrush")
        };

        var strongBrush = (Brush)FindResource(strongKey);
        SeverityGlyph.Text = glyph;
        SeverityGlyph.Foreground = strongBrush;
        SeverityText.Text = label;
        SeverityText.Foreground = strongBrush;
        SeverityBadge.Background = (Brush)FindResource(softKey);
        SeverityBadge.BorderBrush = strongBrush;
        SeverityBadge.BorderThickness = new Thickness(1);
    }
}

/// <summary>
/// <see cref="AppMessageDialog"/> 的静态入口，取代系统 <c>MessageBox.Show</c>。
/// 安全路径：没有 WPF Application 且没有显式 owner（单元测试/无头环境），
/// 或调用不在 UI 线程时，不弹窗并返回 <see cref="AppMessageResult.None"/>（视为未确认）。
/// </summary>
public static class AppMessageBox
{
    public static AppMessageResult Show(
        Window? owner,
        string message,
        string title = "RepoForge",
        AppMessageSeverity severity = AppMessageSeverity.Information,
        AppMessageButtons buttons = AppMessageButtons.Ok,
        string? primaryButtonText = null,
        string? secondaryButtonText = null,
        string? cancelButtonText = null)
    {
        var app = Application.Current;

        if (app is null && owner is null)
            return AppMessageResult.None;

        var dispatcher = app?.Dispatcher ?? owner!.Dispatcher;
        if (!dispatcher.CheckAccess())
            return AppMessageResult.None;

        var targetOwner = ResolveOwner(owner, app);
        var dialog = new AppMessageDialog(
            message, title, severity, buttons,
            primaryButtonText, secondaryButtonText, cancelButtonText);

        if (targetOwner is { IsLoaded: true } && !ReferenceEquals(targetOwner, dialog))
        {
            try
            {
                dialog.Owner = targetOwner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            catch (InvalidOperationException)
            {
                // owner 正在关闭等极端场景：退化为无 owner 的独立对话框，错误信息仍然可见。
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }
        else
        {
            // 启动期异常等场景可能还没有主窗口：允许以无 owner 的方式显示。
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialogForResult();
    }

    /// <summary>优先使用显式 owner；否则用当前活动窗口，最后回退到主窗口。</summary>
    private static Window? ResolveOwner(Window? owner, Application? app)
    {
        if (owner != null) return owner;
        if (app is null) return null;

        return app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
               ?? app.MainWindow;
    }
}
