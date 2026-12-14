using RepoForge.ViewModels;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace RepoForge.Services;

/// <summary>系统通知的语义级别：成功/取消用信息，失败用警告。</summary>
public enum RunNotificationLevel
{
    Info,
    Warning
}

/// <summary>
/// 系统通知的落地出口（可注入）。生产环境是托盘气泡（<see cref="NotifyIconRunNotificationSink"/>），
/// 测试注入假 sink，避免弹出真实托盘图标。
/// </summary>
public interface IRunNotificationSink
{
    /// <summary>展示一条通知；实现方不应抛异常（抛了也会被服务吞掉，不影响运行流程）。</summary>
    /// <param name="title">通知标题。</param>
    /// <param name="message">通知正文。</param>
    /// <param name="level">信息 / 警告（决定气泡图标）。</param>
    void Notify(string title, string message, RunNotificationLevel level);
}

/// <summary>
/// 运行结束通知：在「用户开启通知」且「窗口不在前台（或已最小化）」时，把一次运行结果
/// （成功 / 失败 / 取消）通过可注入的 <see cref="IRunNotificationSink"/> 弹给用户。
/// <para>
/// 设计约定：
/// <list type="bullet">
///   <item>默认关闭：<c>isEnabled</c> 为空时视为关闭，不创建 sink、不打扰用户；</item>
///   <item>默认只在不打扰时通知：<c>shouldNotify</c> 为空时视为 <c>false</c>（窗口在前台就不弹）；</item>
///   <item>sink 懒创建：只有真正要通知时才调用工厂，所以「通知关闭 / 窗口在前台」不会创建托盘图标；</item>
///   <item>通知永远不会影响运行结果：计数、Builder 或 sink 的任何异常都被吞掉并记录到 <see cref="LastError"/>。</item>
/// </list>
/// </para>
/// </summary>
public sealed class RunNotificationService : IDisposable
{
    private readonly Func<IRunNotificationSink> _sinkFactory;
    private readonly Func<bool> _isEnabled;
    private readonly Func<bool> _shouldNotify;
    private readonly Func<RunFinishedResult, string> _titleFactory;
    private readonly Func<RunFinishedResult, string> _messageFactory;
    private readonly object _gate = new();
    private IRunNotificationSink? _sink;
    private bool _disposed;

    /// <summary>
    /// 用可注入 sink 的场景（测试 / 宿主自定义通知）。<paramref name="sink"/> 若实现了
    /// <see cref="IDisposable"/>，会在 <see cref="Dispose"/> 时一并释放。
    /// </summary>
    public RunNotificationService(
        IRunNotificationSink sink,
        Func<bool>? isEnabled = null,
        Func<bool>? shouldNotify = null,
        Func<RunFinishedResult, string>? titleFactory = null,
        Func<RunFinishedResult, string>? messageFactory = null)
        : this(() => sink, isEnabled, shouldNotify, titleFactory, messageFactory)
    {
        ArgumentNullException.ThrowIfNull(sink);
    }

    /// <summary>
    /// 用懒创建工厂的场景：生产环境传入 <c>() =&gt; new NotifyIconRunNotificationSink()</c>；
    /// 首次真正要通知时才调用工厂，之后复用同一个 sink。
    /// </summary>
    public RunNotificationService(
        Func<IRunNotificationSink> sinkFactory,
        Func<bool>? isEnabled = null,
        Func<bool>? shouldNotify = null,
        Func<RunFinishedResult, string>? titleFactory = null,
        Func<RunFinishedResult, string>? messageFactory = null)
    {
        ArgumentNullException.ThrowIfNull(sinkFactory);
        _sinkFactory = sinkFactory;
        _isEnabled = isEnabled ?? (static () => false);
        _shouldNotify = shouldNotify ?? (static () => false);
        _titleFactory = titleFactory ?? BuildTitle;
        _messageFactory = messageFactory ?? BuildMessage;
    }

    /// <summary>sink 是否已经创建（测试用于验证「关闭时不创建托盘资源」）。</summary>
    internal bool HasSink
    {
        get
        {
            lock (_gate) return _sink != null;
        }
    }

    /// <summary>最近一次通知失败的原因；成功或未通知时为 <c>null</c>。</summary>
    public string? LastError { get; private set; }

    /// <summary>服务是否已释放。</summary>
    public bool IsDisposed
    {
        get
        {
            lock (_gate) return _disposed;
        }
    }

    /// <summary>
    /// 按当前开关与窗口状态决定是否通知；返回是否真的发出了一条通知。
    /// 通知已关闭、窗口在前台、已释放或 sink 抛异常时返回 <c>false</c>，且不会创建 sink。
    /// </summary>
    public bool Notify(RunFinishedResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (IsDisposed) return false;
        if (!ReadFlag(_isEnabled)) return false;
        if (!ReadFlag(_shouldNotify)) return false;

        var title = BuildSafely(_titleFactory, result, BuildTitle);
        var message = BuildSafely(_messageFactory, result, BuildMessage);
        var level = result.Outcome == RunOutcome.Failed
            ? RunNotificationLevel.Warning
            : RunNotificationLevel.Info;

        IRunNotificationSink? sink;
        lock (_gate)
        {
            if (_disposed) return false;
            sink = _sink ??= CreateSink();
        }

        if (sink == null)
            return false;

        try
        {
            sink.Notify(title, message, level);
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            // 系统通知是锦上添花：任何异常都不能反噬运行结束流程。
            LastError = ex.Message;
            return false;
        }
    }

    /// <summary>释放当前 sink（幂等）；之后不再通知。未创建过 sink 时为空操作。</summary>
    public void Dispose()
    {
        IRunNotificationSink? sink;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            sink = _sink;
            _sink = null;
        }

