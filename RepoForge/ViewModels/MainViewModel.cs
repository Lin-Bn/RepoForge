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
    private readonly object _summaryEntriesLock = new();
    private RunSummary? _currentRun;
    private PhaseSummary? _currentPhase;
    private readonly Dictionary<string, TaskSummary> _activeTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string ProjectName, string StepName), StepSummary> _activeSteps = [];
    private int _runCounter;
    private ProjectItem? _selectedProject;
    private bool _isBuilding;
    private bool _isGitRunning;
    private CancellationTokenSource? _cts;
    private string _globalConfiguration = "Debug";
    private VersionManagerViewModel? _versionVM;
    private HashSet<string>? _lastLoadedProjectNames;
    private bool _isVersionTabActive;
    private readonly Dictionary<string, ProjectDetailViewModel> _projectDetails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Window> _openDetailWindows = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<ProjectItem> Projects { get; } = [];
    public ObservableCollection<OutputLine> OutputLines { get; } = [];
    public ObservableCollection<RunSummary> SummaryEntries { get; } = [];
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
        set { if (SetField(ref _isBuilding, value)) OnPropertyChanged(nameof(IsOperationRunning)); }
    }

    public bool IsGitRunning
    {
        get => _isGitRunning;
        set { if (SetField(ref _isGitRunning, value)) OnPropertyChanged(nameof(IsOperationRunning)); }
    }

    public bool IsOperationRunning => IsBuilding || IsGitRunning;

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
    public ICommand BuildCommand { get; }
    public ICommand RebuildCommand { get; }
    public ICommand CancelBuildCommand { get; }
    public ICommand ClearOutputCommand { get; }
    public ICommand GitPullCommand { get; }
    public ICommand ClearSummaryCommand { get; }
    public ICommand LoadVersionDataCommand { get; }
    public ICommand OpenProjectDetailCommand { get; }

    /// <summary>
    /// Optional callback invoked before Build, Rebuild, or Run Scripts executes.
    /// Return <c>false</c> to abort.
    /// </summary>
    public Func<OperationConfirmArgs, bool>? ConfirmOperation { get; set; }

    public MainViewModel()
    {
        OpenProjectManagerCommand = new RelayCommand(OpenProjectManager, () => !IsBuilding && !IsGitRunning);
        BuildCommand    = new AsyncRelayCommand(() => BuildAsync(),                () => !IsBuilding && !IsGitRunning && Projects.Count > 0);
        RebuildCommand  = new AsyncRelayCommand(() => BuildAsync(rebuild: true),  () => !IsBuilding && !IsGitRunning && Projects.Count > 0);
        CancelBuildCommand = new RelayCommand(CancelBuild, () => IsBuilding || IsGitRunning);
        ClearOutputCommand = new RelayCommand(() => { lock (_outputLinesLock) OutputLines.Clear(); }, () => OutputLines.Count > 0);
        ClearSummaryCommand = new RelayCommand(ClearSummaries, () => SummaryEntries.Count > 0);
        GitPullCommand         = new AsyncRelayCommand(GitPullAsync,
                () => !IsBuilding && !IsGitRunning && Projects.Count > 0);
        LoadVersionDataCommand = new AsyncRelayCommand(LoadVersionDataAsync,
                () => !IsBuilding && !IsGitRunning && Projects.Count > 0);
        OpenProjectDetailCommand = new RelayCommand(OpenProjectDetail, () => SelectedProject != null);

        BindingOperations.EnableCollectionSynchronization(OutputLines, _outputLinesLock);
        BindingOperations.EnableCollectionSynchronization(SummaryEntries, _summaryEntriesLock);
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
        foreach (var dw in _openDetailWindows.Values.ToList()) dw.Close();
        _openDetailWindows.Clear();
        Projects.Clear();
        _projectDetails.Clear();
        foreach (var item in items)
        {
            item.InitCollectionSync();
            WireScriptAutoSave(item);
            WireVersionLoad(item);
            var detailVM = new ProjectDetailViewModel(item);
            _projectDetails[item.Name] = detailVM;
            Projects.Add(item);
        }
        SelectedProject = Projects.FirstOrDefault();
        RefreshGlobalConfigurations();
        SaveProjects();
    }

    private async Task<bool> RunScriptsAsync(IEnumerable<ScriptEntry> scripts, ProjectItem project, TaskSummary? task = null)
    {
        var workingDir = project.GitOnly
            ? project.FilePath
            : Path.GetDirectoryName(project.FilePath) ?? string.Empty;
        void output(string line) { AppendOutput(line); AppendProjectScriptOutput(line, project); }
        output($"Running scripts for: {project.Name}");
        output(new string('─', 60));
        bool allOk = true;
        foreach (var script in scripts)
        {
            if (_cts!.Token.IsCancellationRequested) { allOk = false; break; }
            output($"📜  Running '{script.Name}'...");
            StepSummary? step = task != null ? BeginStep($"Script: {script.Name}", task) : null;
            bool ok = await ScriptService.RunScriptAsync(script, project.SelectedConfiguration, workingDir, AppendOutput, _cts.Token,
                onDetailOutput: line => AppendProjectScriptOutput(line, project));
            if (step != null)
            {
                if (_cts.Token.IsCancellationRequested) step.Cancel();
                else step.Complete(ok);
            }
            output(ok
                ? $"✔  '{script.Name}' — succeeded."
                : $"✘  '{script.Name}' — FAILED.");
            output(string.Empty);
            if (!ok) { allOk = false; break; }
        }
        output(new string('─', 60));
        return allOk;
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
        ClearSummaries();
        foreach (var p in ordered)
        {
            p.BuildOutputLines.Clear();
            p.ScriptOutputLines.Clear();
        }
        foreach (var p in scriptsOnly)
            p.ScriptOutputLines.Clear();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _ = RunElapsedTimerAsync(_cts.Token);
        var run = BeginRun(rebuild ? "Rebuild" : (ordered.Count > 0 ? "Build" : "Script Run"));

        try
        {
            foreach (var p in Projects) p.BuildStatus = BuildStatus.Idle;
            foreach (var p in Projects.Where(p => p.IsSelected && p.GitOnly))
                p.BuildStatus = BuildStatus.Skipped;

            if (ordered.Count > 0)
            {
                var buildPhase = BeginPhase(rebuild ? "Rebuild" : "Build");
                AppendOutput($"{(rebuild ? "Rebuild" : "Build")} order: {string.Join(" → ", ordered.Select(p => p.Name))}");
                if (scriptsOnly.Count > 0)
                    AppendOutput($"Scripts only: {string.Join(", ", scriptsOnly.Select(p => p.Name))}");
                AppendOutput(new string('─', 60));
                await _buildService.BuildAsync(ordered, AppendOutput, _cts.Token, rebuild, AppendProjectBuildOutput,
                    onProjectStatus: HandleTaskStatus(OperationType.Build, buildPhase),
                    onProjectScriptOutput: AppendProjectScriptOutput,
                    onStepStatus: HandleStepStatus(buildPhase));

                // Mark projects not reached (build broke on earlier failure)
                foreach (var p in ordered.Where(p => p.BuildStatus == BuildStatus.Idle))
                {
                    p.BuildStatus = BuildStatus.Skipped;
                    if (!_activeTasks.ContainsKey(p.Name))
                        BeginTask(p.Name, OperationType.Build, buildPhase).Skip("Previous project failed");
                }
                buildPhase.CompleteFromTasks();
            }

            if (scriptsOnly.Count > 0 && !_cts.Token.IsCancellationRequested)
            {
                if (ordered.Count > 0) AppendOutput(string.Empty);
                AppendOutput("Running scripts for script-only projects:");
                AppendOutput(new string('─', 60));
                var scriptsPhase = BeginPhase("Scripts");
                foreach (var p in scriptsOnly)
                {
                    if (_cts.Token.IsCancellationRequested)
                    {
                        p.BuildStatus = BuildStatus.Skipped;
                        BeginTask(p.Name, OperationType.Script, scriptsPhase).Skip();
                        continue;
                    }
                    p.BuildStatus = BuildStatus.Building;
                    var task = BeginTask(p.Name, OperationType.Script, scriptsPhase);
                    var scripts = p.Scripts
                        .Where(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath))
                        .ToList();
                    bool ok = await RunScriptsAsync(scripts, p, task);
                    p.BuildStatus = _cts.Token.IsCancellationRequested
                        ? BuildStatus.Skipped
                        : (ok ? BuildStatus.Success : BuildStatus.Failed);
                    if (_cts.Token.IsCancellationRequested) task.Cancel();
                    else task.Complete(ok);
                }
                // Mark any script-only projects that were never reached
                foreach (var p in scriptsOnly.Where(p => p.BuildStatus == BuildStatus.Idle))
                {
                    p.BuildStatus = BuildStatus.Skipped;
                    BeginTask(p.Name, OperationType.Script, scriptsPhase).Skip();
                }
                scriptsPhase.CompleteFromTasks();
            }

            AppendOutput(new string('─', 60));
            int succeeded = ordered.Count(p => p.BuildStatus == BuildStatus.Success)
                          + scriptsOnly.Count(p => p.BuildStatus == BuildStatus.Success);
            int failed    = ordered.Count(p => p.BuildStatus == BuildStatus.Failed)
                          + scriptsOnly.Count(p => p.BuildStatus == BuildStatus.Failed);
            var label = rebuild ? "Rebuild" : (ordered.Count > 0 ? "Build" : "Script run");
            AppendOutput($"{label} complete — {succeeded} succeeded, {failed} failed.");
            run.CompleteFromPhases();
        }
        finally
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            if (run.Status == OperationStatus.Running) run.Cancel();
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
        ClearSummaries();
        foreach (var p in selected)
            p.GitOutputLines.Clear();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _ = RunElapsedTimerAsync(_cts.Token);
        var run = BeginRun("Git Pull");

        try
        {
            foreach (var p in Projects) p.GitStatus = GitStatus.Idle;
            var pullPhase = BeginPhase("Git Pull");

            await _gitService.PullAsync(selected, AppendOutput, _cts.Token,
                onProjectOutput: AppendProjectGitOutput,
                onProjectStatus: HandleTaskStatus(OperationType.GitPull, pullPhase),
                onStepStatus: HandleStepStatus(pullPhase));

            pullPhase.CompleteFromTasks();
            AppendOutput(new string('─', 60));
            int succeeded = selected.Count(p => p.GitStatus == GitStatus.Success);
            int failed    = selected.Count(p => p.GitStatus == GitStatus.Failed);
            int skipped   = selected.Count(p => p.GitStatus == GitStatus.NotARepo);
            AppendOutput($"Git pull complete — {succeeded} succeeded, {failed} failed, {skipped} skipped (no repo).");
            run.CompleteFromPhases();
        }
        finally
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            if (run.Status == OperationStatus.Running) run.Cancel();
            IsGitRunning = false;
        }
    }

    private void AppendOutput(string line)
    {
        lock (_outputLinesLock)
            OutputLines.Add(OutputLine.From(line));
    }

    // ── Per-project output dispatch ──────────────────────────────────────
    private void AppendProjectBuildOutput(string line, ProjectItem project)
        => project.BuildOutputLines.Add(OutputLine.From(line));

    private void AppendProjectScriptOutput(string line, ProjectItem project)
        => project.ScriptOutputLines.Add(OutputLine.From(line));

    private void AppendProjectGitOutput(string line, ProjectItem project)
        => project.GitOutputLines.Add(OutputLine.From(line));

    // ── Summary output system ────────────────────────────────────────────
    private RunSummary BeginRun(string label)
    {
        _activeTasks.Clear();
        _activeSteps.Clear();
        var run = new RunSummary(++_runCounter, label);
        BindingOperations.EnableCollectionSynchronization(run.Phases, _summaryEntriesLock);
        lock (_summaryEntriesLock)
            SummaryEntries.Add(run);
        _currentRun = run;
        return run;
    }

    private PhaseSummary BeginPhase(string phaseName)
    {
        var phase = new PhaseSummary(phaseName);
        BindingOperations.EnableCollectionSynchronization(phase.Tasks, _summaryEntriesLock);
        lock (_summaryEntriesLock)
            _currentRun!.Phases.Add(phase);
        _currentPhase = phase;
        return phase;
    }

    private TaskSummary BeginTask(string label, OperationType opType, PhaseSummary phase)
    {
        var task = new TaskSummary(label, opType);
        BindingOperations.EnableCollectionSynchronization(task.Steps, _summaryEntriesLock);
        lock (_summaryEntriesLock)
            phase.Tasks.Add(task);
        _activeTasks[label] = task;
        return task;
    }

    private StepSummary BeginStep(string stepName, TaskSummary task)
    {
        var step = new StepSummary(stepName);
        lock (_summaryEntriesLock)
            task.Steps.Add(step);
        _activeSteps[(task.TaskLabel, stepName)] = step;
        return step;
    }

    /// <summary>Returns a callback that creates/completes <see cref="TaskSummary"/> nodes for project-level status.</summary>
    private Action<ProjectItem, OperationStatus> HandleTaskStatus(OperationType opType, PhaseSummary phase)
    {
        return (project, status) =>
        {
            var name = project.Name;
            switch (status)
            {
                case OperationStatus.Running:
                    BeginTask(name, opType, phase);
                    break;
                case OperationStatus.Succeeded:
                    if (_activeTasks.TryGetValue(name, out var t1)) { t1.Complete(true); _activeTasks.Remove(name); }
                    break;
                case OperationStatus.Failed:
                    if (_activeTasks.TryGetValue(name, out var t2)) { t2.Complete(false); _activeTasks.Remove(name); }
                    break;
                case OperationStatus.Skipped:
                    BeginTask(name, opType, phase).Skip();
                    break;
                case OperationStatus.Cancelled:
                    if (_activeTasks.TryGetValue(name, out var t3)) { t3.Cancel(); _activeTasks.Remove(name); }
                    else BeginTask(name, opType, phase).Cancel();
                    break;
            }
        };
    }

    /// <summary>Returns a callback that creates/completes <see cref="StepSummary"/> nodes for step-level status.</summary>
    private Action<ProjectItem, string, OperationStatus> HandleStepStatus(PhaseSummary phase)
    {
        return (project, stepName, status) =>
        {
            var key = (project.Name, stepName);
            switch (status)
            {
                case OperationStatus.Running:
                    if (_activeTasks.TryGetValue(project.Name, out var task))
                        _activeSteps[key] = BeginStep(stepName, task);
                    break;
                case OperationStatus.Succeeded:
                    if (_activeSteps.Remove(key, out var s1)) s1.Complete(true);
                    break;
                case OperationStatus.Failed:
                    if (_activeSteps.Remove(key, out var s2)) s2.Complete(false);
                    break;
                case OperationStatus.Cancelled:
                    if (_activeSteps.Remove(key, out var s3)) s3.Cancel();
                    break;
                case OperationStatus.Skipped:
                    if (_activeTasks.TryGetValue(project.Name, out var t2))
                        BeginStep(stepName, t2).Skip();
                    break;
            }
        };
    }

    private void ClearSummaries()
    {
        lock (_summaryEntriesLock)
            SummaryEntries.Clear();
        _activeTasks.Clear();
        _activeSteps.Clear();
        _currentRun = null;
        _currentPhase = null;
    }

    private async Task RunElapsedTimerAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(ct))
            {
                lock (_summaryEntriesLock)
                    foreach (var run in SummaryEntries)
                    {
                        run.UpdateElapsed();
                        foreach (var phase in run.Phases)
                        {
                            phase.UpdateElapsed();
                            foreach (var task in phase.Tasks)
                            {
                                task.UpdateElapsed();
                                foreach (var step in task.Steps)
                                    step.UpdateElapsed();
                            }
                        }
                    }
            }
        }
        catch (OperationCanceledException) { }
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
            item.InitCollectionSync();
            WireScriptAutoSave(item);
            WireVersionLoad(item);
            var detailVM = new ProjectDetailViewModel(item);
            _projectDetails[item.Name] = detailVM;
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

    private void OnScriptPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScriptEntry.RunAfterBuild))
            SaveProjects();
    }

    private void WireVersionLoad(ProjectItem project)
    {
        project.PropertyChanged += OnProjectIsSelectedForLoad;
        project.PropertyChanged += OnProjectPropertyChanged;
    }

    private void OnProjectPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectItem.DoBuild))
            SaveProjects();
    }

    private void OnProjectIsSelectedForLoad(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectItem.IsSelected) && IsVersionTabActive)
            _ = LoadVersionDataAsync();
    }

    public void OpenProjectDetail()
    {
        var project = SelectedProject;
        if (project == null) return;

        if (_openDetailWindows.TryGetValue(project.Name, out var existing) && existing.IsLoaded)
        {
            existing.Activate();
            return;
        }

        if (!_projectDetails.TryGetValue(project.Name, out var detailVM)) return;

        var win = new ProjectDetailWindow { DataContext = detailVM };
        win.Closed += (_, _) => _openDetailWindows.Remove(project.Name);
        _openDetailWindows[project.Name] = win;
        win.Show();
    }
}