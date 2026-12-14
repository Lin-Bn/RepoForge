using System.Globalization;
using System.IO;
using System.Text;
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

/// <summary>运行历史导出格式。</summary>
public enum RunHistoryExportFormat
{
    /// <summary>与落盘的 run-history.json 结构一致（带缩进）。</summary>
    Json,

    /// <summary>人读/表格友好的 CSV（UTF-8 BOM，逗号分隔，首行中文表头）。</summary>
    Csv
}

/// <summary>
/// 导出运行历史失败（目标目录不可建、路径被占用、路径是目录等）。
/// 消息里带上用户选择的目标路径，便于界面直接展示。
/// </summary>
public sealed class RunHistoryExportException(string path, string message, Exception? innerException = null)
    : Exception($"导出运行历史失败（{path}）：{message}", innerException)
{
    /// <summary>本次导出尝试写入的目标路径。</summary>
    public string Path { get; } = path;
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

    /// <summary>UTF-8 带 BOM：CSV 用 Excel 直接打开时中文不乱码。</summary>
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    /// <summary>UTF-8 不带 BOM：JSON 按规范不应带 BOM，避免第三方解析器拒绝。</summary>
    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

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

            MarkDirtyLocked();
        }
    }

    /// <summary>
    /// 清空全部运行历史：内存立刻为空，并调度一次防抖写盘（文件里最终是空数组 <c>[]</c>）。
    /// 与 <see cref="Append"/> 一致，**不做同步 IO**；需要确定性落盘时（界面确认清空、
    /// 测试、退出前）调用 <see cref="Flush"/>。清空之后 <see cref="Append"/> 仍正常工作。
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            EnsureLoadedLocked().Clear();
            MarkDirtyLocked();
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

    // ── 导出 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 把当前全部历史（最新在前）导出到 <paramref name="path"/>。
    /// 格式按扩展名推断：<c>.csv</c> → CSV，其余 → JSON。
    /// </summary>
    public void Export(string path)
        => Export(path, FormatFromExtension(path));

    /// <summary>把当前全部历史（最新在前）导出为指定格式。</summary>
    public void Export(string path, RunHistoryExportFormat format)
        => Export(path, format, Load());

    /// <summary>
    /// 把给定记录按给定格式原子导出：先写 <c>&lt;path&gt;.tmp</c> 再改名，
    /// 失败时不留下半截文件、也不覆盖原目标文件，并抛 <see cref="RunHistoryExportException"/>。
    /// </summary>
    public void Export(string path, RunHistoryExportFormat format, IReadOnlyList<RunHistoryEntry> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(entries);

        var isCsv = format == RunHistoryExportFormat.Csv;
        var text = isCsv
            ? ToCsv(entries)
            : JsonSerializer.Serialize(entries, JsonOpts);

        WriteAtomically(path, text, isCsv ? Utf8WithBom : Utf8WithoutBom);
    }

    /// <summary>按扩展名推断导出格式：<c>.csv</c> → CSV，其余一律 JSON。</summary>
    public static RunHistoryExportFormat FormatFromExtension(string path)
        => string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase)
            ? RunHistoryExportFormat.Csv
            : RunHistoryExportFormat.Json;

    // ── 内部 ────────────────────────────────────────────────────────────────

    private List<RunHistoryEntry> EnsureLoadedLocked()
        => _cache ??= Read();

    /// <summary>标记有改动并确保防抖写盘循环在跑（调用方必须持有 <see cref="_gate"/>）。</summary>
    private void MarkDirtyLocked()
    {
        _dirty = true;
        if (_saveLoopRunning) return;

        _saveLoopRunning = true;
        _ = Task.Run(SaveLoopAsync);
    }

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

    private static void WriteAtomically(string path, string content, Encoding encoding)
    {
        var temp = path + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            File.WriteAllText(temp, content, encoding);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or NotSupportedException or ArgumentException or PathTooLongException)
        {
            TryDelete(temp);
            throw new RunHistoryExportException(path, ex.Message, ex);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch { /* 清理临时文件尽力而为，不遮蔽真正的导出失败原因。 */ }
    }

    private static string ToCsv(IReadOnlyList<RunHistoryEntry> entries)
    {
        var builder = new StringBuilder();
        builder.Append("操作,开始时间,耗时,状态,工程\r\n");

        foreach (var entry in entries)
        {
            builder
                .Append(CsvField(entry.Operation)).Append(',')
                .Append(CsvField(entry.StartedAt.ToString("O", CultureInfo.InvariantCulture))).Append(',')
                .Append(CsvField(entry.Elapsed)).Append(',')
                .Append(CsvField(entry.Status)).Append(',')
                .Append(CsvField(string.Join("; ", entry.ProjectNames))).Append("\r\n");
        }

        return builder.ToString();
    }

    /// <summary>CSV 字段转义：含逗号/引号/换行时用双引号包裹，内部引号翻倍。</summary>
    private static string CsvField(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0) return value;

        return "\"" + value.Replace("\"", "\"\"") + "\"";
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
