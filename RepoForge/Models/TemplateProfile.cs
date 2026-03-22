namespace RepoForge.Models;

/// <summary>
/// Locates the version template and its rendered output file for a repository.
/// Persisted as <c>.repoforge-template.json</c> in the repository root.
/// </summary>
public class TemplateProfile
{
    /// <summary>Path to the version template file, relative to the repository root.</summary>
    public string FilePath { get; set; } = "CI/version.h.j2";

    /// <summary>
    /// Output file path (relative to repository root).
    /// When set, <see cref="FilePath"/> is the read-only source template and the rendered
    /// result is written here (created if it does not exist).
    /// When empty, <see cref="FilePath"/> is updated in-place.
    /// </summary>
    public string OutputFile { get; set; } = "";
}
