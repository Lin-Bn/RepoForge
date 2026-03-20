using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using RepoForge.Models;

namespace RepoForge.ViewModels;

public class DependencySettingsViewModel : INotifyPropertyChanged
{
    private ProjectDependencyItem? _selectedProject;
    private string? _selectedAvailable;
    private string? _selectedDependent;

    public ObservableCollection<ProjectDependencyItem> ProjectItems { get; } = [];

    public ProjectDependencyItem? SelectedProject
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
        ProjectItems
            .Where(p => p.Name != SelectedProject.Name &&
                        !SelectedProject.Dependencies.Contains(p.Name))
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

    public ICommand AddDependencyCommand { get; }
    public ICommand RemoveDependencyCommand { get; }

    public DependencySettingsViewModel(IEnumerable<ProjectItem> projects)
    {
        foreach (var p in projects)
        {
            var item = new ProjectDependencyItem { Name = p.Name };
            foreach (var dep in p.DependencyNames)
                item.Dependencies.Add(dep);
            ProjectItems.Add(item);
        }

        AddDependencyCommand = new RelayCommand(AddDependency,
            () => SelectedProject != null && SelectedAvailable != null);
        RemoveDependencyCommand = new RelayCommand(RemoveDependency,
            () => SelectedProject != null && SelectedDependent != null);

        SelectedProject = ProjectItems.FirstOrDefault();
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
        var depMap = ProjectItems.ToDictionary(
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

    public void ApplyDependencies(IEnumerable<ProjectItem> projects)
    {
        var itemMap = ProjectItems.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            project.DependencyNames.Clear();
            if (itemMap.TryGetValue(project.Name, out var item))
                foreach (var dep in item.Dependencies)
                    project.DependencyNames.Add(dep);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class ProjectDependencyItem : INotifyPropertyChanged
{
    public string Name { get; set; } = string.Empty;
    public ObservableCollection<string> Dependencies { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;
}
