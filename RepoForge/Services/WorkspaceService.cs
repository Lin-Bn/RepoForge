using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;

namespace RepoForge.Services;

/// <summary>
/// 一个工作区：独立的一套工程列表、应用设置、模板目录与运行历史。
/// <para>
/// 身份由 <see cref="Id"/>（目录名）确定，<see cref="Name"/> 只是显示名——
/// 重命名不会移动目录，因此外部脚本/备份引用的路径保持稳定。
/// </para>
/// </summary>
public sealed class WorkspaceInfo : INotifyPropertyChanged, IEquatable<WorkspaceInfo>
{
    private string _name = string.Empty;

    /// <summary>稳定标识（工作区目录名）。</summary>
    public required string Id { get; init; }

    /// <summary>显示名称（可重命名，不影响目录）。</summary>
    public string Name
    {
        get => _name;
        set
        {
            if (string.Equals(_name, value, StringComparison.Ordinal)) return;
            _name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    /// <summary>工作区目录（存放 projects.json / settings.json / templates / run-history.json）。</summary>
    public required string Directory { get; init; }

    public DateTime CreatedAt { get; init; }

    public string ConfigPath => Path.Combine(Directory, WorkspaceService.ProjectsFileName);
    public string SettingsPath => Path.Combine(Directory, WorkspaceService.SettingsFileName);
    public string RunHistoryPath => Path.Combine(Directory, WorkspaceService.RunHistoryFileName);
    public string TemplatesDirectory => Path.Combine(Directory, WorkspaceService.TemplatesFolderName);

    public bool Equals(WorkspaceInfo? other)
        => other != null && string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => Equals(obj as WorkspaceInfo);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Id);

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>应用级状态（不属于任何工作区）：上次使用的工作区。</summary>
internal sealed class WorkspaceAppState
{
    public string? LastWorkspaceId { get; set; }
}

/// <summary>
/// 工作区存储：目录布局、列举、增删改、上次使用的工作区，以及首次运行从旧版配置迁移。
/// <para>
/// 布局：
/// <code>
/// %LocalAppData%\RepoForge\
///   app.json                      ← { LastWorkspaceId }
///   workspaces\
///     Default\
///       workspace.json            ← { Name, CreatedAt }
///       projects.json / settings.json / run-history.json
///       templates\                ← 画布模板 *.pipeline.json
/// </code>
/// </para>
/// 目录存在即视为工作区（有 workspace.json 或 projects.json），因此手工复制一个目录也能被识别。
/// </summary>
public sealed class WorkspaceService
{
    public const string DefaultWorkspaceId = "Default";
    public const string ProjectsFileName = "projects.json";
    public const string SettingsFileName = "settings.json";
    public const string RunHistoryFileName = "run-history.json";
    public const string TemplatesFolderName = "templates";
    internal const string WorkspaceFileName = "workspace.json";
    internal const string AppStateFileName = "app.json";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _legacyDirectory;

    /// <summary>
    /// 使用默认位置（%LocalAppData%\RepoForge）与旧配置目录（程序目录）。
    /// <para>
    /// 可用环境变量覆盖，便于「不碰真实数据」的自动化测试与便携模式：
    /// <c>REPOFORGE_DATA_ROOT</c>（工作区根目录）、<c>REPOFORGE_LEGACY_ROOT</c>（旧配置目录）。
    /// </para>
    /// </summary>
    public WorkspaceService() : this(DefaultRootDirectory(), DefaultLegacyDirectory()) { }

    /// <summary>指定工作区根目录与旧配置目录（测试用）。</summary>
    public WorkspaceService(string rootDirectory, string legacyDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = rootDirectory;
        _legacyDirectory = legacyDirectory;
    }

    public static string DefaultRootDirectory()
    {
        // 测试 / 便携模式：把数据根整体指向别处，避免碰到真实的 %LocalAppData%\RepoForge
        var overridden = Environment.GetEnvironmentVariable("REPOFORGE_DATA_ROOT");
        if (!string.IsNullOrWhiteSpace(overridden)) return overridden;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RepoForge");
    }

    /// <summary>旧版配置目录（首次迁移的来源）；测试或便携模式可用环境变量覆盖。</summary>
    private static string DefaultLegacyDirectory()
    {
        var overridden = Environment.GetEnvironmentVariable("REPOFORGE_LEGACY_ROOT");
        return string.IsNullOrWhiteSpace(overridden) ? AppDomain.CurrentDomain.BaseDirectory : overridden;
    }

    public string RootDirectory { get; }

    public string WorkspacesDirectory => Path.Combine(RootDirectory, "workspaces");

    internal string AppStatePath => Path.Combine(RootDirectory, AppStateFileName);

    // ── 列举 ────────────────────────────────────────────────────────────────

    /// <summary>列出全部工作区（按目录名排序）。</summary>
    public IReadOnlyList<WorkspaceInfo> List()
    {
        try
        {
            if (!Directory.Exists(WorkspacesDirectory)) return [];

            var result = new List<WorkspaceInfo>();
            foreach (var dir in Directory.EnumerateDirectories(WorkspacesDirectory)
                         .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
            {
                var id = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(id) || id.StartsWith('.')) continue;

                // 目录存在即视为工作区：有描述文件，或至少有工程列表（手工拷进来的目录）
                if (!File.Exists(Path.Combine(dir, WorkspaceFileName)) &&
                    !File.Exists(Path.Combine(dir, ProjectsFileName)))
                    continue;

                result.Add(LoadWorkspace(dir, id));
            }
            // 展示顺序按显示名（目录名只是 id，可能是 "Default" 或拼音不友好的 slug）
            return [.. result.OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase)];
        }
        catch
        {
            return [];
        }
    }

    public WorkspaceInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return List().FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    // ── 增删改 ──────────────────────────────────────────────────────────────

    /// <summary>新建工作区（目录 + 模板目录 + 描述文件）。名称重复时会得到唯一目录名。</summary>
    public WorkspaceInfo Create(string name, string? preferredId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Directory.CreateDirectory(WorkspacesDirectory);
        // preferredId 也必须走同一套 slug/非法字符过滤：否则未来接入外部输入时
        // "..\x" 会逃出工作区目录，或 "a:b" 直接抛异常。
        var baseId = Slug(string.IsNullOrWhiteSpace(preferredId) ? name : preferredId!);
        // Windows 保留设备名（CON/AUX/NUL/COM1…）不能作为目录名
        if (IsReservedName(baseId)) baseId = "workspace";
        var id = UniqueId(baseId);
        var dir = Path.Combine(WorkspacesDirectory, id);

        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, TemplatesFolderName));

