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

    /// <summary>Full path to CI/version.h.j2, or null if the file was not found.</summary>
    public string? VersionFilePath { get; init; }

    public bool HasVersionFile => VersionFilePath != null;

    /// <summary>Per-repo template configuration loaded from .repoforge-template.json.</summary>
    public TemplateProfile Profile { get; init; } = new();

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

    public string TagName => $"v{Major}.{Minor}.{Patch}";

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
