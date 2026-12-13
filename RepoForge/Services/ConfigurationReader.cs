using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RepoForge.Services;

public static class ConfigurationReader
{
    private static readonly IReadOnlyList<string> Default = ["Debug|Any CPU", "Release|Any CPU"];

    public static IReadOnlyList<string> Read(string filePath)
    {
        if (!File.Exists(filePath)) return Default;
        try
        {
            return Path.GetExtension(filePath).ToLowerInvariant() switch
            {
                ".sln"  => ReadFromSln(filePath),
                ".vcxproj" => ReadFromXml(filePath),
                ".csproj" or ".vbproj" or ".fsproj" => ReadFromCsproj(filePath),
                _ => Default
            };
        }
        catch
        {
            return Default;
        }
    }

    // GlobalSection(SolutionConfigurationPlatforms) 节解析
    private static IReadOnlyList<string> ReadFromSln(string path)
    {
        var configs = new List<string>();
        bool inSection = false;
        foreach (var line in File.ReadLines(path))
        {
            var t = line.Trim();
            if (t.StartsWith("GlobalSection(SolutionConfigurationPlatforms)"))
                inSection = true;
            else if (t == "EndGlobalSection" && inSection)
                break;
            else if (inSection && t.Contains('='))
                configs.Add(t[..t.IndexOf('=')].Trim());
        }
        return configs.Count > 0 ? configs : Default;
    }

    // <ProjectConfiguration Include="Debug|Win32"> 节点解析（vcxproj）
    private static IReadOnlyList<string> ReadFromXml(string path)
    {
        var doc = XDocument.Load(path);
        var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
        var configs = doc.Descendants(ns + "ProjectConfiguration")
                         .Select(e => e.Attribute("Include")?.Value)
                         .OfType<string>()
                         .ToList();
        return configs.Count > 0 ? configs : Default;
    }

    // csproj：优先 <Configurations>/<Platforms>，次选 PropertyGroup Condition 属性
    private static IReadOnlyList<string> ReadFromCsproj(string path)
    {
        var doc = XDocument.Load(path);
        var ns = doc.Root?.Name.Namespace ?? XNamespace.None;

        var cfgEl = doc.Descendants(ns + "Configurations").FirstOrDefault();
        if (cfgEl != null)
        {
            var cfgs = cfgEl.Value.Split(';', StringSplitOptions.RemoveEmptyEntries)
                            .Select(c => c.Trim())
                            .ToList();
            if (cfgs.Count == 0) return Default;   // 空 <Configurations> 不能让界面得到空下拉

            var pltEl = doc.Descendants(ns + "Platforms").FirstOrDefault();
            var platforms = pltEl?.Value
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim() == "AnyCPU" ? "Any CPU" : p.Trim())
                .ToList() ?? ["Any CPU"];
            if (platforms.Count == 0) platforms = ["Any CPU"];
            return cfgs.SelectMany(c => platforms.Select(p => $"{c}|{p}")).ToList();
        }

        var conditions = doc.Descendants(ns + "PropertyGroup")
            .Select(pg => pg.Attribute("Condition")?.Value)
            .OfType<string>()
            .Select(v =>
            {
                var m = Regex.Match(v, @"==\s*'([^'|]+)\|([^']+)'");
                return m.Success
                    ? $"{m.Groups[1].Value.Trim()}|{m.Groups[2].Value.Trim().Replace("AnyCPU", "Any CPU")}"
                    : null;
            })
            .OfType<string>()
            .Distinct()
            .ToList();

        return conditions.Count > 0 ? conditions : Default;
    }
}
