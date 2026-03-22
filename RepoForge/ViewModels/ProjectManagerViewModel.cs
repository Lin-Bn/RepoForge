using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using RepoForge.Models;
using RepoForge.Services;

namespace RepoForge.ViewModels;

/// <summary>Per-project editing ViewModel used inside ProjectManagerWindow.</summary>
public class ProjectManagerItemViewModel : INotifyPropertyChanged
{
    private bool _isSelected;
    private string _selectedConfiguration;
    private ScriptEntryViewModel? _selectedScript;
    private readonly string _projectDirectory;

    // Version config
    private string _templateFilePath = "";
    private string _templateOutputFile = "";
    private string _templateContent = "";

    public string Name { get; }
    public string FilePath { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); }
    }

    /// <summary>Automatically true when <see cref="FilePath"/> is a directory (no project file to build).</summary>
    public bool GitOnly => !File.Exists(FilePath);

    public string SelectedConfiguration
    {
        get => _selectedConfiguration;
        set { _selectedConfiguration = value; OnPropertyChanged(); }
    }

    public ObservableCollection<string> AvailableConfigurations { get; }
    public ObservableCollection<string> Dependencies { get; } = [];
    public ObservableCollection<ScriptEntryViewModel> Scripts { get; } = [];

    public ScriptEntryViewModel? SelectedScript
    {
        get => _selectedScript;
        set { _selectedScript = value; OnPropertyChanged(); }
    }

    public ICommand AddScriptCommand { get; }
    public ICommand RemoveScriptCommand { get; }

    // ── Version tab ──────────────────────────────────────────────────────────
    /// <summary>Git root if the project is inside a git repo; otherwise the project's directory.</summary>
    public string ProfileRoot { get; }

    public string TemplateFilePath
    {
        get => _templateFilePath;
        set { _templateFilePath = value; OnPropertyChanged(); ReloadTemplateContent(); }
    }

    public string TemplateOutputFile
    {
        get => _templateOutputFile;
        set { _templateOutputFile = value; OnPropertyChanged(); }
    }

    public string TemplateContent
    {
        get => _templateContent;
        set { _templateContent = value; OnPropertyChanged(); }
    }

    public ICommand BrowseTemplateFileCommand { get; }
    public ICommand BrowseTemplateOutputCommand { get; }

    public ProjectManagerItemViewModel(ProjectItem project)
    {
        Name = project.Name;
        FilePath = project.FilePath;
        _isSelected = project.IsSelected;
        _projectDirectory = project.GitOnly
            ? project.FilePath
            : Path.GetDirectoryName(project.FilePath) ?? string.Empty;

        AvailableConfigurations = new ObservableCollection<string>(project.AvailableConfigurations);
        _selectedConfiguration = project.SelectedConfiguration;

        foreach (var dep in project.DependencyNames)
            Dependencies.Add(dep);

        foreach (var s in project.Scripts)
            Scripts.Add(new ScriptEntryViewModel(s, project.AvailableConfigurations, _projectDirectory));

        SelectedScript = Scripts.FirstOrDefault();

        AddScriptCommand = new RelayCommand(AddScript);
        RemoveScriptCommand = new RelayCommand(RemoveScript, () => SelectedScript != null);

        // Version config — load template profile from git root, or project directory as fallback
        ProfileRoot = GitService.FindGitRoot(project.FilePath) ?? _projectDirectory;
        var profile = TemplateProfileService.Load(ProfileRoot);
        _templateFilePath = profile.FilePath;
        _templateOutputFile = profile.OutputFile;
        ReloadTemplateContent();

        BrowseTemplateFileCommand = new RelayCommand(BrowseTemplateFile);
        BrowseTemplateOutputCommand = new RelayCommand(BrowseTemplateOutput);
    }

    private void AddScript()
    {
        var entry = new ScriptEntry { ScriptPath = _projectDirectory };
        var vm = new ScriptEntryViewModel(entry, AvailableConfigurations, _projectDirectory);
        Scripts.Add(vm);
        SelectedScript = vm;
    }

    private void RemoveScript()
    {
        if (SelectedScript == null) return;
        var idx = Scripts.IndexOf(SelectedScript);
        Scripts.Remove(SelectedScript);
        SelectedScript = idx < Scripts.Count ? Scripts[idx] : Scripts.LastOrDefault();
    }

    private void BrowseTemplateFile()
    {
        var dialog = new OpenFileDialog { Title = "Select Version Template File" };
        if (Directory.Exists(ProfileRoot))
            dialog.InitialDirectory = ProfileRoot;
        if (dialog.ShowDialog() != true) return;
        var file = dialog.FileName;
        if (file.StartsWith(ProfileRoot, StringComparison.OrdinalIgnoreCase))
        {
            var rel = file[ProfileRoot.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            TemplateFilePath = rel.Replace(Path.DirectorySeparatorChar, '/');
        }
        else
        {
            TemplateFilePath = file;
        }
    }

    private void ReloadTemplateContent()
    {
        if (string.IsNullOrWhiteSpace(_templateFilePath))
        {
            TemplateContent = "";
            return;
        }
        var fullPath = Path.IsPathRooted(_templateFilePath)
            ? _templateFilePath
            : Path.Combine(ProfileRoot, _templateFilePath.Replace('/', Path.DirectorySeparatorChar));
        TemplateContent = File.Exists(fullPath) ? File.ReadAllText(fullPath) : "";
    }

    public void SaveTemplateContent()
    {
        if (string.IsNullOrWhiteSpace(_templateFilePath)) return;
        var fullPath = Path.IsPathRooted(_templateFilePath)
            ? _templateFilePath
            : Path.Combine(ProfileRoot, _templateFilePath.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(fullPath, _templateContent, System.Text.Encoding.UTF8);
        }
        catch { /* ignore write errors */ }
    }

    private void BrowseTemplateOutput()
    {
        var dialog = new OpenFileDialog { Title = "Select Version Output File" };
        if (Directory.Exists(ProfileRoot))
            dialog.InitialDirectory = ProfileRoot;
        if (dialog.ShowDialog() != true) return;
        var file = dialog.FileName;
        if (file.StartsWith(ProfileRoot, StringComparison.OrdinalIgnoreCase))
        {
            var rel = file[ProfileRoot.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            TemplateOutputFile = rel.Replace(Path.DirectorySeparatorChar, '/');
        }
        else
        {
            TemplateOutputFile = file;
        }
    }

    public TemplateProfile ToTemplateProfile() => new()
    {
        FilePath = _templateFilePath,
        OutputFile = _templateOutputFile
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>ViewModel for the unified Project Manager window.</summary>
public class ProjectManagerViewModel : INotifyPropertyChanged
{
    private ProjectManagerItemViewModel? _selectedProject;
    private string? _selectedAvailable;
    private string? _selectedDependent;

    public ObservableCollection<ProjectManagerItemViewModel> Projects { get; } = [];

    public ProjectManagerItemViewModel? SelectedProject
    {
        get => _selectedProject;
        set
        {
            _selectedProject = value;
            SelectedAvailable = null;
            SelectedDependent = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AvailableDependencies));
        }
    }

    public IEnumerable<string> AvailableDependencies =>
        SelectedProject == null ? [] :
        Projects
            .Where(p => p.Name != SelectedProject.Name &&
                        !SelectedProject.Dependencies.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .Select(p => p.Name);

    public string? SelectedAvailable
    {
        get => _selectedAvailable;
        set { _selectedAvailable = value; OnPropertyChanged(); }
    }

    public string? SelectedDependent
    {
        get => _selectedDependent;
        set { _selectedDependent = value; OnPropertyChanged(); }
    }

    public ICommand AddProjectCommand { get; }
    public ICommand AddGitRepoCommand { get; }
    public ICommand RemoveProjectCommand { get; }
    public ICommand AddDependencyCommand { get; }
    public ICommand RemoveDependencyCommand { get; }

    public ProjectManagerViewModel(IEnumerable<ProjectItem> projects)
    {
        foreach (var p in projects)
            Projects.Add(new ProjectManagerItemViewModel(p));

        SelectedProject = Projects.FirstOrDefault();

        AddProjectCommand = new RelayCommand(AddProject);
        AddGitRepoCommand = new RelayCommand(AddGitRepo);
        RemoveProjectCommand = new RelayCommand(RemoveProject, () => SelectedProject != null);
        AddDependencyCommand = new RelayCommand(AddDependency,
            () => SelectedProject != null && SelectedAvailable != null);
        RemoveDependencyCommand = new RelayCommand(RemoveDependency,
            () => SelectedProject != null && SelectedDependent != null);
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
            var vm = new ProjectManagerItemViewModel(item);
            Projects.Add(vm);
            SelectedProject = vm;
        }
        OnPropertyChanged(nameof(AvailableDependencies));
    }

    private void AddGitRepo()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Git Repository Folder"
        };
        if (dialog.ShowDialog() != true) return;

        var folder = dialog.FolderName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Projects.Any(p => p.FilePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                               .Equals(folder, StringComparison.OrdinalIgnoreCase)))
            return;

        var name = Path.GetFileName(folder);
        if (string.IsNullOrEmpty(name)) name = folder;

        var item = new ProjectItem
        {
            Name = name,
            FilePath = folder
        };
        var vm = new ProjectManagerItemViewModel(item);
        Projects.Add(vm);
        SelectedProject = vm;
        OnPropertyChanged(nameof(AvailableDependencies));
    }

    private void RemoveProject()
    {
        if (SelectedProject == null) return;
        var name = SelectedProject.Name;
        foreach (var p in Projects)
            p.Dependencies.Remove(name);
        var idx = Projects.IndexOf(SelectedProject);
        Projects.Remove(SelectedProject);
        SelectedProject = idx < Projects.Count ? Projects[idx] : Projects.LastOrDefault();
        OnPropertyChanged(nameof(AvailableDependencies));
    }

    private void AddDependency()
    {
        if (SelectedProject == null || SelectedAvailable == null) return;

        if (WouldCreateCycle(SelectedProject.Name, SelectedAvailable))
        {
            MessageBox.Show(
                $"Adding '{SelectedAvailable}' as a dependency of '{SelectedProject.Name}' would create a circular dependency.",
                "Circular Dependency Detected",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        SelectedProject.Dependencies.Add(SelectedAvailable);
        SelectedAvailable = null;
        OnPropertyChanged(nameof(AvailableDependencies));
    }

    private void RemoveDependency()
    {
        if (SelectedProject == null || SelectedDependent == null) return;
        SelectedProject.Dependencies.Remove(SelectedDependent);
        SelectedDependent = null;
        OnPropertyChanged(nameof(AvailableDependencies));
    }

    private bool WouldCreateCycle(string from, string to)
    {
        var depMap = Projects.ToDictionary(
            p => p.Name,
            p => p.Dependencies.ToList(),
            StringComparer.OrdinalIgnoreCase);

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        stack.Push(to);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current.Equals(from, StringComparison.OrdinalIgnoreCase)) return true;
            if (!visited.Add(current)) continue;
            if (depMap.TryGetValue(current, out var deps))
                foreach (var dep in deps)
                    stack.Push(dep);
        }
        return false;
    }

    private static void PopulateConfigurations(ProjectItem item)
    {
        var configs = ConfigurationReader.Read(item.FilePath);
        item.AvailableConfigurations.Clear();
        foreach (var c in configs)
            item.AvailableConfigurations.Add(c);
        item.SelectedConfiguration = configs[0];
    }

    /// <summary>Converts the current state back to a list of <see cref="ProjectItem"/> for the main ViewModel.</summary>
    public List<ProjectItem> ToProjectItems()
    {
        return [.. Projects.Select(p =>
        {
            var item = new ProjectItem
            {
                Name = p.Name,
                FilePath = p.FilePath,
                IsSelected = p.IsSelected,
                SelectedConfiguration = p.SelectedConfiguration
            };
            item.AvailableConfigurations.Clear();
            foreach (var c in p.AvailableConfigurations)
                item.AvailableConfigurations.Add(c);
            foreach (var dep in p.Dependencies)
                item.DependencyNames.Add(dep);
            foreach (var s in p.Scripts)
                item.Scripts.Add(s.ToScriptEntry());
            return item;
        })];
    }

    /// <summary>
    /// Persists the version template profile for every distinct git root represented in the project list.
    /// Called after the user confirms the dialog.
    /// </summary>
    public void SaveProfiles()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Projects)
        {
            if (!seen.Add(p.ProfileRoot)) continue;
            TemplateProfileService.Save(p.ProfileRoot, p.ToTemplateProfile());
            p.SaveTemplateContent();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
