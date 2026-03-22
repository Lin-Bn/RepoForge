using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using RepoForge.Models;

namespace RepoForge.ViewModels;

public class RunScriptItem : INotifyPropertyChanged
{
    private bool _isChecked = true;

    public string Name { get; init; } = string.Empty;
    public string ScriptPath { get; init; } = string.Empty;
    public ScriptEntry Entry { get; init; } = new();

    public bool IsChecked
    {
        get => _isChecked;
        set { _isChecked = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class RunScriptsViewModel
{
    public string ProjectName { get; }
    public string Configuration { get; }
    public ObservableCollection<RunScriptItem> Scripts { get; } = [];

    public RunScriptsViewModel(ProjectItem project)
    {
        ProjectName = project.Name;
        Configuration = project.SelectedConfiguration;
        foreach (var s in project.Scripts.Where(s => !string.IsNullOrWhiteSpace(s.ScriptPath)))
            Scripts.Add(new RunScriptItem { Name = s.Name, ScriptPath = s.ScriptPath, Entry = s });
    }

    public IEnumerable<ScriptEntry> GetSelectedScripts() =>
        Scripts.Where(s => s.IsChecked).Select(s => s.Entry);
}
