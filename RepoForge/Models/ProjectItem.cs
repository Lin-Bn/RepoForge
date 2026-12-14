using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Data;

namespace RepoForge.Models;

public class ProjectItem : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _filePath = string.Empty;
    private bool _isSelected = true;
    private BuildStatus _buildStatus = BuildStatus.Idle;
    private string _selectedConfiguration = "Debug|Any CPU";
    private GitStatus _gitStatus = GitStatus.Idle;
    private bool _doBuild = true;
    private bool _doRebuild = false;

    public ProjectItem()
    {
        Scripts.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ScriptSummary));
    }

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }
    }

    public string FilePath
    {
        get => _filePath;
        set
        {
            _filePath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(GitOnly));
            OnPropertyChanged(nameof(DoBuild));
            OnPropertyChanged(nameof(BuildPlanSummary));
        }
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

    public bool DoBuild
    {
        get => _doBuild;
        set
        {
            if (_doBuild == value) return;
            _doBuild = value;
            OnPropertyChanged();
            if (value) { _doRebuild = false; OnPropertyChanged(nameof(DoRebuild)); }
            OnPropertyChanged(nameof(IsSkipped));
            OnPropertyChanged(nameof(BuildPlanSummary));
        }
    }

    public bool DoRebuild
    {
        get => _doRebuild;
        set
        {
            if (_doRebuild == value) return;
            _doRebuild = value;
            OnPropertyChanged();
            if (value) { _doBuild = false; OnPropertyChanged(nameof(DoBuild)); }
            OnPropertyChanged(nameof(IsSkipped));
            OnPropertyChanged(nameof(BuildPlanSummary));
        }
    }

    /// <summary>既不构建也不重建，显式表示「跳过」；用于三态单选。</summary>
    public bool IsSkipped
    {
        get => !_doBuild && !_doRebuild;
        set
        {
            if (!value) return;
            if (_doBuild) { _doBuild = false; OnPropertyChanged(nameof(DoBuild)); }
            if (_doRebuild) { _doRebuild = false; OnPropertyChanged(nameof(DoRebuild)); }
            OnPropertyChanged();
            OnPropertyChanged(nameof(BuildPlanSummary));
        }
    }

    /// <summary>紧凑行里显示的一句话构建计划（扫描用，不替代明细勾选）。</summary>
    public string BuildPlanSummary => GitOnly ? "仅 Git" : DoRebuild ? "重建" : DoBuild ? "增量" : "跳过";

    public string ScriptSummary => Scripts.Count == 0 ? string.Empty : $"脚本 {Scripts.Count}";

    public ObservableCollection<string> AvailableConfigurations { get; } = ["Debug|Any CPU", "Release|Any CPU"];
    public ObservableCollection<string> DependencyNames { get; } = [];
    public ObservableCollection<ScriptEntry> Scripts { get; } = [];

    // ── Per-operation output collections ─────────────────────────────────────
    private readonly object _buildOutputLock = new();
    private readonly object _scriptOutputLock = new();
    private readonly object _gitOutputLock = new();

    public ObservableCollection<OutputLine> BuildOutputLines { get; } = [];
    public ObservableCollection<OutputLine> ScriptOutputLines { get; } = [];
    public ObservableCollection<OutputLine> GitOutputLines { get; } = [];

    /// <summary>
    /// Enables cross-thread access for the per-operation output collections.
    /// Must be called from the UI thread (or a thread with a <c>SynchronizationContext</c>)
    /// before any background work writes to these collections.
    /// </summary>
    public void InitCollectionSync()
    {
        BindingOperations.EnableCollectionSynchronization(BuildOutputLines, _buildOutputLock);
        BindingOperations.EnableCollectionSynchronization(ScriptOutputLines, _scriptOutputLock);
        BindingOperations.EnableCollectionSynchronization(GitOutputLines, _gitOutputLock);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum BuildStatus { Idle, Pending, Building, Success, Failed, Skipped }

public enum GitStatus { Idle, Pulling, Success, Failed, NotARepo }
