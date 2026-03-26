using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.Views;

namespace RepoForge.ViewModels;

public class MainViewModel : ViewModelBase
{
    private readonly ProjectConfigService _configService = new();
    private readonly BuildService _buildService = new();
    private readonly GitService _gitService = new();
    private readonly object _outputLinesLock = new();
    private ProjectItem? _selectedProject;
    private bool _isBuilding;
    private bool _isGitRunning;
    private CancellationTokenSource? _cts;
    private string _globalConfiguration = "Debug";
    private VersionManagerViewModel? _versionVM;
    private HashSet<string>? _lastLoadedProjectNames;
    private bool _isVersionTabActive;

    public ObservableCollection<ProjectItem> Projects { get; } = [];
    public ObservableCollection<OutputLine> OutputLines { get; } = [];
    public ObservableCollection<string> GlobalConfigurations { get; } = ["Debug", "Release"];

    public string GlobalConfiguration
    {
        get => _globalConfiguration;
        set { if (SetField(ref _globalConfiguration, value)) ApplyGlobalConfig(); }
    }

    public ProjectItem? SelectedProject
    {
        get => _selectedProject;
        set { _selectedProject = value; OnPropertyChanged(); SyncVersionSelectedRepo(); }
    }

    public bool IsBuilding
    {
        get => _isBuilding;
        set => SetField(ref _isBuilding, value);
    }

    public bool IsGitRunning
    {
        get => _isGitRunning;
        set => SetField(ref _isGitRunning, value);
    }