        if (sink is not IDisposable disposable) return;
        try
        {
            disposable.Dispose();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    /// <summary>默认标题：按运行类型 + 结果（「构建完成」「Git 操作失败」「模板运行已取消」）。</summary>
    internal static string BuildTitle(RunFinishedResult result) => result.Outcome switch
    {
        RunOutcome.Failed => $"{KindLabel(result.Kind)}失败",
        RunOutcome.Cancelled => $"{KindLabel(result.Kind)}已取消",
        _ => $"{KindLabel(result.Kind)}完成"
    };

    /// <summary>默认正文：成功 / 失败 / 取消各自给出计数与下一步提示。</summary>
    internal static string BuildMessage(RunFinishedResult result) => result.Outcome switch
    {
        RunOutcome.Failed
            => $"失败 {result.FailedCount} 个工程，成功 {result.SucceededCount} 个。打开 RepoForge 查看问题列表。",
        RunOutcome.Cancelled
            => $"运行已取消；完成 {result.SucceededCount} 个，失败 {result.FailedCount} 个。",
        _ => $"成功 {result.SucceededCount} 个工程，失败 {result.FailedCount} 个。"
    };

    private static string KindLabel(RunKind kind) => kind switch
    {
        RunKind.Build => "构建",
        RunKind.Template => "模板运行",
        RunKind.Git => "Git 操作",
        _ => "运行"
    };

    /// <summary>读取注入的判定委托；委托异常视为「不要通知」。</summary>
    private bool ReadFlag(Func<bool> flag)
    {
        try
        {
            return flag();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    /// <summary>使用注入的 Builder，出错时退回默认文案。</summary>
    private string BuildSafely(
        Func<RunFinishedResult, string> factory,
        RunFinishedResult result,
        Func<RunFinishedResult, string> fallback)
    {
        try
        {
            return factory(result);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return fallback(result);
        }
    }

    /// <summary>锁内创建 sink；工厂抛异常时安静放弃（通知不是关键路径）。</summary>
    private IRunNotificationSink? CreateSink()
    {
        try
        {
            return _sinkFactory();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }
}

/// <summary>
/// 生产环境的真实 sink：WinForms <see cref="Forms.NotifyIcon"/> 托盘气泡（标题 / 正文 / Info / Warning）。
/// <para>
/// 托盘图标懒创建：第一次真正要通知时才创建，之后复用；应用退出（主窗口关闭）时由
/// <see cref="RunNotificationService.Dispose"/> 释放。
/// </para>
/// <para>
/// 线程：<see cref="Forms.NotifyIcon"/> 需要窗口消息循环，因此在有 WPF
/// <see cref="System.Windows.Application"/> 时一律回到其 Dispatcher 上创建 / 更新 / 释放；
/// 完全非 UI 线程且没有 Application（仅限非常规宿主）时退化为同步执行。
/// </para>
/// </summary>
public sealed class NotifyIconRunNotificationSink : IRunNotificationSink, IDisposable
{
    private const string TrayText = "RepoForge";
    private const int BalloonTimeoutMs = 5000;

    private readonly object _gate = new();
    private Forms.NotifyIcon? _icon;
    private bool _disposed;

    /// <summary>托盘图标是否已经创建（测试 / 诊断用）。</summary>
    public bool IsCreated
    {
        get
        {
            lock (_gate) return _icon != null;
        }
    }

    /// <inheritdoc />
    public void Notify(string title, string message, RunNotificationLevel level)
    {
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(message))
            return;

        RunOnUiThread(() =>
        {
            var icon = EnsureIcon();
            if (icon == null) return;

            icon.BalloonTipIcon = level == RunNotificationLevel.Warning
                ? Forms.ToolTipIcon.Warning
                : Forms.ToolTipIcon.Info;
            icon.BalloonTipTitle = title ?? string.Empty;
            icon.BalloonTipText = string.IsNullOrWhiteSpace(message) ? title ?? string.Empty : message;
            icon.ShowBalloonTip(BalloonTimeoutMs);
            icon.Visible = true;   // 托盘图标必须在显示气泡前后保持可见
        }, allowInlineFallback: true);
    }

    /// <summary>隐藏并释放托盘图标（幂等）；在 UI 线程上执行。</summary>
    public void Dispose()
    {
        Forms.NotifyIcon? icon;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            icon = _icon;
            _icon = null;
        }

        if (icon == null) return;

        void Cleanup()
        {
            try { icon.Visible = false; } catch { /* 图标可能已被系统回收 */ }
            try { icon.Dispose(); } catch { /* 退出路径不抛 */ }
        }

        RunOnUiThread(Cleanup, allowInlineFallback: true);
    }

    /// <summary>锁内懒创建托盘图标；已释放或创建失败时返回 <c>null</c>。</summary>
    private Forms.NotifyIcon? EnsureIcon()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            if (_icon != null) return _icon;

            try
            {
                _icon = new Forms.NotifyIcon
                {
                    Text = TrayText,
                    Icon = Drawing.SystemIcons.Application,
                    Visible = true,
                    BalloonTipIcon = Forms.ToolTipIcon.Info
                };
            }
            catch (Exception)
            {
                // 没有可用的托盘（极端会话 / 远程环境）时安静退化：不通知，但不影响运行。
                _icon = null;
            }

            return _icon;
        }
    }

    /// <summary>
    /// 在有 WPF Application 时切到其 Dispatcher；没有 Application 时按
    /// <paramref name="allowInlineFallback"/> 决定是否在当前线程直接执行。
    /// </summary>
    private static void RunOnUiThread(Action action, bool allowInlineFallback)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            if (allowInlineFallback) action();
            return;
        }

        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        try
        {
            dispatcher.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // 调度器已关闭
        }
        catch (TaskCanceledException)
        {
            // 调度器已关闭
        }
    }
}