        var workspace = new WorkspaceInfo
        {
            Id = id,
            Name = name.Trim(),
            Directory = dir,
            CreatedAt = DateTime.Now
        };
        WriteWorkspaceFile(workspace);
        return workspace;
    }

    /// <summary>重命名工作区（只改显示名，目录不变）。</summary>
    public bool Rename(string id, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var workspace = Find(id);
        if (workspace == null) return false;

        workspace.Name = name.Trim();
        return WriteWorkspaceFile(workspace);
    }

    /// <summary>删除工作区目录。**至少保留一个工作区**，否则返回 false。</summary>
    public bool Delete(string id)
    {
        var all = List();
        if (all.Count <= 1) return false;

        var workspace = all.FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));
        if (workspace == null) return false;

        try
        {
            Directory.Delete(workspace.Directory, recursive: true);
        }
        catch
        {
            return false;
        }

        if (string.Equals(LastWorkspaceId, id, StringComparison.OrdinalIgnoreCase))
            SetLastWorkspaceId(null);
        return true;
    }

    // ── 上次使用的工作区 ────────────────────────────────────────────────────

    public string? LastWorkspaceId
    {
        get
        {
            try
            {
                if (!File.Exists(AppStatePath)) return null;
                var state = JsonSerializer.Deserialize<WorkspaceAppState>(
                    File.ReadAllText(AppStatePath, Encoding.UTF8), JsonOpts);
                return state?.LastWorkspaceId;
            }
            catch
            {
                return null;
            }
        }
    }

    public void SetLastWorkspaceId(string? id)
    {
        try
        {
            Directory.CreateDirectory(RootDirectory);
            WriteAtomic(AppStatePath, JsonSerializer.Serialize(
                new WorkspaceAppState { LastWorkspaceId = id }, JsonOpts));
        }
        catch
        {
            // 记忆上次工作区失败不影响使用
        }
    }

    // ── 启动解析与迁移 ──────────────────────────────────────────────────────

    /// <summary>
    /// 解析启动工作区：
    /// <list type="number">
    ///   <item>没有任何工作区时创建默认工作区，并把旧版（程序目录下的 projects.json / settings.json、
    ///         以及 LocalAppData 根目录的 run-history.json）迁移进来；</item>
    ///   <item>优先使用上次的工作区，其次默认工作区，最后列表第一个。</item>
    /// </list>
    /// 工作区根目录不可写时退化为「以程序目录为工作区」的只读可用模式，而不是启动崩溃。
    /// </summary>
    public WorkspaceInfo ResolveStartupWorkspace()
    {
        var all = List();
        if (all.Count == 0)
        {
            try
            {
                var created = Create("默认工作区", DefaultWorkspaceId);
                MigrateLegacy(created);
                SetLastWorkspaceId(created.Id);
                return created;
            }
            catch
            {
                return new WorkspaceInfo
                {
                    Id = "Fallback",
                    Name = "默认工作区",
                    Directory = _legacyDirectory
                };
            }
        }

        var last = LastWorkspaceId;
        var chosen = all.FirstOrDefault(w => string.Equals(w.Id, last, StringComparison.OrdinalIgnoreCase))
                     ?? all.FirstOrDefault(w => string.Equals(w.Id, DefaultWorkspaceId, StringComparison.OrdinalIgnoreCase))
                     ?? all[0];

        SetLastWorkspaceId(chosen.Id);
        return chosen;
    }

    /// <summary>把旧版配置复制到第一个工作区（目标已存在则跳过；旧文件保持原样）。</summary>
    private void MigrateLegacy(WorkspaceInfo workspace)
    {
        CopyIfMissing(Path.Combine(_legacyDirectory, ProjectsFileName), workspace.ConfigPath);
        CopyIfMissing(Path.Combine(_legacyDirectory, SettingsFileName), workspace.SettingsPath);
        // 旧版运行历史是全局单文件，落在 RootDirectory 根上
        CopyIfMissing(Path.Combine(RootDirectory, RunHistoryFileName), workspace.RunHistoryPath);
    }

    private static void CopyIfMissing(string source, string destination)
    {
        try
        {
            if (!File.Exists(source) || File.Exists(destination)) return;
            var dir = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(source, destination);
        }
        catch
        {
            // 读不到旧配置（权限/占用）时保持空工作区，不阻断启动
        }
    }

    // ── 内部 ────────────────────────────────────────────────────────────────

    private static WorkspaceInfo LoadWorkspace(string directory, string id)
    {
        var name = id;
        var createdAt = DateTime.Now;

        try
        {
            var file = Path.Combine(directory, WorkspaceFileName);
            if (File.Exists(file))
            {
                var meta = JsonSerializer.Deserialize<WorkspaceFile>(
                    File.ReadAllText(file, Encoding.UTF8), JsonOpts);
                if (!string.IsNullOrWhiteSpace(meta?.Name)) name = meta!.Name!;
                if (meta?.CreatedAt is { } created && created != default) createdAt = created;
            }
        }
        catch
        {
            // 描述文件坏了就用目录名，工作区仍可用
        }

        return new WorkspaceInfo { Id = id, Name = name, Directory = directory, CreatedAt = createdAt };
    }

    private static bool WriteWorkspaceFile(WorkspaceInfo workspace)
    {
        try
        {
            var json = JsonSerializer.Serialize(
                new WorkspaceFile { Name = workspace.Name, CreatedAt = workspace.CreatedAt }, JsonOpts);
            WriteAtomic(Path.Combine(workspace.Directory, WorkspaceFileName), json);
            return true;
        }
        catch
        {
            // 描述文件写失败只影响显示名，下次启动回退到目录名
            return false;
        }
    }

    /// <summary>Windows 保留设备名（不区分大小写，且带扩展名同样非法）。</summary>
    private static bool IsReservedName(string id)
    {
        var stem = id.Split('.')[0];
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase))
            return true;

        for (var i = 1; i <= 9; i++)
            if (stem.Equals($"COM{i}", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals($"LPT{i}", StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }

    private static void WriteAtomic(string path, string json)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    private string UniqueId(string baseId)
    {
        var id = baseId;
        var suffix = 2;
        while (Directory.Exists(Path.Combine(WorkspacesDirectory, id)))
            id = $"{baseId}-{suffix++}";
        return id;
    }

    /// <summary>把显示名转成目录名：只保留字母/数字，其余折叠为 '-'。</summary>
    internal static string Slug(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.Trim())
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '-');

        var slug = sb.ToString().Trim('-', '.', ' ');
        if (slug.Length == 0) slug = "workspace";
        return slug.Length > 40 ? slug[..40] : slug;
    }

    /// <summary>workspace.json 的内容（Id 以目录名为准，不落盘以免自相矛盾）。</summary>
    private sealed class WorkspaceFile
    {
        public string? Name { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
