using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using RepoForge.Models;

namespace RepoForge.ViewModels;

public class ConfigurationArgumentEntry : ViewModelBase
{
    private string _arguments = string.Empty;

    public string Configuration { get; init; } = string.Empty;

    public string Arguments
    {
        get => _arguments;
        set => SetField(ref _arguments, value);
    }
}

public class ScriptEntryViewModel : ViewModelBase
{
    private string _name = "Script";
    private string _scriptPath = string.Empty;
    private bool _runAfterBuild = true;
    private readonly string _projectDirectory = string.Empty;
    private readonly Dictionary<string, string> _preservedArguments = [];

    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }

    public string ScriptPath
    {
        get => _scriptPath;
        set => SetField(ref _scriptPath, value);
    }

    public bool RunAfterBuild
    {
        get => _runAfterBuild;
        set => SetField(ref _runAfterBuild, value);
    }

    public ObservableCollection<ConfigurationArgumentEntry> ConfigurationArguments { get; } = [];

    public ICommand BrowseCommand { get; }

    public ScriptEntryViewModel(ScriptEntry entry, IEnumerable<string> configurations, string projectDirectory = "")
    {
        _projectDirectory = projectDirectory;
        _name = entry.Name;
        _scriptPath = entry.ScriptPath;
        _runAfterBuild = entry.RunAfterBuild;
        var visibleConfigurations = new HashSet<string>(configurations, StringComparer.Ordinal);
        foreach (var pair in entry.Arguments)
        {
            if (!visibleConfigurations.Contains(pair.Key) && !string.IsNullOrEmpty(pair.Value))
                _preservedArguments[pair.Key] = pair.Value;
        }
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
        // 配置列表可能来自当前 csproj；旧配置/被删配置的参数不在界面上，
        // 保存时必须原样带回去，不能被当前可见行覆盖掉（P2-10）。
        foreach (var pair in _preservedArguments)
            entry.Arguments[pair.Key] = pair.Value;
        foreach (var arg in ConfigurationArguments)
            if (string.IsNullOrEmpty(arg.Arguments))
                entry.Arguments.Remove(arg.Configuration);
            else
                entry.Arguments[arg.Configuration] = arg.Arguments;
        return entry;
    }
}
