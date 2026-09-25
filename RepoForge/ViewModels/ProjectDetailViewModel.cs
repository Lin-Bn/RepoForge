using System.Collections.ObjectModel;
using System.Windows.Input;
using RepoForge.Models;

namespace RepoForge.ViewModels;

/// <summary>
/// Per-project detail ViewModel.
/// Wraps a <see cref="ProjectItem"/> and exposes its three per-operation output
/// collections plus convenience commands for clearing each log.
/// </summary>
public class ProjectDetailViewModel : ViewModelBase
{
    private int _activeTab;

    public ProjectItem Project { get; }

    // ── Forwarded properties ────────────────────────────────────────────────
    public string Name => Project.Name;
    public BuildStatus BuildStatus => Project.BuildStatus;
    public GitStatus GitStatus => Project.GitStatus;

    // ── Per-operation output (proxied from ProjectItem) ─────────────────────
    public ObservableCollection<OutputLine> BuildOutput => Project.BuildOutputLines;
    public ObservableCollection<OutputLine> ScriptOutput => Project.ScriptOutputLines;
    public ObservableCollection<OutputLine> GitOutput => Project.GitOutputLines;

    // ── Dependencies ──────────────────────────────────────────────────────────
    /// <summary>Names of projects this project depends on (configured in Project Manager).</summary>
    public IReadOnlyList<string> Dependencies => Project.DependencyNames;

    // ── Active tab ────────────────────────────────────────────────────────────
    /// <summary>Index of the currently selected tab: 0 = Build, 1 = Script, 2 = Git.</summary>
    public int ActiveTab
    {
        get => _activeTab;
        set => SetField(ref _activeTab, value);
    }

    // ── Clear commands ──────────────────────────────────────────────────
    public ICommand ClearBuildOutputCommand { get; }
    public ICommand ClearScriptOutputCommand { get; }
    public ICommand ClearGitOutputCommand { get; }

    public ProjectDetailViewModel(ProjectItem project)
    {
        Project = project;

        project.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ProjectItem.BuildStatus):
                    OnPropertyChanged(nameof(BuildStatus));
                    break;
                case nameof(ProjectItem.GitStatus):
                    OnPropertyChanged(nameof(GitStatus));
                    break;
                case nameof(ProjectItem.Name):
                    OnPropertyChanged(nameof(Name));
                    break;
            }
        };

        ClearBuildOutputCommand = new RelayCommand(
            () => Project.BuildOutputLines.Clear(),
            () => Project.BuildOutputLines.Count > 0);
        ClearScriptOutputCommand = new RelayCommand(
            () => Project.ScriptOutputLines.Clear(),
            () => Project.ScriptOutputLines.Count > 0);
        ClearGitOutputCommand = new RelayCommand(
            () => Project.GitOutputLines.Clear(),
            () => Project.GitOutputLines.Count > 0);
    }
}
