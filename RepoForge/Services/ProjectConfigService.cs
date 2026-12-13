using System.IO;
using System.Text;
using System.Text.Json;
using RepoForge.Models;

namespace RepoForge.Services;

/// <summary>
/// projects.json / settings.json 的读写。
/// <para>
/// 默认位置仍是应用目录（与历史版本一致，已存在的 users 配置无需迁移）；
/// 构造时传入目录即可在测试里使用临时路径。
/// </para>
/// <para>
/// 容错约定：
/// <list type="bullet">
///   <item>读取失败不再抛异常 —— 损坏文件会被改名备份，返回空配置并通过 <see cref="LastError"/> 说明；</item>
///   <item>写入走「临时文件 + 改名」，避免写到一半崩溃留下半个 JSON；</item>
///   <item>写入失败返回 false 并记录原因，而不是让属性 setter 里的保存把整个界面炸掉。</item>
/// </list>
/// </para>
/// </summary>
public class ProjectConfigService
{
    private static readonly JsonSerializerOptions _jsonOpts = new() { WriteIndented = true };
    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _configPath;
    private readonly string _settingsPath;

    /// <summary>使用应用目录作为配置目录。</summary>
    public ProjectConfigService() : this(AppDomain.CurrentDomain.BaseDirectory) { }

    /// <summary>使用指定目录作为配置目录（测试用）。</summary>
    public ProjectConfigService(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        _configPath = Path.Combine(baseDirectory, "projects.json");
        _settingsPath = Path.Combine(baseDirectory, "settings.json");
    }

    public string ConfigPath => _configPath;
    public string SettingsPath => _settingsPath;

    /// <summary>最近一次读取/写入失败的原因；成功时为 <c>null</c>。</summary>
    public string? LastError { get; private set; }

    public ProjectConfig Load()
    {
        LastError = null;
        if (!File.Exists(_configPath)) return new ProjectConfig();

        try
        {
            var json = File.ReadAllText(_configPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<ProjectConfig>(json) ?? new ProjectConfig();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var backup = TryBackupCorrupt(_configPath);
            var fileName = Path.GetFileName(_configPath);
            LastError = backup == null
                ? $"无法读取 {fileName}：{ex.Message}"
                : $"无法读取 {fileName}：{ex.Message}（已备份为 {Path.GetFileName(backup)}）";
            return new ProjectConfig();
        }
    }

    /// <summary>写入项目列表；失败时返回 false 并设置 <see cref="LastError"/>。</summary>
    public bool Save(ProjectConfig config) => WriteAtomic(_configPath, config);

    /// <summary>
    /// 把当前 projects.json 复制为 projects.json.bak（迁移前调用）。
    /// 成功返回 true；文件不存在或复制失败返回 false 并设置 <see cref="LastError"/>。
    /// </summary>
    public bool BackupConfig()
    {
        LastError = null;
        try
        {
            if (!File.Exists(_configPath)) return false;
            File.Copy(_configPath, _configPath + ".bak", overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = $"无法备份 {Path.GetFileName(_configPath)}：{ex.Message}";
            return false;
        }
    }

    public AppSettings LoadSettings()
    {
        if (!File.Exists(_settingsPath)) return new AppSettings();
        try
        {
            var json = File.ReadAllText(_settingsPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // 设置项丢失的代价很小，静默回到默认值即可
            return new AppSettings();
        }
    }

    /// <summary>写入应用设置；失败时返回 false 并设置 <see cref="LastError"/>。</summary>
    public bool SaveSettings(AppSettings settings) => WriteAtomic(_settingsPath, settings);

    private bool WriteAtomic<T>(string path, T value)
    {
        LastError = null;
        try
        {
            var json = JsonSerializer.Serialize(value, _jsonOpts);
            var temp = path + ".tmp";
            File.WriteAllText(temp, json, _utf8NoBom);
            // 同卷改名是原子替换：要么旧文件完整，要么新文件完整，不会出现半截 JSON
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = $"无法写入 {Path.GetFileName(path)}：{ex.Message}";
            return false;
        }
    }

    /// <summary>把无法解析的文件改名留存（不删除用户数据），返回备份路径。</summary>
    private static string? TryBackupCorrupt(string path)
    {
        try
        {
            var backup = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(path, backup, overwrite: true);
            return backup;
        }
        catch
        {
            return null;
        }
    }
}
