using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace RepoForge.Models;

public class ProjectItem : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _filePath = string.Empty;
    private bool _isSelected = true;
    private BuildStatus _buildStatus = BuildStatus.Idle;
    private string _selectedConfiguration = "Debug|Any CPU";
    private GitStatus _gitStatus = GitStatus.Idle;
    private bool _isScriptsExpanded;
    private bool _doBuild = true;

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }
    }

    public string FilePath
    {
        get => _filePath;
        set { _filePath = value; OnPropertyChanged(); OnPropertyChanged(nameof(GitOnly)); OnPropertyChanged(nameof(DoBuild)); }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); }
    }

    /// <summary>Automatically true when <see cref="FilePath"/> is a directory (no project file to build).</summary>
    public bool GitOnly => !File.Exists(_filePath);

    public BuildStatus BuildStatus
    {
        get => _buildStatus;
        set { _buildStatus = value; OnPropertyChanged(); }
    }

    public string SelectedConfiguration
    {
        get => _selectedConfiguration;
        set { _selectedConfiguration = value; OnPropertyChanged(); }
    }

    public GitStatus GitStatus
    {
        get => _gitStatus;
        set { _gitStatus = value; OnPropertyChanged(); }
    }

    public bool IsScriptsExpanded
    {
        get => _isScriptsExpanded;
        set { if (_isScriptsExpanded == value) return; _isScriptsExpanded = value; OnPropertyChanged(); }
    }

    public bool DoBuild
    {
        get => _doBuild;
        set { _doBuild = value; OnPropertyChanged(); }
    }

    public ObservableCollection<string> AvailableConfigurations { get; } = ["Debug|Any CPU", "Release|Any CPU"];
    public ObservableCollection<string> DependencyNames { get; } = [];
    public ObservableCollection<ScriptEntry> Scripts { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum BuildStatus { Idle, Pending, Building, Success, Failed, Skipped }

public enum GitStatus { Idle, Pulling, Success, Failed, NotARepo }
