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
/// 持久化运行历史到 %LocalAppData%\RepoForge\run-history.json。
/// 最多保留 <see cref="MaxEntries"/> 条（默认 200）。
/// </summary>
public sealed class RunHistoryService
{
    public const int MaxEntries = 200;

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RepoForge", "run-history.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>追加一条运行记录并保存。线程安全（同步写文件）。</summary>
    public void Append(RunHistoryEntry entry)
    {
        var list = Load();
        list.Insert(0, entry);
        if (list.Count > MaxEntries)
            list.RemoveRange(MaxEntries, list.Count - MaxEntries);
        Save(list);
    }

    /// <summary>加载历史记录列表（文件不存在时返回空列表）。</summary>
    public List<RunHistoryEntry> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<List<RunHistoryEntry>>(json, JsonOpts) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static void Save(List<RunHistoryEntry> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(list, JsonOpts));
        }
        catch
        {
            // 历史记录写失败不影响主流程
        }
    }
}
