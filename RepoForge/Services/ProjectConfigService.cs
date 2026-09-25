using System.IO;
using System.Text.Json;
using RepoForge.Models;

namespace RepoForge.Services;

public class ProjectConfigService
{
    private static readonly string ConfigPath =
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "projects.json");

    private static readonly string SettingsPath =
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");

    private static readonly JsonSerializerOptions _jsonOpts =
        new() { WriteIndented = true };

    public ProjectConfig Load()
    {
        if (!File.Exists(ConfigPath)) return new ProjectConfig();
        var json = File.ReadAllText(ConfigPath, System.Text.Encoding.UTF8);
        return JsonSerializer.Deserialize<ProjectConfig>(json) ?? new ProjectConfig();
    }

    public void Save(ProjectConfig config)
    {
        var json = JsonSerializer.Serialize(config, _jsonOpts);
        File.WriteAllText(ConfigPath, json, new System.Text.UTF8Encoding(false));
    }

    public AppSettings LoadSettings()
    {
        if (!File.Exists(SettingsPath)) return new AppSettings();
        try
        {
            var json = File.ReadAllText(SettingsPath, System.Text.Encoding.UTF8);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, _jsonOpts);
        File.WriteAllText(SettingsPath, json, new System.Text.UTF8Encoding(false));
    }
}
