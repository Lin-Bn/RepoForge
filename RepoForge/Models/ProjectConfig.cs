namespace RepoForge.Models;

public class ProjectConfig
{
    public List<ProjectEntry> Projects { get; set; } = [];
}

public class ProjectEntry
{
    public string Name { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public bool IsSelected { get; set; } = true;
    public string SelectedConfiguration { get; set; } = "Debug|Any CPU";
    public List<string> DependencyNames { get; set; } = [];
    public bool DoBuild { get; set; } = true;
    public bool DoRebuild { get; set; } = false;
    public List<ScriptEntry> Scripts { get; set; } = [];
}
