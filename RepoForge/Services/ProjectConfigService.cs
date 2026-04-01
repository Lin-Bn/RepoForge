using System.IO;
using System.Text.Json;
using RepoForge.Models;

namespace RepoForge.Services;

public class ProjectConfigService
{
    private static readonly string ConfigPath =
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "projects.json");

    public ProjectConfig Load()
    {
        if (!File.Exists(ConfigPath)) return new ProjectConfig();
        var json = File.ReadAllText(ConfigPath, System.Text.Encoding.UTF8);
        return JsonSerializer.Deserialize<ProjectConfig>(json) ?? new ProjectConfig();
    }

    public void Save(ProjectConfig config)
    {
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(ConfigPath, json, new System.Text.UTF8Encoding(false));
    }
}
