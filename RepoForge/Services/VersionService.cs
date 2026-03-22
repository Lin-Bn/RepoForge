using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using RepoForge.Models;

namespace RepoForge.Services;

/// <summary>
/// Parses and writes version numbers in CI/version.h.j2 Jinja2 templates.
///
/// Template placeholder form (original template, never modified directly):
///   {{ version }}
///
/// Stored/managed form written by this tool:
///   {{ "1.2.3" }}
///
/// When the tool first saves a version it replaces {{ version }} with {{ "X.Y.Z" }}.
/// On subsequent saves it updates the existing {{ "X.Y.Z" }} inline literal.
/// Both forms render identically when Jinja2 processes the template.
/// </summary>
public static class VersionService
{
    private const string CIFolder = "version.h.j2";

    // Matches the managed form: {{ "1.2.3" }}
    private static readonly Regex _versionLiteralRegex = new(
        @"\{\{\s*""(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)""\s*\}\}",
        RegexOptions.Compiled);

    // Matches the original template placeholder: {{ version }}
    private static readonly Regex _versionPlaceholderRegex = new(
        @"\{\{\s*version\s*\}\}",
        RegexOptions.Compiled);

    /// <summary>
    /// Search for the version template file.
    /// When a profile is supplied its <c>FilePath</c> is tried first;
    /// otherwise the default CI/version.h.j2 location is used.
    /// Returns the full path if found, null otherwise.
    /// </summary>
    public static string? FindVersionFile(string repoRoot, TemplateProfile? profile = null)
    {
        if (profile != null)
        {
            var profilePath = Path.Combine(repoRoot,
                profile.FilePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(profilePath)) return profilePath;
        }

        // Primary location: <repo>/CI/version.h.j2
        var primary = Path.Combine(repoRoot, "CI", "version.h.j2");
        if (File.Exists(primary)) return primary;

        // Fallback: any first-level subfolder named CI
        foreach (var dir in Directory.EnumerateDirectories(repoRoot, "CI",
                     new EnumerationOptions { MaxRecursionDepth = 1 }))
        {
            var candidate = Path.Combine(dir, "version.h.j2");
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    /// <summary>
    /// Parse Major, Minor, Patch from the file content.
    /// When a profile is supplied its <c>MatchPattern</c> is used with the named group <c>version</c>;
    /// otherwise the default {{ "X.Y.Z" }} managed form is matched.
    /// Returns (0, 0, 0) when the version cannot be determined.
    /// </summary>
    public static (int Major, int Minor, int Patch) ParseVersion(string content, TemplateProfile? profile = null)
    {
        if (profile != null)
        {
            try
            {
                var pm = Regex.Match(content, profile.MatchPattern);
                if (pm.Success)
                {
                    var vg = pm.Groups["version"];
                    if (vg.Success)
                    {
                        var parts = vg.Value.Split('.');
                        if (parts.Length == 3
                            && int.TryParse(parts[0], out var maj)
                            && int.TryParse(parts[1], out var min)
                            && int.TryParse(parts[2], out var pat))
                            return (maj, min, pat);
                    }
                }
            }
            catch { /* fall through */ }
            return (0, 0, 0);
        }

        var m = _versionLiteralRegex.Match(content);
        if (m.Success
            && int.TryParse(m.Groups["major"].Value, out var major)
            && int.TryParse(m.Groups["minor"].Value, out var minor)
            && int.TryParse(m.Groups["patch"].Value, out var patch))
            return (major, minor, patch);

        return (0, 0, 0);
    }

    /// <summary>
    /// Write the version into the template content.
    /// When a profile is supplied its <c>MatchPattern</c> and <c>ReplaceWith</c> are used for the
    /// version field, then each <see cref="TemplateField"/> in <c>ExtraFields</c> is applied in order;
    /// otherwise the default {{ "X.Y.Z" }} form is written.
    /// </summary>
    public static string ApplyVersion(string content, int major, int minor, int patch, TemplateProfile? profile = null)
    {
        if (profile != null)
        {
            // Apply the main version field
            try
            {
                var rep = profile.ReplaceWith
                    .Replace("{MAJOR}", major.ToString())
                    .Replace("{MINOR}", minor.ToString())
                    .Replace("{PATCH}", patch.ToString());
                content = Regex.Replace(content, profile.MatchPattern, _ => rep);
            }
            catch { /* leave content unchanged for this field */ }

            // Apply every extra field in declaration order
            foreach (var field in profile.ExtraFields)
            {
                if (string.IsNullOrEmpty(field.MatchPattern)) continue;
                try
                {
                    var rep = field.ReplaceWith.Replace("{VALUE}", field.Value);
                    content = Regex.Replace(content, field.MatchPattern, _ => rep);
                }
                catch { /* skip malformed field */ }
            }

            return content;
        }

        var replacement = $"{{{{ \"{major}.{minor}.{patch}\" }}}}"; // {{ "X.Y.Z" }}
        if (_versionLiteralRegex.IsMatch(content))
            return _versionLiteralRegex.Replace(content, _ => replacement);
        return _versionPlaceholderRegex.Replace(content, _ => replacement);
    }

    /// <summary>
    /// Build a RepoVersionInfo for the given repo, loading the current version and template profile from disk.
    /// </summary>
    public static RepoVersionInfo LoadRepoVersion(string repoRoot, IEnumerable<string> projectNames)
    {
        var profile = TemplateProfileService.Load(repoRoot);
        var filePath = FindVersionFile(repoRoot, profile);
        int major = 0, minor = 0, patch = 0;

        if (filePath != null)
        {
            var content = File.ReadAllText(filePath);
            (major, minor, patch) = ParseVersion(content, profile);
        }

        return new RepoVersionInfo
        {
            RepoRoot = repoRoot,
            ProjectNames = [.. projectNames],
            VersionFilePath = filePath,
            Profile = profile,
            Major = major,
            Minor = minor,
            Patch = patch
        };
    }

    /// <summary>Write the edited version numbers back to the version template file.</summary>
    public static void SaveVersion(RepoVersionInfo info)
    {
        if (info.VersionFilePath == null)
            throw new InvalidOperationException("No version template file found for this repository.");

        var content = File.ReadAllText(info.VersionFilePath);
        var updated = ApplyVersion(content, info.Major, info.Minor, info.Patch, info.Profile);
        File.WriteAllText(info.VersionFilePath, updated, Encoding.UTF8);
    }
}
