using System.IO;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RepoForge.Models;

public class RepoVersionInfo : INotifyPropertyChanged
{
    private int _major;
    private int _minor;
    private int _patch;

    public string RepoRoot { get; init; } = string.Empty;

    public string RepoName => Path.GetFileName(
        RepoRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    public List<string> ProjectNames { get; init; } = [];

    public string ProjectNamesDisplay => string.Join(", ", ProjectNames);

    /// <summary>
    /// Full path to the source template file (kept clean; contains version placeholder).
    /// Null if no template was found.
    /// </summary>
    public string? TemplatePath { get; init; }

    /// <summary>
    /// Full path to the rendered output file (what gets committed).
    /// When no separate output is configured this equals <see cref="TemplatePath"/>.
    /// May point to a file that does not exist yet (will be created on first save).
    /// </summary>
    public string? VersionFilePath { get; init; }

    /// <summary>True when a template file exists so a version can be saved.</summary>
    public bool HasVersionFile => TemplatePath != null;

    /// <summary>True when the root directory is a git repository.</summary>
    public bool IsGitRepo { get; init; }

    public int Major
    {
        get => _major;
        set { if (_major == value) return; _major = value; OnPropertyChanged(); OnPropertyChanged(nameof(TagName)); }
    }

    public int Minor
    {
        get => _minor;
        set { if (_minor == value) return; _minor = value; OnPropertyChanged(); OnPropertyChanged(nameof(TagName)); }
    }

    public int Patch
    {
        get => _patch;
        set { if (_patch == value) return; _patch = value; OnPropertyChanged(); OnPropertyChanged(nameof(TagName)); }
    }

    public string TagName => $"V{Major}.{Minor}.{Patch}";

    /// <summary>
    /// 复制一份运行时版本信息。节点创建/执行时不要修改共享实例
    /// （版本页与其它节点可能同时持有同一对象）。
    /// </summary>
    public RepoVersionInfo Clone() => new()
    {
        RepoRoot = RepoRoot,
        ProjectNames = [.. ProjectNames],
        TemplatePath = TemplatePath,
        VersionFilePath = VersionFilePath,
        IsGitRepo = IsGitRepo,
        Major = Major,
        Minor = Minor,
        Patch = Patch
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
