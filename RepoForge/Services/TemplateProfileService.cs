using System.IO;
using System.Text;
using System.Text.Json;
using RepoForge.Models;

namespace RepoForge.Services;

public static class TemplateProfileService
{
    private const string FileName = ".repoforge-template.json";

    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// Load the TemplateProfile for the given repository root.
    /// Returns a default profile if no file is found or parsing fails.
    /// </summary>
    public static TemplateProfile Load(string repoRoot)
    {
        var path = Path.Combine(repoRoot, FileName);
        if (!File.Exists(path)) return new TemplateProfile();
        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<TemplateProfile>(json, _jsonOptions) ?? new TemplateProfile();
        }
        catch
        {
            return new TemplateProfile();
        }
    }

    /// <summary>Persist the TemplateProfile to <c>.repoforge-template.json</c> in the repository root.</summary>
    public static void Save(string repoRoot, TemplateProfile profile)
    {
        var path = Path.Combine(repoRoot, FileName);
        var json = JsonSerializer.Serialize(profile, _jsonOptions);
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }
}
