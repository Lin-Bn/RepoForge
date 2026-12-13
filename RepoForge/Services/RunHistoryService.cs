using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RepoForge.Services;

/// <summary>
/// 单次运行的历史记录条目。
/// </summary>
public sealed class RunHistoryEntry
{
    public string Operation { get; init; } = string.Empty;
    public DateTime StartedAt { get; init; }
    public string Elapsed { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public List<string> ProjectNames { get; init; } = [];
    public string ProjectNamesDisplay => string.Join(", ", ProjectNames);
}

/// <summary>
/// 持久化运行历史。默认落在 %LocalAppData%\RepoForge\run-history.json；
/// 工作区模式下由 <see cref="WorkspaceInfo.RunHistoryPath"/> 指定，使各工作区的历史互不干扰。
/// 最多保留 <see cref="MaxEntries"/> 条（默认 200）。
/// <para>
/// 读写策略：内存里保留唯一一份列表，<see cref="Append"/> 只改内存；
/// 落盘由后台任务**防抖**合并（约 400ms），因此 UI 线程不会因为写 JSON 卡顿。
/// 需要确定性落盘时（测试、退出前）调用 <see cref="Flush"/>。
/// </para>
/// </summary>
public sealed class RunHistoryService
{
    public const int MaxEntries = 200;

    /// <summary>把连续追加合并成一次写盘的等待时间。</summary>
    internal const int SaveDebounceMilliseconds = 400;

    private static readonly string DefaultFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RepoForge", "run-history.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _filePath;
    private readonly object _gate = new();
    private readonly object _writeGate = new();

    private List<RunHistoryEntry>? _cache;
    private bool _dirty;
    private bool _saveLoopRunning;

    // 快照版本号：防止「旧快照晚写」覆盖「新快照」（Flush 与后台写并发时）
    private long _nextVersion;
    private long _writtenVersion;

    /// <summary>使用旧版全局路径（无工作区时）。</summary>
    public RunHistoryService() : this(DefaultFilePath) { }

    /// <summary>使用指定文件（工作区内的 run-history.json）。</summary>
    public RunHistoryService(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    /// <summary>
    /// 追加一条运行记录。只改内存并调度一次防抖写盘，**不做同步 IO**。
    /// 线程安全：并行阶段的多个完成回调可以同时调用。
    /// </summary>
    public void Append(RunHistoryEntry entry)
    {
        lock (_gate)
        {
            var list = EnsureLoadedLocked();
            list.Insert(0, entry);
            if (list.Count > MaxEntries)
                list.RemoveRange(MaxEntries, list.Count - MaxEntries);

            _dirty = true;
            if (!_saveLoopRunning)
            {
                _saveLoopRunning = true;
                _ = Task.Run(SaveLoopAsync);
            }
        }
    }

    /// <summary>加载历史记录列表（返回快照；首次访问才读文件）。</summary>
    public List<RunHistoryEntry> Load()
    {
        lock (_gate)
            return [.. EnsureLoadedLocked().Select(Copy)];
    }

    /// <summary>
    /// 立即把未落盘的改动写入文件并等待完成。用于测试与退出前，保证确定性。
    /// </summary>
    public void Flush()
    {
        List<RunHistoryEntry>? snapshot = null;
        long version = 0;

        lock (_gate)
        {
            // dirty：有新改动；在途：后台循环已取走快照但可能还没写完。
            // 两种情况都再取一个**更新**的快照，并在 _writeGate 上等前面写完，保证返回时已落盘。
            if (_dirty || Volatile.Read(ref _writtenVersion) < _nextVersion)
            {
                snapshot = [.. EnsureLoadedLocked()];
                version = ++_nextVersion;
                _dirty = false;
            }
        }

        if (snapshot != null)
            WriteSnapshot(snapshot, version);
    }

    // ── 内部 ────────────────────────────────────────────────────────────────

    private List<RunHistoryEntry> EnsureLoadedLocked()
        => _cache ??= Read();

    private List<RunHistoryEntry> Read()
    {
        try
        {
            if (!File.Exists(_filePath)) return [];
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<List<RunHistoryEntry>>(json, JsonOpts) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private async Task SaveLoopAsync()
    {
        while (true)
        {
            await Task.Delay(SaveDebounceMilliseconds).ConfigureAwait(false);

            List<RunHistoryEntry>? snapshot = null;
            long version = 0;

            lock (_gate)
            {
                if (_dirty)
                {
                    snapshot = [.. EnsureLoadedLocked()];
                    version = ++_nextVersion;
                    _dirty = false;
                }
                else
                {
                    _saveLoopRunning = false;   // 没有新改动：退出循环
                    return;
                }
            }

            WriteSnapshot(snapshot, version);
        }
    }

    private void WriteSnapshot(List<RunHistoryEntry> list, long version)
    {
        lock (_writeGate)
        {
            // 已经有更新的快照写过了：旧快照直接丢弃（避免覆盖）
            if (version <= _writtenVersion) return;

            try
            {
                var dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                // 临时文件 + 改名：写到一半崩溃不会留下半个 JSON
                var temp = _filePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(list, JsonOpts));
                File.Move(temp, _filePath, overwrite: true);
                _writtenVersion = version;
            }
            catch
            {
                // 历史记录写失败不影响主流程；把 dirty 置回，下一次 Append/Flush 会重试
                lock (_gate) _dirty = true;
            }
        }
    }

    private static RunHistoryEntry Copy(RunHistoryEntry entry) => new()
    {
        Operation = entry.Operation,
        StartedAt = entry.StartedAt,
        Elapsed = entry.Elapsed,
        Status = entry.Status,
        ProjectNames = [.. entry.ProjectNames]
    };
}
