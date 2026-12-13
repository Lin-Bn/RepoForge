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
/// </summary>
public sealed class RunHistoryService
{
    public const int MaxEntries = 200;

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

    /// <summary>使用旧版全局路径（无工作区时）。</summary>
    public RunHistoryService() : this(DefaultFilePath) { }

    /// <summary>使用指定文件（工作区内的 run-history.json）。</summary>
    public RunHistoryService(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    /// <summary>追加一条运行记录并保存。线程安全（同步写文件）。</summary>
    public void Append(RunHistoryEntry entry)
    {
        // 先读后写必须整体串行，否则并行阶段的两次完成回调可能互相覆盖
        lock (_gate)
        {
            var list = Load();
            list.Insert(0, entry);
            if (list.Count > MaxEntries)
                list.RemoveRange(MaxEntries, list.Count - MaxEntries);
            Save(list);
        }
    }

    /// <summary>加载历史记录列表（文件不存在时返回空列表）。</summary>
    public List<RunHistoryEntry> Load()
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

    private void Save(List<RunHistoryEntry> list)
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // 临时文件 + 改名：写到一半崩溃不会留下半个 JSON
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(list, JsonOpts));
            File.Move(temp, _filePath, overwrite: true);
        }
        catch
        {
            // 历史记录写失败不影响主流程
        }
    }
}
