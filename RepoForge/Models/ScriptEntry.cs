using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RepoForge.Models;

public class ScriptEntry : INotifyPropertyChanged
{
    private string _name = "Script";
    private string _scriptPath = string.Empty;
    private bool _runAfterBuild = true;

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

    /// <summary>Key: configuration (e.g. "Debug|Any CPU"), Value: arguments appended to the script.</summary>
    public Dictionary<string, string> Arguments { get; set; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
