using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using RepoForge.Models;

namespace RepoForge.Services;

/// <summary>
/// Parses and writes version numbers in CI/version.h.j2 templates.
///
/// Supports three forms, detected automatically:
///
///   1. Plain C++ return literal:
///        inline QString version() { return "1.2.3"; }
///        — version digits replaced in-place, surrounding syntax untouched.
///
///   2. Jinja2 single-quoted or double-quoted literal:
///        {{ '1.2.3' }}  /  {{ "1.2.3" }}
///        — rendered to the plain version string (same as Jinja2 would produce).
///
///   3. Jinja2 variable placeholder:
///        {{ version }}
///        — rendered to the plain version string on first save;
///          the file then falls into form 1 or 2 for subsequent saves.
///
/// On save every form produces a plain version string so the result is
/// always valid, compilable C++ with no leftover template syntax.
/// </summary>
public static class VersionService
{
    private const string CIFolder = "version.h.j2";

    // Matches the managed form: {{ '1.2.3' }} (preferred) or legacy {{ "1.2.3" }}
    private static readonly Regex _versionLiteralRegex = new(
        @"\{\{\s*[""'](?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)[""']\s*\}\}",
        RegexOptions.Compiled);

    // Matches the original template placeholder: {{ version }}
    private static readonly Regex _versionPlaceholderRegex = new(
        @"\{\{\s*version\s*\}\}",
        RegexOptions.Compiled);

    // Matches the version number inside a C++ return literal: return "1.2.3"
    private static readonly Regex _cppReturnVersionRegex = new(
        @"(?<=return\s+"")(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?="")",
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
    /// Tries the C++ return literal form first, then the Jinja2 managed forms.
    /// Returns (0, 0, 0) when the version cannot be determined.
    /// </summary>
    public static (int Major, int Minor, int Patch) ParseVersion(string content)
        => TryParseVersion(content, out var version) ? version : (0, 0, 0);

    /// <summary>
    /// 与 <see cref="ParseVersion"/> 相同，但能区分「解析失败」与「真的是 0.0.0」——
    /// 后者是合法版本号，不能再用 (0,0,0) 当哨兵。
    /// </summary>
    public static bool TryParseVersion(string content, out (int Major, int Minor, int Patch) version)
    {
        var m = _cppReturnVersionRegex.Match(content);
        if (!m.Success)
            m = _versionLiteralRegex.Match(content);

        if (m.Success
            && int.TryParse(m.Groups["major"].Value, out var major)
            && int.TryParse(m.Groups["minor"].Value, out var minor)
            && int.TryParse(m.Groups["patch"].Value, out var patch))
        {
            version = (major, minor, patch);
            return true;
        }

        version = default;
        return false;
    }

    /// <summary>
    /// Render the version into the template content and return the result.
    /// <list type="bullet">
    ///   <item><c>return "1.0.0"</c> → digits replaced, surrounding syntax kept.</item>
    ///   <item><c>{{ '1.0.0' }}</c> / <c>{{ "1.0.0" }}</c> → rendered to <c>1.2.3</c>.</item>
    ///   <item><c>{{ version }}</c> → rendered to <c>1.2.3</c> (first-save conversion).</item>
    /// </list>
    /// </summary>
    public static string ApplyVersion(string content, int major, int minor, int patch)
        => TryApplyVersion(content, major, minor, patch, out var rendered)
            ? rendered
            : throw new InvalidOperationException(
                "No version marker found in the template. Expected `return \"x.y.z\"`, " +
                "`{{ 'x.y.z' }}` or `{{ version }}`.");

    /// <summary>
    /// <see cref="ApplyVersion"/> 的可失败版本：模板里三种标记都不存在时返回 <c>false</c>，
    /// 调用方据此报错而不是「原样写回 + 报成功」。
    /// </summary>
    public static bool TryApplyVersion(string content, int major, int minor, int patch, out string rendered)
    {
        var plain = $"{major}.{minor}.{patch}";
        var found = false;
        var result = content;

        // Apply every supported form, not just the first one: a template may contain
        // both a C++ return literal and a Jinja placeholder. Early-returning here used
        // to report success while leaving the other marker untouched (P2-9).
        // Plain C++ return "1.2.3" — replace only the digits, keep surrounding syntax
        if (_cppReturnVersionRegex.IsMatch(result))
        {
            result = _cppReturnVersionRegex.Replace(result, _ => plain);
            found = true;
        }

        // Jinja2 literal {{ '1.2.3' }} or {{ "1.2.3" }} — render to plain value
        if (_versionLiteralRegex.IsMatch(result))
        {
            result = _versionLiteralRegex.Replace(result, _ => plain);
            found = true;
        }

        // Jinja2 placeholder {{ version }} — render to plain value
        if (_versionPlaceholderRegex.IsMatch(result))
        {
            result = _versionPlaceholderRegex.Replace(result, _ => plain);
            found = true;
        }

        rendered = found ? result : content;
        return found;
    }

    /// <summary>
    /// Build a RepoVersionInfo for the given repo, loading the current version and template profile from disk.
    /// </summary>
    public static RepoVersionInfo LoadRepoVersion(string repoRoot, IEnumerable<string> projectNames, bool isGitRepo = true)
    {
        var profile = TemplateProfileService.Load(repoRoot);

        // Locate the template file
        var templatePath = FindVersionFile(repoRoot, profile);

        // Determine the output path (may not exist on disk yet)
        string? outputPath = null;
        if (templatePath != null)
        {
            outputPath = string.IsNullOrEmpty(profile.OutputFile)
                ? templatePath   // single-file / in-place mode
                : Path.Combine(repoRoot, profile.OutputFile.Replace('/', Path.DirectorySeparatorChar));
        }

        // Read current version from the output file (has rendered version), not the template
        int major = 0, minor = 0, patch = 0;
        if (outputPath != null && File.Exists(outputPath))
        {
            var content = File.ReadAllText(outputPath, Encoding.UTF8);
            (major, minor, patch) = ParseVersion(content);
        }

        return new RepoVersionInfo
        {
            RepoRoot = repoRoot,
            ProjectNames = [.. projectNames],
            TemplatePath = templatePath,
            VersionFilePath = outputPath,
            Major = major,
            Minor = minor,
            Patch = patch,
            IsGitRepo = isGitRepo
        };
    }

    /// <summary>
    /// Render the template with the current version numbers and write the result to the output file.
    /// Creates the output file (and any missing directories) if it does not exist.
    /// </summary>
    public static void SaveVersion(RepoVersionInfo info)
    {
        if (info.TemplatePath == null)
            throw new InvalidOperationException("No version template file found for this repository.");
        if (!File.Exists(info.TemplatePath))
            throw new FileNotFoundException($"Template file not found: {info.TemplatePath}");

        // Render template → output
        var templateContent = File.ReadAllText(info.TemplatePath, Encoding.UTF8);
        var rendered = ApplyVersion(templateContent, info.Major, info.Minor, info.Patch);

        var outputPath = info.VersionFilePath ?? info.TemplatePath;
        EnsureDirectory(outputPath);
        File.WriteAllText(outputPath, rendered, new UTF8Encoding(false));

        // 写后校验：模板里没有版本标记时 ApplyVersion 会抛异常，这里再挡住「写成功但内容不符」
        var written = File.ReadAllText(outputPath, Encoding.UTF8);
        if (!string.Equals(written, rendered, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Version file was written but its content does not match the rendered template: {outputPath}");
    }

    private static void EnsureDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }
}
