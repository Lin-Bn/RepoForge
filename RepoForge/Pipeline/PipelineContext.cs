namespace RepoForge.Pipeline;

/// <summary>
/// 节点执行时的上下文，贯穿整条 Pipeline 传递。
/// 携带取消令牌、日志回调、以及可由节点写入的共享属性包。
/// </summary>
public sealed class PipelineContext
{
    // 并行阶段里节点会在不同线程上读写共享属性，必须用线程安全的容器
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _properties =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>全局日志回调（写入主输出面板）。</summary>
    public Action<string> OnOutput { get; }

    /// <summary>取消令牌。节点应在每步开始前检查。</summary>
    public CancellationToken CancellationToken { get; }

    public PipelineContext(Action<string> onOutput, CancellationToken cancellationToken)
    {
        OnOutput = onOutput;
        CancellationToken = cancellationToken;
    }

    /// <summary>写入共享属性（节点间通信）。</summary>
    public void Set<T>(string key, T value) where T : notnull
        => _properties[key] = value;

    /// <summary>读取共享属性，不存在时返回 default。</summary>
    public T? Get<T>(string key)
        => _properties.TryGetValue(key, out var v) && v is T typed ? typed : default;

    /// <summary>是否已取消。</summary>
    public bool IsCancelled => CancellationToken.IsCancellationRequested;
}
