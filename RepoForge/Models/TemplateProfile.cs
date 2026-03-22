namespace RepoForge.Models;

/// <summary>
/// Describes how to locate and update the version string inside a repo's template file.
/// Persisted as <c>.repoforge-template.json</c> in the repository root.
/// </summary>
public class TemplateProfile
{
    /// <summary>Path to the version template file, relative to the repository root.</summary>
    public string FilePath { get; set; } = "CI/version.h.j2";

    /// <summary>
    /// Regex to locate the version placeholder in the file.
    /// The optional named group <c>version</c> captures the embedded "X.Y.Z" string
    /// so the current version can be read back from disk.
    /// </summary>
    public string MatchPattern { get; set; } =
        @"\{\{\s*(?:""(?<version>[\d]+\.[\d]+\.[\d]+)""\s*|version\s*)\}\}";

    /// <summary>
    /// Text written to the file at each match location.
    /// The tokens <c>{MAJOR}</c>, <c>{MINOR}</c> and <c>{PATCH}</c>
    /// are replaced with the actual version numbers before writing.
    /// </summary>
    public string ReplaceWith { get; set; } = @"{{ ""{MAJOR}.{MINOR}.{PATCH}"" }}";

    /// <summary>
    /// Additional named fields beyond the standard version number, e.g. build number or commit hash.
    /// Each field has its own <see cref="TemplateField.MatchPattern"/> and
    /// <see cref="TemplateField.ReplaceWith"/> (with a <c>{VALUE}</c> token).
    /// Values are persisted here so they survive between sessions.
    /// </summary>
    public List<TemplateField> ExtraFields { get; set; } = [];
}
