using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using RepoForge.Models;
using RepoForge.Services;

namespace RepoForge.ViewModels;

/// <summary>Per-project editing ViewModel used inside ProjectManagerWindow.</summary>
public class ProjectManagerItemViewModel : ViewModelBase
{
    private bool _isSelected;
    private string _selectedConfiguration;
    private ScriptEntryViewModel? _selectedScript;
    private readonly string _projectDirectory;
    private bool _doBuild;
    private bool _doRebuild;

    // Version config
    private string _templateFilePath = "";
    private string _templateOutputFile = "";
    private string _templateContent = "";
    private string _initialTemplateFilePath = "";
    private string _initialTemplateOutputFile = "";
    private bool _suppressTemplateDirty;
    private bool _templateContentDirty;

    public string Name { get; }
    public string FilePath { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public bool DoBuild
    {
        get => _doBuild;
        set => SetField(ref _doBuild, value);
    }

    public bool DoRebuild
    {
        get => _doRebuild;
        set => SetField(ref _doRebuild, value);
    }

    /// <summary>Automatically true when <see cref="FilePath"/> is a directory (no project file to build).</summary>
    public bool GitOnly => !File.Exists(FilePath);

    public string SelectedConfiguration
    {
        get => _selectedConfiguration;
        set => SetField(ref _selectedConfiguration, value);
    }

    public ObservableCollection<string> AvailableConfigurations { get; }
    public ObservableCollection<string> Dependencies { get; } = [];
    public ObservableCollection<ScriptEntryViewModel> Scripts { get; } = [];

    public ScriptEntryViewModel? SelectedScript
    {
        get => _selectedScript;
        set => SetField(ref _selectedScript, value);
    }

    public ICommand AddScriptCommand { get; }
    public ICommand RemoveScriptCommand { get; }

    // ── Version tab ──────────────────────────────────────────────────────────
    /// <summary>Git root if the project is inside a git repo; otherwise the project's directory.</summary>
    public string ProfileRoot { get; }

    public string TemplateFilePath
    {
        get => _templateFilePath;
        set { if (SetField(ref _templateFilePath, value)) ReloadTemplateContent(); }
    }

    public string TemplateOutputFile
    {
        get => _templateOutputFile;
        set => SetField(ref _templateOutputFile, value);
    }

    public string TemplateContent
    {
        get => _templateContent;
        set
        {
            // 由 ReloadTemplateContent 回填时不算用户改动
            if (SetField(ref _templateContent, value) && !_suppressTemplateDirty)
                _templateContentDirty = true;
        }
    }

    /// <summary>最近一次保存模板失败的原因；成功或未改动时为 <c>null</c>。</summary>
    public string? LastError { get; private set; }

    /// <summary>模板内容是否被用户改动过。</summary>
    internal bool HasTemplateEdits => _templateContentDirty;

    /// <summary>模板路径 / 输出路径是否被用户改动过。</summary>
    internal bool HasProfileEdits =>
        !string.Equals(_templateFilePath, _initialTemplateFilePath, StringComparison.Ordinal) ||
        !string.Equals(_templateOutputFile, _initialTemplateOutputFile, StringComparison.Ordinal);

    public ICommand BrowseTemplateFileCommand { get; }
    public ICommand BrowseTemplateOutputCommand { get; }

    public ProjectManagerItemViewModel(ProjectItem project)
    {
        Name = project.Name;
        FilePath = project.FilePath;
        _isSelected = project.IsSelected;
        _doBuild = project.DoBuild;
        _doRebuild = project.DoRebuild;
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
        _initialTemplateFilePath = _templateFilePath;
        _initialTemplateOutputFile = _templateOutputFile;
        ReloadTemplateContent();

        BrowseTemplateFileCommand = new RelayCommand(BrowseTemplateFile);
        BrowseTemplateOutputCommand = new RelayCommand(BrowseTemplateOutput);
    }

    private void AddScript()
    {
        // 不要默认指向工程目录：目录会被当成可执行文件启动，必然失败。
        // 留空让用户选择脚本文件；空的脚本路径不会进入 Scripts 阶段。
        var entry = new ScriptEntry { ScriptPath = string.Empty };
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
        _templateContentDirty = false;
        LastError = null;
        _suppressTemplateDirty = true;
        try
        {
            TemplateContent = ReadTemplateContent();
        }
        finally
        {
            _suppressTemplateDirty = false;
        }
    }

    private string ReadTemplateContent()
    {
        if (string.IsNullOrWhiteSpace(_templateFilePath))
            return "";

        var fullPath = Path.IsPathRooted(_templateFilePath)
            ? _templateFilePath
            : Path.Combine(ProfileRoot, _templateFilePath.Replace('/', Path.DirectorySeparatorChar));

        try
        {
            return File.Exists(fullPath) ? File.ReadAllText(fullPath) : "";
        }
        catch
        {
            // 读不到就当作空内容，但下面 SaveTemplateContent 不会因为「没读到」而写盘
            return "";
        }
    }

    /// <summary>
    /// 保存模板内容。返回是否真的写盘。
    /// <para>
    /// 只在用户**实际改过内容**时才写：此前每次点「确定」都会写一遍，
    /// 而模板文件不存在时 <see cref="TemplateContent"/> 是空串 —— 于是凭空创建一个空模板
    /// （随后版本节点再把它原地渲染，仓库里的 .j2 就彻底废了）。
    /// </para>
    /// </summary>
    public bool SaveTemplateContent()
    {
        LastError = null;
        if (string.IsNullOrWhiteSpace(_templateFilePath)) return false;
        if (!_templateContentDirty) return false;

        var fullPath = Path.IsPathRooted(_templateFilePath)
            ? _templateFilePath
            : Path.Combine(ProfileRoot, _templateFilePath.Replace('/', Path.DirectorySeparatorChar));

        // 不凭空创建空模板：文件不存在且用户没输入内容时保持不存在
        if (!File.Exists(fullPath) && string.IsNullOrWhiteSpace(_templateContent)) return false;

        try
        {
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(fullPath, _templateContent, new System.Text.UTF8Encoding(false));
            _templateContentDirty = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = $"无法写入版本模板 {fullPath}：{ex.Message}";
            return false;
        }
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
}

/// <summary>ViewModel for the unified Project Manager window.</summary>
public class ProjectManagerViewModel : ViewModelBase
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
        set => SetField(ref _selectedAvailable, value);
    }

