using System.IO;
using System.IO.Pipes;
using System.Text;

namespace RepoForge.Services;

/// <summary>
/// 单实例激活服务端：第一实例启动后监听命名管道，收到 <see cref="ActivateMessage"/> 后调用回调，
/// 让调用方把已有主窗口恢复并前置。第二实例只负责发消息（见 <see cref="SingleInstanceActivationClient"/>）。
/// <para>
/// 监听在后台任务里异步进行：每次只服务一个连接，处理完立即重建管道继续监听；
/// 客户端断开、畸形消息、回调异常、管道异常都不会终止监听，更不会冒泡到 UI 线程。
/// 连接等待与读取都受取消令牌控制，<see cref="Dispose"/> 会取消监听并释放管道。
/// </para>
/// <para>
/// 回调在后台线程执行，必须快速返回；需要碰 UI 时请自行切换到 Dispatcher
/// （应用里用 <c>Dispatcher.BeginInvoke</c>）。不要在回调里调用 <see cref="Dispose"/>。
/// </para>
/// </summary>
public sealed class SingleInstanceActivationServer : IDisposable
{
    /// <summary>默认管道名称；与 <see cref="SingleInstanceActivationClient.DefaultPipeName"/> 保持一致。</summary>
    public const string DefaultPipeName = "RepoForge.Activate";

    /// <summary>激活请求文本；客户端写一行、服务端读一行。</summary>
    public const string ActivateMessage = "ACTIVATE";

    /// <summary>管道异常后的重试间隔：避免管道名被占用时忙等空转。</summary>
    private const int ErrorRetryDelayMilliseconds = 100;

    /// <summary><see cref="Dispose"/> 等待监听任务收尾的上限；超时也不阻塞应用退出。</summary>
    private static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(2);

    private readonly Action? _onActivate;
    private readonly CancellationTokenSource _cancellation;
    private readonly object _lifecycleGate = new();

    private Task? _listenTask;
    private bool _started;
    private bool _disposed;
    private volatile bool _isListening;
    private int _listenThreadId;

    /// <summary>
    /// 创建服务端。<paramref name="pipeName"/> 为空时使用 <see cref="DefaultPipeName"/>；
    /// <paramref name="onActivate"/> 在收到激活请求时被调用；
    /// <paramref name="cancellationToken"/> 可让外部提前结束监听。
    /// </summary>
    public SingleInstanceActivationServer(
        string? pipeName = null,
        Action? onActivate = null,
        CancellationToken cancellationToken = default)
    {
        PipeName = string.IsNullOrWhiteSpace(pipeName) ? DefaultPipeName : pipeName;
        _onActivate = onActivate;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    }

    /// <summary>本服务监听的管道名称。</summary>
    public string PipeName { get; }

    /// <summary>是否已启动监听任务（幂等；重复调用无副作用）。</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lifecycleGate)
                return _started && !_disposed;
        }
    }

    /// <summary>当前是否正有一个管道实例在等待连接。</summary>
    public bool IsListening => _isListening;

    /// <summary>启动后台监听。必须在 <see cref="Dispose"/> 之前调用；重复调用幂等。</summary>
    public void Start()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) return;

            _started = true;
            _listenTask = Task.Run(() => ListenLoopAsync(_cancellation.Token), CancellationToken.None);
        }
    }

    /// <summary>
    /// 停止监听并释放管道（可重复调用）。会等待监听任务收尾，确保同名管道可以被下一个实例复用；
    /// 监听线程自己调用（例如在回调里）时跳过等待，避免自等待死锁。
    /// </summary>
    public void Dispose()
    {
        Task? listenTask;
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            _disposed = true;
            listenTask = _listenTask;
        }

        try
        {
            _cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 并发 Dispose：另一个线程已经释放了令牌源。
        }

        if (listenTask != null && Environment.CurrentManagedThreadId != Volatile.Read(ref _listenThreadId))
        {
            try
            {
                listenTask.Wait(ShutdownWait);
            }
            catch (AggregateException)
            {
                // 退出路径不关心监听任务内部异常：它本来就会被逐次吞掉。
            }
        }

        _isListening = false;
        _cancellation.Dispose();
    }

    /// <summary>
    /// 监听循环：建管道 → 等连接 → 读一行 → 匹配激活文本则回调 → 重建管道。
    /// 只有取消（Dispose）才退出；其他异常按 <see cref="ErrorRetryDelayMilliseconds"/> 退避重试。
    /// </summary>
    private async Task ListenLoopAsync(CancellationToken cancellationToken)
    {
        Volatile.Write(ref _listenThreadId, Environment.CurrentManagedThreadId);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                // Dispose 时取消令牌要能把阻塞中的 WaitForConnection / ReadLine 立刻拔出来：
                // 关闭管道句柄会中断等待，监听任务不必等到下一个客户端才退出。
                using var cancellationRegistration = cancellationToken.Register(
                    static state => ((NamedPipeServerStream)state!).Dispose(),
                    pipe);

                _isListening = true;
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                var request = await ReadRequestAsync(pipe, cancellationToken).ConfigureAwait(false);
                if (IsActivateRequest(request))
                    RaiseActivated();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // 管道被占用 / 客户端异常断开等：这是后台体验服务，不能把异常冒到 UI。
                if (cancellationToken.IsCancellationRequested) break;

                try
                {
                    await Task.Delay(ErrorRetryDelayMilliseconds, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                _isListening = false;
            }
        }

        _isListening = false;
    }

    /// <summary>读取一行请求文本；客户端直接断开（无换行）时返回 null。</summary>
    private static async Task<string?> ReadRequestAsync(Stream pipe, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(
            pipe,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 128,
            leaveOpen: true);
        return await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsActivateRequest(string? request) =>
        string.Equals(request?.Trim(), ActivateMessage, StringComparison.OrdinalIgnoreCase);

    /// <summary>调用宿主回调；回调异常只影响本次激活，不能让监听循环退出。</summary>
    private void RaiseActivated()
    {
        var callback = _onActivate;
        if (callback is null) return;

        try
        {
            callback();
        }
        catch (Exception)
        {
            // 激活失败（窗口已关闭等）不应中断后续激活。
        }
    }
}
