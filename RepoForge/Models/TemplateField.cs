namespace RepoForge.Models;

/// <summary>
/// A single named extra field in a version template beyond the standard Major/Minor/Patch version.
/// Persisted inside <see cref="TemplateProfile.ExtraFields"/>.
/// </summary>
public class TemplateField
{
    /// <summary>Display name shown in the template editor, e.g. "Build Number".</summary>
    public string Name { get; set; } = "field";

    /// <summary>
    /// Regex that matches this field's placeholder in the template file.
    /// Should cover both the original Jinja2 variable form and any previously written managed form
    /// so that round-trips work correctly.
    /// </summary>
    public string MatchPattern { get; set; } = @"\{\{\s*field\s*\}\}";

    /// <summary>
    /// Text written to the file at each match location.
    /// The token <c>{VALUE}</c> is substituted with <see cref="Value"/> before writing.
    /// Example: <c>{{ "{VALUE}" }}</c> → <c>{{ "42" }}</c>
    /// </summary>
    public string ReplaceWith { get; set; } = @"{{ ""{VALUE}"" }}";

    /// <summary>Current value of this field, persisted in <c>.repoforge-template.json</c>.</summary>
    public string Value { get; set; } = "";
}
