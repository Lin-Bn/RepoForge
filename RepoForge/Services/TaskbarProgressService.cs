using System.Windows;
using System.Windows.Shell;

namespace RepoForge.Services;

/// <summary>
/// 任务栏进度服务：把「一次运行正在进行」映射为窗口任务栏按钮上的进度指示，
/// 供 Build / Template / Git 等运行路径共用。
/// <para>
/// 用法：在窗口所属 UI 线程调用 <see cref="Attach"/>；运行开始 / 结束时调用
/// <see cref="SetRunning"/>；窗口关闭前调用 <see cref="Detach"/> 或 <see cref="Dispose"/>。
/// 服务同一时间只跟随一个窗口：重复 Attach 同一窗口是空操作，不会替换窗口中已有的
/// <see cref="TaskbarItemInfo"/>；换绑到另一个窗口时，旧窗口的进度会先恢复为
/// <see cref="TaskbarItemProgressState.None"/>。
/// </para>
/// <para>
/// 所有状态更新都是同步的，没有计时器、没有后台线程。<see cref="SetError"/> /
/// <see cref="SetCompleted"/> 只设置一次状态，不会自动复位——调用方在合适的时候用
/// <see cref="SetRunning"/><c>(false)</c> 清除。未挂接时所有调用都是安全的空操作。
/// </para>
/// <para>
/// 线程安全：<see cref="TaskbarItemInfo"/> 与 <see cref="Window"/> 都有线程亲和性，
/// 因此状态更新先用 <see cref="System.Windows.Threading.Dispatcher.CheckAccess"/> 判断；
/// 不在窗口线程时把更新排队到窗口调度器，不阻塞、不抛异常（窗口已关闭则安静放弃）。
/// <see cref="Attach"/> 是挂接动作，必须从窗口 UI 线程调用，其他线程调用会被安全忽略。
/// </para>
/// </summary>
public sealed class TaskbarProgressService : IDisposable
{
    private readonly object _gate = new();
    private Window? _window;
    private TaskbarItemInfo? _info;

    /// <summary>当前是否已挂接到一个窗口。</summary>
    public bool IsAttached
    {
        get
        {
            lock (_gate) return _window != null && _info != null;
        }
    }