    public VersionManagerViewModel? VersionVM
    {
        get => _versionVM;
        private set
        {
            if (_versionVM != null)
                foreach (var p in Projects)
                    p.PropertyChanged -= OnProjectIsSelectedChanged;
            _versionVM = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasVersionVM));
            if (_versionVM != null)
            {
                foreach (var p in Projects)
                    p.PropertyChanged += OnProjectIsSelectedChanged;
                SyncVersionRepoChecked();
                SyncVersionSelectedRepo();
            }
        }
    }

    public bool HasVersionVM => _versionVM != null;

    public bool IsVersionTabActive
    {
        get => _isVersionTabActive;
        set
        {
            if (SetField(ref _isVersionTabActive, value) && value)
                _ = LoadVersionDataAsync();
        }
    }

    public ICommand OpenProjectManagerCommand { get; }
    public ICommand RunScriptsCommand { get; }
    public ICommand BuildCommand { get; }
    public ICommand RebuildCommand { get; }
    public ICommand CancelBuildCommand { get; }
    public ICommand ClearOutputCommand { get; }
    public ICommand GitPullCommand { get; }
    public ICommand LoadVersionDataCommand { get; }

    /// <summary>
    /// Optional callback invoked before Build, Rebuild, or Run Scripts executes.
    /// Return <c>false</c> to abort.
    /// </summary>
    public Func<OperationConfirmArgs, bool>? ConfirmOperation { get; set; }

    public MainViewModel()
    {
        OpenProjectManagerCommand = new RelayCommand(OpenProjectManager, () => !IsBuilding && !IsGitRunning);
        RunScriptsCommand = new AsyncRelayCommand(RunScriptsWithDialogAsync, () => !IsBuilding && !IsGitRunning && Projects.Count > 0);
        BuildCommand    = new AsyncRelayCommand(() => BuildAsync(),                () => !IsBuilding && !IsGitRunning && Projects.Count > 0);
        RebuildCommand  = new AsyncRelayCommand(() => BuildAsync(rebuild: true),  () => !IsBuilding && !IsGitRunning && Projects.Count > 0);
        CancelBuildCommand = new RelayCommand(CancelBuild, () => IsBuilding || IsGitRunning);
        ClearOutputCommand = new RelayCommand(() => { lock (_outputLinesLock) OutputLines.Clear(); }, () => OutputLines.Count > 0);
        GitPullCommand         = new AsyncRelayCommand(GitPullAsync,
                () => !IsBuilding && !IsGitRunning && Projects.Count > 0);
        LoadVersionDataCommand = new AsyncRelayCommand(LoadVersionDataAsync,
                () => !IsBuilding && !IsGitRunning && Projects.Count > 0);

        BindingOperations.EnableCollectionSynchronization(OutputLines, _outputLinesLock);
        LoadProjects();
    }

    private void OpenProjectManager()
    {
        var vm = new ProjectManagerViewModel(Projects);
        var win = new ProjectManagerWindow
        {
            DataContext = vm,
            Owner = Application.Current.MainWindow
        };
        if (win.ShowDialog() != true) return;

        vm.SaveProfiles();
        var items = vm.ToProjectItems();
        Projects.Clear();
        foreach (var item in items)
        {
            WireScriptAutoSave(item);
            WireVersionLoad(item);
            Projects.Add(item);
        }
        SelectedProject = Projects.FirstOrDefault();
        RefreshGlobalConfigurations();
        SaveProjects();
    }

    private async Task RunScriptsWithDialogAsync()
    {
        var projectsWithScripts = Projects
            .Select(p => (Project: p, Scripts: p.Scripts
                .Where(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath))
                .ToList()))
            .Where(x => x.Scripts.Count > 0)
            .ToList();

        if (projectsWithScripts.Count == 0)
        {
            AppendOutput("No scripts are checked for running. Check scripts in the project list or use Scripts to configure them.");
            return;
        }

        if (ConfirmOperation != null)
        {
            var rows = projectsWithScripts
                .SelectMany(x => x.Scripts.Select(s => new OperationConfirmRow(x.Project.Name, s.Name)))
                .ToArray();
            if (!ConfirmOperation(new OperationConfirmArgs(
                    "Confirm Run Scripts",
                    $"{rows.Length} script(s) across {projectsWithScripts.Count} project(s) will be run:",
                    "Project", "Script", rows)))
                return;
        }

        IsBuilding = true;
        lock (_outputLinesLock) OutputLines.Clear();
        _cts = new CancellationTokenSource();
        try
        {
            foreach (var (project, scripts) in projectsWithScripts)
            {
                if (_cts.Token.IsCancellationRequested) break;
                await RunScriptsAsync(scripts, project);
            }
        }
        finally
        {
            IsBuilding = false;
        }
    }

    private async Task RunScriptsAsync(IEnumerable<ScriptEntry> scripts, ProjectItem project)
    {
        var workingDir = project.GitOnly
            ? project.FilePath
            : Path.GetDirectoryName(project.FilePath) ?? string.Empty;
        AppendOutput($"Running scripts for: {project.Name}");
        AppendOutput(new string('─', 60));
        foreach (var script in scripts)
        {
            if (_cts!.Token.IsCancellationRequested) break;
            AppendOutput($"📜  Running '{script.Name}'...");
            bool ok = await ScriptService.RunScriptAsync(script, project.SelectedConfiguration, workingDir, AppendOutput, _cts.Token);
            AppendOutput(ok
                ? $"✔  '{script.Name}' — succeeded."
                : $"✘  '{script.Name}' — FAILED.");
            AppendOutput(string.Empty);
            if (!ok) break;
        }
        AppendOutput(new string('─', 60));
    }

    private async Task LoadVersionDataAsync()
    {
        var selected = Projects.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0) return;

        var selectedNames = selected.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (VersionVM != null && selectedNames.SetEquals(_lastLoadedProjectNames ?? []))
            return;

        _lastLoadedProjectNames = selectedNames;

        var repos = await Task.Run(() =>
        {
            var result = new List<RepoVersionInfo>();
            var resolved = selected
                .Select(p => (Project: p, Root: GitService.FindGitRoot(p.FilePath)))
                .ToList();

            // Git projects — group by their shared repo root
            result.AddRange(
                resolved
                    .Where(x => x.Root != null)
                    .GroupBy(x => x.Root!, StringComparer.OrdinalIgnoreCase)
                    .Select(g => VersionService.LoadRepoVersion(
                        g.Key, g.Select(x => x.Project.Name), isGitRepo: true)));

            // Non-git projects — group siblings that share the same directory
            result.AddRange(
                resolved
                    .Where(x => x.Root == null)
                    .Select(x =>
                    {
                        var dir = Directory.Exists(x.Project.FilePath)
                            ? x.Project.FilePath
                            : Path.GetDirectoryName(x.Project.FilePath) ?? x.Project.FilePath;
                        return (Project: x.Project, Dir: dir);
                    })
                    .GroupBy(x => x.Dir, StringComparer.OrdinalIgnoreCase)
                    .Select(g => VersionService.LoadRepoVersion(
                        g.Key, g.Select(x => x.Project.Name), isGitRepo: false)));

            return result;
        });

        VersionVM = new VersionManagerViewModel(repos);
    }

    private async Task BuildAsync(bool rebuild = false)
    {
        var allSelected = Projects.Where(p => p.IsSelected).ToList();
        var toBuild = allSelected.Where(p => !p.GitOnly && p.DoBuild).ToList();
        var scriptsOnly = allSelected
            .Where(p => !p.GitOnly && !p.DoBuild &&
                        p.Scripts.Any(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath)))
            .ToList();

        if (toBuild.Count == 0 && scriptsOnly.Count == 0)
        {
            AppendOutput("No projects selected for build or scripts.");
            return;
        }

        List<ProjectItem> ordered;
        try
        {
            var projectMap = Projects.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            ordered = TopologicalSorter.Sort(toBuild, p =>
                p.DependencyNames
                    .Where(d => projectMap.ContainsKey(d))
                    .Select(d => projectMap[d])
                    .Where(toBuild.Contains));
        }
        catch (InvalidOperationException ex)
        {
            AppendOutput($"[ERROR] {ex.Message}");
            return;
        }

        if (ConfirmOperation != null)
        {
            var buildRows = ordered.Select(p =>
            {
                var scripts = p.Scripts
                    .Where(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath))
                    .Select(s => s.Name).ToList();
                return new OperationConfirmRow(
                    p.Name, p.SelectedConfiguration,
                    scripts.Count > 0 ? string.Join(", ", scripts) : "—");
            });
            var scriptRows = scriptsOnly.Select(p =>
            {
                var scripts = p.Scripts
                    .Where(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath))
                    .Select(s => s.Name).ToList();
                return new OperationConfirmRow(p.Name, "Scripts Only", string.Join(", ", scripts));
            });
            var allRows = buildRows.Concat(scriptRows).ToArray();
            var desc = ordered.Count > 0
                ? $"{ordered.Count} project(s) will be {(rebuild ? "rebuilt" : "built")}" +
                  (scriptsOnly.Count > 0 ? $", {scriptsOnly.Count} will run scripts only:" : " in the following order:")
                : $"{scriptsOnly.Count} project(s) will run scripts only:";
            if (!ConfirmOperation(new OperationConfirmArgs(
                    rebuild ? "Confirm Rebuild" : "Confirm Build",
                    desc, "Project", "Configuration", allRows, "Post-build Scripts")))
                return;
        }

        IsBuilding = true;
        lock (_outputLinesLock) OutputLines.Clear();
        _cts = new CancellationTokenSource();

        try
        {
            foreach (var p in Projects) p.BuildStatus = BuildStatus.Idle;
            foreach (var p in Projects.Where(p => p.IsSelected && p.GitOnly))
                p.BuildStatus = BuildStatus.Skipped;

            if (ordered.Count > 0)
            {
                AppendOutput($"{(rebuild ? "Rebuild" : "Build")} order: {string.Join(" → ", ordered.Select(p => p.Name))}");
                if (scriptsOnly.Count > 0)
                    AppendOutput($"Scripts only: {string.Join(", ", scriptsOnly.Select(p => p.Name))}");
                AppendOutput(new string('─', 60));
                await _buildService.BuildAsync(ordered, AppendOutput, _cts.Token, rebuild);
            }

            if (scriptsOnly.Count > 0 && !_cts.Token.IsCancellationRequested)
            {
                if (ordered.Count > 0) AppendOutput(string.Empty);
                AppendOutput("Running scripts for script-only projects:");
                AppendOutput(new string('─', 60));
                foreach (var p in scriptsOnly)
                {
                    if (_cts.Token.IsCancellationRequested)
                    {
                        p.BuildStatus = BuildStatus.Skipped;
                        continue;
                    }
                    p.BuildStatus = BuildStatus.Building;
                    var scripts = p.Scripts
                        .Where(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath))
                        .ToList();
                    await RunScriptsAsync(scripts, p);
                    p.BuildStatus = _cts.Token.IsCancellationRequested
                        ? BuildStatus.Skipped
                        : BuildStatus.Success;
                }
            }

            AppendOutput(new string('─', 60));
            int succeeded = ordered.Count(p => p.BuildStatus == BuildStatus.Success)
                          + scriptsOnly.Count(p => p.BuildStatus == BuildStatus.Success);
            int failed    = ordered.Count(p => p.BuildStatus == BuildStatus.Failed)
                          + scriptsOnly.Count(p => p.BuildStatus == BuildStatus.Failed);
            var label = rebuild ? "Rebuild" : (ordered.Count > 0 ? "Build" : "Script run");
            AppendOutput($"{label} complete — {succeeded} succeeded, {failed} failed.");
        }
        finally
        {
            IsBuilding = false;
        }
    }

    private void CancelBuild() => _cts?.Cancel();

    private async Task GitPullAsync()
    {
        var selected = Projects.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
        {
            AppendOutput("No projects selected for git pull.");
            return;
        }

        IsGitRunning = true;
        lock (_outputLinesLock) OutputLines.Clear();
        _cts = new CancellationTokenSource();

        try
        {
            foreach (var p in Projects) p.GitStatus = GitStatus.Idle;

            await _gitService.PullAsync(selected, AppendOutput, _cts.Token);

            AppendOutput(new string('─', 60));
            int succeeded = selected.Count(p => p.GitStatus == GitStatus.Success);
            int failed    = selected.Count(p => p.GitStatus == GitStatus.Failed);
            int skipped   = selected.Count(p => p.GitStatus == GitStatus.NotARepo);
            AppendOutput($"Git pull complete — {succeeded} succeeded, {failed} failed, {skipped} skipped (no repo).");
        }
        finally
        {
            IsGitRunning = false;
        }
    }

    private void AppendOutput(string line)
    {
        lock (_outputLinesLock)
            OutputLines.Add(OutputLine.From(line));
    }

    private void LoadProjects()
    {
        var config = _configService.Load();
        foreach (var entry in config.Projects)
        {
            var item = new ProjectItem
            {
                Name = entry.Name,
                FilePath = entry.FilePath,
                IsSelected = entry.IsSelected,
                DoBuild = entry.DoBuild
            };
            foreach (var dep in entry.DependencyNames)
                item.DependencyNames.Add(dep);
            if (!item.GitOnly)
                PopulateConfigurations(item, entry.SelectedConfiguration);
            foreach (var s in entry.Scripts)
                item.Scripts.Add(s);
            WireScriptAutoSave(item);
            WireVersionLoad(item);
            Projects.Add(item);
        }
        RefreshGlobalConfigurations();
    }

    private void ApplyGlobalConfig()
    {
        foreach (var project in Projects.Where(p => !p.GitOnly))
        {
            var match = project.AvailableConfigurations
                .FirstOrDefault(c => c.Split('|')[0].Trim()
                    .Equals(_globalConfiguration, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                project.SelectedConfiguration = match;
        }
        SaveProjects();
    }

    private void RefreshGlobalConfigurations()
    {
        var names = Projects
            .Where(p => !p.GitOnly)
            .SelectMany(p => p.AvailableConfigurations)
            .Select(c => c.Split('|')[0].Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c)
            .ToList();

        var list = names.Count > 0 ? names : ["Debug", "Release"];
        GlobalConfigurations.Clear();
        foreach (var n in list)
            GlobalConfigurations.Add(n);

        if (!GlobalConfigurations.Contains(_globalConfiguration, StringComparer.OrdinalIgnoreCase))
            GlobalConfiguration = GlobalConfigurations.FirstOrDefault() ?? "Debug";
    }

    private static void PopulateConfigurations(ProjectItem item, string? savedSelection = null)
    {
        var configs = ConfigurationReader.Read(item.FilePath);
        item.AvailableConfigurations.Clear();
        foreach (var c in configs)
            item.AvailableConfigurations.Add(c);
        item.SelectedConfiguration = savedSelection != null && configs.Contains(savedSelection)
            ? savedSelection
            : configs[0];
    }

    private void SaveProjects()
    {
        var config = new ProjectConfig
        {
            Projects = [.. Projects.Select(p => new ProjectEntry
            {
                Name = p.Name,
                FilePath = p.FilePath,
                IsSelected = p.IsSelected,
                DoBuild = p.DoBuild,
                SelectedConfiguration = p.SelectedConfiguration,
                DependencyNames = [.. p.DependencyNames],
                Scripts = [.. p.Scripts]
            })]
        };
        _configService.Save(config);
    }

    private void WireScriptAutoSave(ProjectItem project)
    {
        project.Scripts.CollectionChanged += (_, e) =>
        {
            if (e.OldItems != null)
                foreach (ScriptEntry s in e.OldItems)
                    s.PropertyChanged -= OnScriptPropertyChanged;
            if (e.NewItems != null)
                foreach (ScriptEntry s in e.NewItems)
                    s.PropertyChanged += OnScriptPropertyChanged;
        };
        foreach (var s in project.Scripts)
            s.PropertyChanged += OnScriptPropertyChanged;
    }

    private void OnProjectIsSelectedChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectItem.IsSelected))
            SyncVersionRepoChecked();
    }

    private void SyncVersionRepoChecked()
    {
        if (VersionVM == null) return;
        foreach (var row in VersionVM.Repos)
            row.IsChecked = row.Info.ProjectNames.Any(n =>
                Projects.Any(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase) && p.IsSelected));
    }

    private void SyncVersionSelectedRepo()
    {
        if (VersionVM == null || SelectedProject == null) return;
        VersionVM.SelectedRepo = VersionVM.Repos
            .FirstOrDefault(r => r.Info.ProjectNames.Any(n =>
                string.Equals(n, SelectedProject.Name, StringComparison.OrdinalIgnoreCase)));
    }

    private void OnScriptPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScriptEntry.RunAfterBuild))
            SaveProjects();
    }

    private void WireVersionLoad(ProjectItem project)
    {
        project.PropertyChanged += OnProjectIsSelectedForLoad;
        project.PropertyChanged += OnProjectPropertyChanged;
    }

    private void OnProjectPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectItem.DoBuild))
            SaveProjects();
    }

    private void OnProjectIsSelectedForLoad(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectItem.IsSelected) && IsVersionTabActive)
            _ = LoadVersionDataAsync();
    }
}