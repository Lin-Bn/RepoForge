namespace RepoForge.Services;

/// <summary>一次运行的类型：宿主据此把运行标志映射到 <c>IsBuilding</c> 或 <c>IsGitRunning</c>。</summary>
public enum RunKind
{
    Build,
    Template,
    Git
}

/// <summary>
/// 一次运行正常结束后的结果（异常不在此列——异常会在清理后原样抛给调用方）。
/// </summary>
/// <param name="Succeeded">执行委托返回 <c>true</c>（未被取消）。</param>
/// <param name="Cancelled">运行期间令牌被取消（含执行委托以取消异常结束）。</param>
public readonly record struct RunResult(bool Succeeded, bool Cancelled)
{
    public bool Failed => !Succeeded && !Cancelled;
}

/// <summary>
/// Build / Template / Git 三条路径共用的运行生命周期：
/// <list type="bullet">
///   <item>持有唯一的 <see cref="CancellationTokenSource"/>，一次只允许一个运行，开始前释放旧 CTS；</item>
///   <item>开始：运行状态文本（标签 + 每秒刷新的已用时间）、运行标志（通过宿主回调）、计时器；</item>
///   <item>执行：调用注入的执行委托（生产路径即 <c>PipelineExecutor.RunAsync</c>）；</item>
///   <item>结束：取消 / 释放 CTS、清空状态文本、复位运行标志；正常返回、失败、取消、异常都保证清理。</item>
/// </list>
/// 宿主只保留每条路径真正不同的部分：清屏 / 重置项目输出、建 <c>PipelineDefinition</c>、
/// 确认框、成功失败计数、Toast 与运行历史。
/// </summary>
public sealed class RunCoordinator : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private bool _isRunning;
    private bool _disposed;
    private string _statusLabel = string.Empty;
    private DateTime _startedAt;

    /// <summary>运行开始时回调（参数为运行类型）；宿主在这里置 IsBuilding / IsGitRunning、重置「下一步」卡片。</summary>
    public Action<RunKind>? Started { get; set; }

    /// <summary>运行结束（正常、取消或异常）时回调；宿主在这里复位运行标志。</summary>
    public Action<RunKind>? Finished { get; set; }

    /// <summary>状态文本开始 / 结束时回调；宿主据此通知 <c>RunStatusText</c> 与 <c>IsRunStatusVisible</c>。</summary>
    public Action? StatusChanged { get; set; }

    /// <summary>计时器每秒回调一次；宿主据此刷新 Summary 已用时间与状态文本。</summary>
    public Action? Tick { get; set; }

    /// <summary>是否有运行在进行中。</summary>
    public bool IsRunning
    {
        get { lock (_gate) return _isRunning; }
    }

    /// <summary>本次运行的阶段标签（例如「正在构建」）；空闲时为空。</summary>
    public string StatusLabel
    {
        get { lock (_gate) return _statusLabel; }
    }

    /// <summary>状态条文本：运行中为「标签 · mm:ss」，空闲时为空。</summary>
    public string StatusText
    {
        get
        {
            lock (_gate)
                return string.IsNullOrEmpty(_statusLabel)
                    ? string.Empty
                    : $"{_statusLabel} · {DateTime.Now - _startedAt:mm\\:ss}";
        }
    }

    /// <summary>是否应显示状态条。</summary>
    public bool HasStatus
    {
        get { lock (_gate) return !string.IsNullOrEmpty(_statusLabel); }
    }

    /// <summary>当前 CTS（测试用）；空闲时为 <c>null</c>。</summary>
    internal CancellationTokenSource? CurrentSource
    {
        get { lock (_gate) return _cts; }
    }

    /// <summary>
    /// 启动一次运行并执行 <paramref name="execute"/>。
    /// 运行结束（含取消与异常）后 CTS、状态文本与运行标志一定已清理。
    /// </summary>
    /// <param name="kind">运行类型，透传给 <see cref="Started"/> / <see cref="Finished"/>。</param>
    /// <param name="statusLabel">状态条标签，例如「正在构建」「正在同步 Git Pull」。</param>
    /// <param name="execute">实际执行体；返回整次运行是否成功。</param>
    /// <exception cref="InvalidOperationException">已有运行在进行中。</exception>
    /// <exception cref="ObjectDisposedException">协调器已释放。</exception>
    public async Task<RunResult> RunAsync(
        RunKind kind,
        string statusLabel,
        Func<CancellationToken, Task<bool>> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        if (string.IsNullOrWhiteSpace(statusLabel))
            throw new ArgumentException("运行状态标签不能为空。", nameof(statusLabel));

        CancellationToken token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isRunning)
                throw new InvalidOperationException("已有运行在进行中，不能同时启动第二个运行。");

            _cts?.Dispose();   // 防御：正常情况下上一轮结束已清理
            _cts = new CancellationTokenSource();
            token = _cts.Token;
            _isRunning = true;
            _statusLabel = statusLabel;
            _startedAt = DateTime.Now;
        }

        // 回调在锁外触发：宿主可能读回 IsRunning / StatusText
        _ = RunElapsedTimerAsync(token);
        bool succeeded = false;
        bool cancelled = false;
        try
        {
            StatusChanged?.Invoke();
            Started?.Invoke(kind);
            succeeded = await execute(token);
            cancelled = token.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 取消不是错误：执行体以取消异常收尾时仍按取消结果返回
            cancelled = true;
        }
        finally
        {
            CancellationTokenSource? source;
            lock (_gate)
            {
                _isRunning = false;
                _statusLabel = string.Empty;
                source = _cts;
                _cts = null;
            }

            if (source != null)
            {
                try { source.Cancel(); } catch (ObjectDisposedException) { /* 已被 Dispose */ }
                source.Dispose();
            }

            StatusChanged?.Invoke();
            Finished?.Invoke(kind);
        }

        return new RunResult(succeeded, cancelled);
    }

    /// <summary>取消当前运行；空闲或已释放时安全地什么都不做。</summary>
    public void Cancel()
    {
        CancellationTokenSource? source;
        lock (_gate) source = _cts;
        if (source == null) return;

        try { source.Cancel(); }
        catch (ObjectDisposedException) { /* 与结束清理竞争：已无可取消 */ }
    }

    /// <summary>取消在途运行并释放协调器；之后不能再启动新运行。</summary>
    public void Dispose()
    {
        CancellationTokenSource? source;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _isRunning = false;
            _statusLabel = string.Empty;
            source = _cts;
            _cts = null;
        }

        if (source != null)
        {
            try { source.Cancel(); } catch (ObjectDisposedException) { }
            source.Dispose();
        }
    }

    private async Task RunElapsedTimerAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(token))
                Tick?.Invoke();
        }
        catch (OperationCanceledException)
        {
            // 取消是正常结束方式
        }
    }
}
