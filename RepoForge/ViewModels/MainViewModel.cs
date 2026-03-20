using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.Views;

namespace RepoForge.ViewModels;

public class MainViewModel : INotifyPropertyChanged
{
    private readonly ProjectConfigService _configService = new();
    private readonly BuildService _buildService = new();
    private readonly object _outputLinesLock = new();
    private ProjectItem? _selectedProject;
    private bool _isBuilding;
    private CancellationTokenSource? _cts;
    private string _globalConfiguration = "Debug";

    public ObservableCollection<ProjectItem> Projects { get; } = [];
    public ObservableCollection<string> OutputLines { get; } = [];
    public ObservableCollection<string> GlobalConfigurations { get; } = ["Debug", "Release"];

    public string GlobalConfiguration
    {
        get => _globalConfiguration;
        set
        {
            if (_globalConfiguration == value) return;
            _globalConfiguration = value;
            OnPropertyChanged();
            ApplyGlobalConfig();
        }
    }

    public ProjectItem? SelectedProject
    {
        get => _selectedProject;
        set { _selectedProject = value; OnPropertyChanged(); }
    }

    public bool IsBuilding
    {
        get => _isBuilding;
        set { _isBuilding = value; OnPropertyChanged(); }
    }

    public ICommand AddProjectCommand { get; }
    public ICommand RemoveProjectCommand { get; }
    public ICommand OpenDependencySettingsCommand { get; }
    public ICommand BuildCommand { get; }
    public ICommand RebuildCommand { get; }
    public ICommand CancelBuildCommand { get; }
    public ICommand ClearOutputCommand { get; }

    public MainViewModel()
    {
        AddProjectCommand = new RelayCommand(AddProject, () => !IsBuilding);
        RemoveProjectCommand = new RelayCommand(RemoveProject, () => SelectedProject != null && !IsBuilding);
        OpenDependencySettingsCommand = new RelayCommand(OpenDependencySettings, () => !IsBuilding);
        BuildCommand    = new RelayCommand(async () => await BuildAsync(),                  () => !IsBuilding && Projects.Count > 0);
        RebuildCommand  = new RelayCommand(async () => await BuildAsync(rebuild: true),      () => !IsBuilding && Projects.Count > 0);
        CancelBuildCommand = new RelayCommand(CancelBuild, () => IsBuilding);
        ClearOutputCommand = new RelayCommand(() => { lock (_outputLinesLock) OutputLines.Clear(); }, () => OutputLines.Count > 0);

        BindingOperations.EnableCollectionSynchronization(OutputLines, _outputLinesLock);
        LoadProjects();
    }

    private void AddProject()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Project File",
            Filter = "Project Files (*.sln;*.csproj;*.vcxproj;*.vbproj)|*.sln;*.csproj;*.vcxproj;*.vbproj|All Files (*.*)|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog() != true) return;

        foreach (var file in dialog.FileNames)
        {
            if (Projects.Any(p => p.FilePath.Equals(file, StringComparison.OrdinalIgnoreCase)))
                continue;

            var item = new ProjectItem
            {
                Name = Path.GetFileNameWithoutExtension(file),
                FilePath = file
            };
                PopulateConfigurations(item);
                    Projects.Add(item);
                }
                RefreshGlobalConfigurations();
                SaveProjects();
            }

    private void RemoveProject()
    {
        if (SelectedProject == null) return;
        var name = SelectedProject.Name;
        foreach (var p in Projects)
            p.DependencyNames.Remove(name);
        Projects.Remove(SelectedProject);
        SelectedProject = null;
        RefreshGlobalConfigurations();
        SaveProjects();
    }

    private void OpenDependencySettings()
    {
        var vm = new DependencySettingsViewModel(Projects);
        var win = new DependencySettingsWindow
        {
            DataContext = vm,
            Owner = Application.Current.MainWindow
        };
        if (win.ShowDialog() == true)
        {
            vm.ApplyDependencies(Projects);
            SaveProjects();
        }
    }

    private async Task BuildAsync(bool rebuild = false)
    {
        var selected = Projects.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
        {
            AppendOutput("No projects selected for build.");
            return;
        }

        IsBuilding = true;
        lock (_outputLinesLock) OutputLines.Clear();
        _cts = new CancellationTokenSource();

        try
        {
            foreach (var p in Projects) p.BuildStatus = BuildStatus.Idle;

            List<ProjectItem> ordered;
            try
            {
                var projectMap = Projects.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
                ordered = TopologicalSorter.Sort(selected, p =>
                    p.DependencyNames
                        .Where(d => projectMap.ContainsKey(d))
                        .Select(d => projectMap[d])
                        .Where(selected.Contains));
            }
            catch (InvalidOperationException ex)
            {
                AppendOutput($"[ERROR] {ex.Message}");
                return;
            }

            AppendOutput($"{(rebuild ? "Rebuild" : "Build")} order: {string.Join(" → ", ordered.Select(p => p.Name))}");
            AppendOutput(new string('─', 60));

            await _buildService.BuildAsync(ordered, AppendOutput, _cts.Token, rebuild);

            AppendOutput(new string('─', 60));
            int succeeded = ordered.Count(p => p.BuildStatus == BuildStatus.Success);
            int failed    = ordered.Count(p => p.BuildStatus == BuildStatus.Failed);
            AppendOutput($"{(rebuild ? "Rebuild" : "Build")} complete — {succeeded} succeeded, {failed} failed.");
        }
        finally
        {
            IsBuilding = false;
        }
    }

    private void CancelBuild() => _cts?.Cancel();

    private void AppendOutput(string line)
    {
        lock (_outputLinesLock)
            OutputLines.Add(line);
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
                IsSelected = entry.IsSelected
            };
            foreach (var dep in entry.DependencyNames)
                item.DependencyNames.Add(dep);
            PopulateConfigurations(item, entry.SelectedConfiguration);
            Projects.Add(item);
        }
        RefreshGlobalConfigurations();
    }

    private void ApplyGlobalConfig()
    {
        foreach (var project in Projects)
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
                SelectedConfiguration = p.SelectedConfiguration,
                DependencyNames = [.. p.DependencyNames]
            })]
        };
        _configService.Save(config);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