    /// <summary>
    /// 挂接到 <paramref name="window"/>：窗口没有 <see cref="TaskbarItemInfo"/> 时创建一个，
    /// 已有则直接复用（不替换）。重复挂接同一窗口是空操作。
    /// <para>
    /// 必须在窗口所属 UI 线程调用；从其他线程调用时安静忽略（窗口对象的线程亲和性不允许跨线程挂接）。
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> 为 <c>null</c>。</exception>
    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!window.Dispatcher.CheckAccess())
            return;

        Window? previousWindow;
        TaskbarItemInfo? previousInfo;

        lock (_gate)
        {
            if (ReferenceEquals(_window, window))
            {
                // 幂等：同一窗口再次挂接不新建、不替换；若窗口上的对象被外部清空则恢复。
                _info = window.TaskbarItemInfo ?? _info ?? new TaskbarItemInfo();
                if (!ReferenceEquals(window.TaskbarItemInfo, _info))
                    window.TaskbarItemInfo = _info;
                return;
            }

            previousWindow = _window;
            previousInfo = _info;

            var info = window.TaskbarItemInfo ?? new TaskbarItemInfo();
            window.TaskbarItemInfo = info;
            _window = window;
            _info = info;

            // 两个窗口共用同一个 TaskbarItemInfo 时，复位旧窗口会把新窗口一起清掉。
            if (ReferenceEquals(previousInfo, info))
            {
                previousWindow = null;
                previousInfo = null;
            }
        }

        if (previousWindow != null && previousInfo != null)
            RestoreNone(previousWindow, previousInfo);
    }

    /// <summary>
    /// 解除挂接并把进度恢复为 <see cref="TaskbarItemProgressState.None"/>；
    /// 窗口上的 <see cref="TaskbarItemInfo"/> 对象保留（之后可被再次挂接复用）。
    /// 未挂接或重复调用都是空操作。
    /// </summary>
    public void Detach()
    {
        Window? window;
        TaskbarItemInfo? info;

        lock (_gate)
        {
            window = _window;
            info = _info;
            _window = null;
            _info = null;
        }

        if (window != null && info != null)
            RestoreNone(window, info);
    }

    /// <summary>
    /// 运行开始 / 结束：<c>true</c> 显示 <see cref="TaskbarItemProgressState.Indeterminate"/>，
    /// <c>false</c> 恢复 <see cref="TaskbarItemProgressState.None"/>。未挂接时安全忽略。
    /// </summary>
    public void SetRunning(bool running)
    {
        Apply(info =>
        {
            info.ProgressState = running
                ? TaskbarItemProgressState.Indeterminate
                : TaskbarItemProgressState.None;
            info.ProgressValue = 0d;
        });
    }

    /// <summary>
    /// 把任务栏标记为失败（红色满格进度条）。只设置一次，不会自动复位；
    /// 调用方随后用 <see cref="SetRunning"/><c>(false)</c> 清除。未挂接时安全忽略。
    /// </summary>
    public void SetError()
    {
        Apply(info =>
        {
            info.ProgressState = TaskbarItemProgressState.Error;
            info.ProgressValue = 1d;
        });
    }

    /// <summary>
    /// 把任务栏标记为完成（绿色满格进度条）。只设置一次，不会自动复位；
    /// 调用方随后用 <see cref="SetRunning"/><c>(false)</c> 清除。未挂接时安全忽略。
    /// </summary>
    public void SetCompleted()
    {
        Apply(info =>
        {
            info.ProgressState = TaskbarItemProgressState.Normal;
            info.ProgressValue = 1d;
        });
    }

    /// <summary>与 <see cref="Detach"/> 等价（可重复调用）；释放后仍可重新 <see cref="Attach"/>。</summary>
    public void Dispose() => Detach();

    /// <summary>把一次状态更新应用到当前挂接的 <see cref="TaskbarItemInfo"/>；未挂接时为空操作。</summary>
    private void Apply(Action<TaskbarItemInfo> update)
    {
        ArgumentNullException.ThrowIfNull(update);

        Window? window;
        TaskbarItemInfo? info;
        lock (_gate)
        {
            window = _window;
            info = _info;
        }

        if (window == null || info == null)
            return;

        if (window.Dispatcher.CheckAccess())
        {
            TryUpdate(info, update);
            return;
        }

        // 跨线程：排队到窗口调度器，绝不阻塞调用线程；窗口已关闭时安静放弃。
        if (window.Dispatcher.HasShutdownStarted || window.Dispatcher.HasShutdownFinished)
            return;

        try
        {
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                lock (_gate)
                {
                    // 排队期间可能已解绑 / 换绑：丢弃过期更新，避免污染新窗口。
                    if (!ReferenceEquals(_info, info))
                        return;
                }

                TryUpdate(info, update);
            }));
        }
        catch (InvalidOperationException)
        {
            // 调度器已关闭（含 ObjectDisposedException）：任务栏提示不是关键路径。
        }
        catch (TaskCanceledException)
        {
            // 调度器已关闭
        }
    }

    /// <summary>把 <paramref name="info"/> 恢复为 <see cref="TaskbarItemProgressState.None"/>。</summary>
    private static void RestoreNone(Window window, TaskbarItemInfo info)
    {
        if (window.Dispatcher.CheckAccess())
        {
            TryUpdate(info, ApplyReset);
            return;
        }

        if (window.Dispatcher.HasShutdownStarted || window.Dispatcher.HasShutdownFinished)
            return;

        try
        {
            window.Dispatcher.BeginInvoke(new Action(() => TryUpdate(info, ApplyReset)));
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

    private static void ApplyReset(TaskbarItemInfo info)
    {
        info.ProgressState = TaskbarItemProgressState.None;
        info.ProgressValue = 0d;
    }

    /// <summary>执行状态写入；窗口 / 调度器已关闭时安静忽略。</summary>
    private static void TryUpdate(TaskbarItemInfo info, Action<TaskbarItemInfo> update)
    {
        try
        {
            update(info);
        }
        catch (InvalidOperationException)
        {
            // 已冻结或调度器已关闭：任务栏提示不是关键路径，不能影响运行流程。
        }
    }
}
