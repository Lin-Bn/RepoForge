using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Microsoft.Win32;
using RepoForge.Models;

namespace RepoForge.ViewModels;

public class ConfigurationArgumentEntry : INotifyPropertyChanged
{
    private string _arguments = string.Empty;

    public string Configuration { get; init; } = string.Empty;

    public string Arguments
    {
        get => _arguments;
        set { _arguments = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class ScriptEntryViewModel : INotifyPropertyChanged
{
    private string _name = "Script";
    private string _scriptPath = string.Empty;
    private bool _runAfterBuild = true;
    private readonly string _projectDirectory = string.Empty;

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }
    }

    public string ScriptPath
    {
        get => _scriptPath;
        set { _scriptPath = value; OnPropertyChanged(); }
    }

    public bool RunAfterBuild
    {
        get => _runAfterBuild;
        set { _runAfterBuild = value; OnPropertyChanged(); }
    }

    public ObservableCollection<ConfigurationArgumentEntry> ConfigurationArguments { get; } = [];

    public ICommand BrowseCommand { get; }

    public ScriptEntryViewModel(ScriptEntry entry, IEnumerable<string> configurations, string projectDirectory = "")
    {
        _projectDirectory = projectDirectory;
        _name = entry.Name;
        _scriptPath = entry.ScriptPath;
        _runAfterBuild = entry.RunAfterBuild;
        foreach (var config in configurations)
        {
            entry.Arguments.TryGetValue(config, out var args);
            ConfigurationArguments.Add(new ConfigurationArgumentEntry
            {
                Configuration = config,
                Arguments = args ?? string.Empty
            });
        }
        BrowseCommand = new RelayCommand(Browse);
    }

    private void Browse()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Script File",
            Filter = "Script Files (*.ps1;*.bat;*.cmd)|*.ps1;*.bat;*.cmd|All Files (*.*)|*.*",
            InitialDirectory = !string.IsNullOrWhiteSpace(ScriptPath)
                ? Path.GetDirectoryName(ScriptPath)
                : _projectDirectory
        };
        if (dialog.ShowDialog() == true)
            ScriptPath = dialog.FileName;
    }

    public ScriptEntry ToScriptEntry()
    {
        var entry = new ScriptEntry
        {
            Name = Name,
            ScriptPath = ScriptPath,
            RunAfterBuild = RunAfterBuild
        };
        foreach (var arg in ConfigurationArguments)
            if (!string.IsNullOrEmpty(arg.Arguments))
                entry.Arguments[arg.Configuration] = arg.Arguments;
        return entry;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class ScriptManagerViewModel : INotifyPropertyChanged
{
    private ScriptEntryViewModel? _selectedScript;
    private readonly IReadOnlyList<string> _configurations;
    private readonly string _projectDirectory;

    public string ProjectName { get; }
    public ObservableCollection<ScriptEntryViewModel> Scripts { get; } = [];

    public ScriptEntryViewModel? SelectedScript
    {
        get => _selectedScript;
        set { _selectedScript = value; OnPropertyChanged(); }
    }

    public ICommand AddCommand { get; }
    public ICommand RemoveCommand { get; }

    public ScriptManagerViewModel(ProjectItem project)
    {
        ProjectName = project.Name;
        _projectDirectory = Path.GetDirectoryName(project.FilePath) ?? string.Empty;
        _configurations = [.. project.AvailableConfigurations];
        foreach (var s in project.Scripts)
            Scripts.Add(new ScriptEntryViewModel(s, _configurations, _projectDirectory));
        SelectedScript = Scripts.FirstOrDefault();

        AddCommand = new RelayCommand(AddScript);
        RemoveCommand = new RelayCommand(RemoveScript, () => SelectedScript != null);
    }

    private void AddScript()
    {
        var entry = new ScriptEntry { ScriptPath = _projectDirectory };
        var vm = new ScriptEntryViewModel(entry, _configurations, _projectDirectory);
        Scripts.Add(vm);
        SelectedScript = vm;
    }

    private void RemoveScript()
    {
        if (SelectedScript == null) return;
        var idx = Scripts.IndexOf(SelectedScript);
        Scripts.Remove(SelectedScript);
        SelectedScript = Scripts.Count > 0
            ? Scripts[Math.Min(idx, Scripts.Count - 1)]
            : null;
    }

    public void ApplyTo(ProjectItem project)
    {
        project.Scripts.Clear();
        foreach (var vm in Scripts)
            project.Scripts.Add(vm.ToScriptEntry());
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