    public string? SelectedDependent
    {
        get => _selectedDependent;
        set => SetField(ref _selectedDependent, value);
    }

    public ICommand AddProjectCommand { get; }
    public ICommand AddGitRepoCommand { get; }
    public ICommand RemoveProjectCommand { get; }
    public ICommand AddDependencyCommand { get; }
    public ICommand RemoveDependencyCommand { get; }

    /// <summary>保存模板配置时出现的错误（多个仓库时以「；」连接）；全部成功时为 <c>null</c>。</summary>
    public string? LastError { get; private set; }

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

        AddProjectFiles(dialog.FileNames);
        OnPropertyChanged(nameof(AvailableDependencies));
    }

    /// <summary>加入工程文件（独立出来便于测试；同名工程会自动加后缀）。</summary>
    internal void AddProjectFiles(IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            if (Projects.Any(p => p.FilePath.Equals(file, StringComparison.OrdinalIgnoreCase)))
                continue;

            var item = new ProjectItem
            {
                Name = UniqueName(Path.GetFileNameWithoutExtension(file)),
                FilePath = file
            };
            PopulateConfigurations(item);
            var vm = new ProjectManagerItemViewModel(item);
            Projects.Add(vm);
            SelectedProject = vm;
        }
    }

    private void AddGitRepo()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Git Repository Folder"
        };
        if (dialog.ShowDialog() != true) return;

        AddGitRepository(dialog.FolderName);
        OnPropertyChanged(nameof(AvailableDependencies));
    }

    /// <summary>加入 git 仓库（独立出来便于测试；同名仓库会自动加后缀）。</summary>
    internal void AddGitRepository(string folderPath)
    {
        var folder = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Projects.Any(p => p.FilePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                               .Equals(folder, StringComparison.OrdinalIgnoreCase)))
            return;

        var name = Path.GetFileName(folder);
        if (string.IsNullOrEmpty(name)) name = folder;

        var item = new ProjectItem
        {
            Name = UniqueName(name),
            FilePath = folder
        };
        var vm = new ProjectManagerItemViewModel(item);
        Projects.Add(vm);
        SelectedProject = vm;
    }

    /// <summary>生成在现有列表中唯一的显示名（不同目录可以有同名工程/仓库）。</summary>
    private string UniqueName(string desired)
    {
        if (string.IsNullOrWhiteSpace(desired)) desired = "Project";

        var name = desired;
        var index = 2;
        while (Projects.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            name = $"{desired} ({index++})";

        return name;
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
        // 允许同名工程（不同目录）：按名字分组，避免 ToDictionary 直接抛异常
        var depMap = Projects
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Dependencies.ToList(), StringComparer.OrdinalIgnoreCase);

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
                DoBuild = p.DoBuild,
                DoRebuild = p.DoRebuild,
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
        var errors = new List<string>();

        // 同一仓库可能承载多个工程：profile 与模板内容都按仓库分组处理，
        // 不能因为"这个仓库已经处理过"就跳过其它工程里用户改过的内容。
        foreach (var group in Projects.GroupBy(p => p.ProfileRoot, StringComparer.OrdinalIgnoreCase))
        {
            var items = group.ToList();
            // 以"真正改过"的工程为准（多个工程共享同一模板文件时，避免用未编辑的旧内容覆盖）
            var owner = items.FirstOrDefault(p => p.HasProfileEdits || p.HasTemplateEdits) ?? items[0];

            if (owner.HasProfileEdits)
            {
                try
                {
                    TemplateProfileService.Save(group.Key, owner.ToTemplateProfile());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"无法保存 {group.Key} 的版本模板配置：{ex.Message}");
                }
            }

            // 每个工程都尝试保存；只有改过的才会真正写盘（SaveTemplateContent 内部判断 dirty）
            foreach (var item in items)
            {
                item.SaveTemplateContent();
                if (item.LastError != null) errors.Add(item.LastError);
            }
        }

        LastError = errors.Count > 0 ? string.Join("；", errors) : null;
    }
}
