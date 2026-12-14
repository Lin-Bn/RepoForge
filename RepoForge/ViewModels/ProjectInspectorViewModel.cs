using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows.Input;
using Microsoft.Win32;
using RepoForge.Models;
using RepoForge.Services;

namespace RepoForge.ViewModels;

/// <summary>
/// <see cref="ProjectInspectorViewModel"/> 的可注入依赖：
/// 保存回调（root 负责落 projects.json）与文件选择委托（测试里避免真实对话框）。
/// </summary>
public sealed class ProjectInspectorEditorOptions
{
    /// <summary>保存成功后回调；root 在此把 <see cref="ProjectInspectorViewModel.Project"/> 写回 projects.json。</summary>
    public Action<ProjectInspectorViewModel>? SaveCallback { get; init; }

    /// <summary>脚本文件选择委托；返回 null/空串表示用户取消。</summary>
    public Func<string?>? ScriptPathPicker { get; init; }

    /// <summary>版本模板文件选择委托；返回 null/空串表示用户取消。</summary>
    public Func<string?>? TemplateFilePathPicker { get; init; }

    /// <summary>版本输出文件选择委托；返回 null/空串表示用户取消。</summary>
    public Func<string?>? TemplateOutputFilePathPicker { get; init; }
}

/// <summary>
/// 内联 Inspector 的完整编辑 ViewModel：包装一个 <see cref="ProjectItem"/> + 全部工程列表。
///
/// <para>
/// 编辑期间依赖/脚本/配置是 VM 里的工作副本；<see cref="SaveCommand"/> 才把工作副本
/// 一次性写回 <see cref="Project"/> 实例并调用注入的保存回调，<see cref="CancelCommand"/>
/// 丢弃工作副本。这样取消不会留下半改状态，且模型对象身份保持不变，root 的 projects.json
/// 保存路径只需要序列化现有工程集合。
/// </para>
///
/// <para>
/// root 集成：DataContext 绑定本 VM；SaveCallback 里落盘；切换工程前先调用
/// <see cref="CanSwitchProject"/>（或 <see cref="RequestClose"/>），有未保存修改时自行弹确认，
/// 确认放弃后调用 <see cref="CancelCommand"/>。
/// </para>
/// </summary>
public class ProjectInspectorViewModel : ViewModelBase
{
    private readonly ProjectItem _project;
    private readonly IReadOnlyList<ProjectItem> _allProjects;
    private readonly ProjectInspectorEditorOptions _options;
    private readonly string _projectDirectory;

    private string _selectedConfiguration;
    private string? _selectedAvailableDependency;
    private string? _selectedDependency;
    private ScriptEntryViewModel? _selectedScript;

    private string _templateFilePath = string.Empty;
    private string _templateOutputFile = string.Empty;
    private string _templateContent = string.Empty;
    private string _initialTemplateFilePath = string.Empty;
    private string _initialTemplateOutputFile = string.Empty;
    private bool _suppressTemplateDirty;
    private bool _templateContentDirty;

    private string? _lastError;
    private bool _lastDirty;

    public ProjectInspectorViewModel(ProjectItem project, IEnumerable<ProjectItem> allProjects)
        : this(project, allProjects, (ProjectInspectorEditorOptions?)null)
    {
    }

    /// <summary>只注入保存回调的便捷构造（root 集成最常用）。</summary>
    public ProjectInspectorViewModel(
        ProjectItem project,
        IEnumerable<ProjectItem> allProjects,
        Action<ProjectInspectorViewModel>? saveCallback)
        : this(project, allProjects, new ProjectInspectorEditorOptions { SaveCallback = saveCallback })
    {
    }

    public ProjectInspectorViewModel(
        ProjectItem project,
        IEnumerable<ProjectItem> allProjects,
        ProjectInspectorEditorOptions? options)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(allProjects);

        _project = project;
        _options = options ?? new ProjectInspectorEditorOptions();

        var projects = allProjects.ToList();
        if (!projects.Contains(project)) projects.Add(project);
        _allProjects = projects;

        _projectDirectory = project.GitOnly
            ? project.FilePath
            : Path.GetDirectoryName(project.FilePath) ?? string.Empty;
        ProfileRoot = GitService.FindGitRoot(project.FilePath) ?? _projectDirectory;

        _selectedConfiguration = project.SelectedConfiguration;

        foreach (var dependency in project.DependencyNames)
            Dependencies.Add(dependency);

        foreach (var entry in project.Scripts)
            Scripts.Add(CreateScriptViewModel(entry));
        _selectedScript = Scripts.FirstOrDefault();

        LoadTemplateState();
        RebuildAvailableDependencies();

        AddDependencyCommand = new RelayCommand(AddDependency,
            () => !string.IsNullOrWhiteSpace(SelectedAvailableDependency));
        RemoveDependencyCommand = new RelayCommand(RemoveDependency,
            () => !string.IsNullOrWhiteSpace(SelectedDependency));
        AddScriptCommand = new RelayCommand(AddScript);
        RemoveScriptCommand = new RelayCommand(RemoveScript, () => SelectedScript != null);
        BrowseScriptPathCommand = new RelayCommand(BrowseScriptPath, () => SelectedScript != null);
        BrowseTemplateFileCommand = new RelayCommand(BrowseTemplateFile);
        BrowseTemplateOutputCommand = new RelayCommand(BrowseTemplateOutput);
        LoadTemplateCommand = new RelayCommand(() => LoadTemplate());
        SaveCommand = new RelayCommand(() => Save());
        CancelCommand = new RelayCommand(Cancel);

        _lastDirty = IsDirty;
    }

    // ── 工程身份 ────────────────────────────────────────────────────────────

    /// <summary>被编辑的工程实例；保存时工作副本会写回这里。</summary>
    public ProjectItem Project => _project;

    /// <summary>依赖候选来源（通常就是主窗口的工程列表）。</summary>
    public IReadOnlyList<ProjectItem> AllProjects => _allProjects;

    public string Name => _project.Name;
    public string FilePath => _project.FilePath;
    public bool GitOnly => _project.GitOnly;

    /// <summary>版本模板配置的根目录：最近的 git 根，找不到时退回工程目录。</summary>
    public string ProfileRoot { get; }

    // ── 常规 / 配置 ─────────────────────────────────────────────────────────

    public ObservableCollection<string> AvailableConfigurations => _project.AvailableConfigurations;

    public string SelectedConfiguration
    {
        get => _selectedConfiguration;
        set
        {
            if (SetField(ref _selectedConfiguration, value)) RefreshDirty();
        }
    }

    // ── 依赖 ────────────────────────────────────────────────────────────────

    public ObservableCollection<string> Dependencies { get; } = [];

    /// <summary>可添加为当前工程依赖的工程名（排除自身与已添加项）。</summary>
    public ObservableCollection<string> AvailableDependencies { get; } = [];

    public string? SelectedAvailableDependency
    {
        get => _selectedAvailableDependency;
        set => SetField(ref _selectedAvailableDependency, value);
    }

    public string? SelectedDependency
    {
        get => _selectedDependency;
        set => SetField(ref _selectedDependency, value);
    }

    public ICommand AddDependencyCommand { get; }
    public ICommand RemoveDependencyCommand { get; }

    // ── 脚本 ────────────────────────────────────────────────────────────────

    public ObservableCollection<ScriptEntryViewModel> Scripts { get; } = [];

    public ScriptEntryViewModel? SelectedScript
    {
        get => _selectedScript;
        set => SetField(ref _selectedScript, value);
    }

    public ICommand AddScriptCommand { get; }
    public ICommand RemoveScriptCommand { get; }

    /// <summary>脚本文件选择命令：写入 <see cref="SelectedScript"/> 的 ScriptPath。</summary>
    public ICommand BrowseScriptPathCommand { get; }

    // ── 版本模板 ────────────────────────────────────────────────────────────

    public string TemplateFilePath
    {
        get => _templateFilePath;
        set
        {
            if (!SetField(ref _templateFilePath, value)) return;
            ReloadTemplateContent();
            RefreshDirty();
        }
    }

    public string TemplateOutputFile
    {
        get => _templateOutputFile;
        set
        {
            if (SetField(ref _templateOutputFile, value)) RefreshDirty();
        }
    }

    public string TemplateContent
    {
        get => _templateContent;
        set
        {
            if (!SetField(ref _templateContent, value)) return;
            if (!_suppressTemplateDirty) _templateContentDirty = true;
            RefreshDirty();
        }
    }

    public ICommand BrowseTemplateFileCommand { get; }
    public ICommand BrowseTemplateOutputCommand { get; }
    public ICommand LoadTemplateCommand { get; }

    // ── 保存 / 取消 / 脏状态 ────────────────────────────────────────────────

    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>当前工作副本是否有任何未保存修改。</summary>
    public bool IsDirty => HasProjectEdits || HasTemplateContentEdits || HasTemplateProfileEdits;

    /// <summary>依赖 / 配置 / 脚本是否有未保存修改。</summary>
    public bool HasProjectEdits =>
        !string.Equals(_selectedConfiguration, _project.SelectedConfiguration, StringComparison.Ordinal) ||
        !DependenciesMatch() ||
        !ScriptsMatch();

    /// <summary>模板内容是否被编辑过。</summary>
    public bool HasTemplateContentEdits => _templateContentDirty;

    /// <summary>模板文件路径 / 输出路径是否被编辑过。</summary>
    public bool HasTemplateProfileEdits =>
        !string.Equals(_templateFilePath, _initialTemplateFilePath, StringComparison.Ordinal) ||
        !string.Equals(_templateOutputFile, _initialTemplateOutputFile, StringComparison.Ordinal);

    /// <summary>最近一次失败原因（循环依赖、模板写入失败、回调失败等）；成功时清空。</summary>
    public string? LastError
    {
        get => _lastError;
        private set
        {
            if (_lastError == value) return;
            _lastError = value;
            OnPropertyChanged();
        }
    }

    public event EventHandler? Saved;
    public event EventHandler? Cancelled;

    /// <summary>
    /// 把工作副本写回 <see cref="Project"/> 并调用保存回调。
    /// 返回 <c>true</c> 表示工程与模板都已处理成功；失败时 <see cref="LastError"/> 说明原因。
    /// </summary>
    public bool Save()
    {
        LastError = null;

        // 模板内容只在用户实际修改过时写；路径为空或内容为空且文件不存在时不凭空创建。
        if (HasTemplateContentEdits)
        {
            SaveTemplate();
            if (LastError != null) return false;
        }

        // 模板配置只在路径/输出被修改过时写，避免点一次保存就生成 .repoforge-template.json。
        if (HasTemplateProfileEdits)
        {
            try
            {
                TemplateProfileService.Save(ProfileRoot, ToTemplateProfile());
                _initialTemplateFilePath = _templateFilePath;
                _initialTemplateOutputFile = _templateOutputFile;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetError($"无法保存 {ProfileRoot} 的版本模板配置：{ex.Message}");
                RefreshDirty();
                return false;
            }
        }

        var snapshot = CaptureProjectState();
        try
        {
            if (HasProjectEdits) ApplyToProject();
            _options.SaveCallback?.Invoke(this);
        }
        catch (Exception ex)
        {
            RestoreProjectState(snapshot);
            SetError($"保存工程「{Name}」失败：{ex.Message}");
            RefreshDirty();
            return false;
        }

        RefreshDirty();
        Saved?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>丢弃工作副本，恢复到当前 <see cref="Project"/> 与磁盘模板的状态。</summary>
    public void Cancel()
    {
        SetError(null);

        _selectedConfiguration = _project.SelectedConfiguration;
        OnPropertyChanged(nameof(SelectedConfiguration));

        Dependencies.Clear();
        foreach (var dependency in _project.DependencyNames)
            Dependencies.Add(dependency);

        RebuildAvailableDependencies();
        ResetScriptsFromProject();
        LoadTemplateState();

        RefreshDirty();
        Cancelled?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>有未保存修改时不允许直接切换工程；root 可据此弹确认。</summary>
    public bool CanSwitchProject() => !IsDirty;

    /// <summary>切换工程前的守卫：脏时记录提示并返回 false，不丢弃任何修改。</summary>
    public bool RequestSwitchProject()
    {
        if (CanSwitchProject()) return true;
        SetError("当前工程有未保存的修改，请先保存或取消。");
        return false;
    }

    /// <summary>关闭 Inspector 前的守卫；root 确认放弃后可再调用 <see cref="CancelCommand"/>。</summary>
    public bool RequestClose() => RequestSwitchProject();

    // ── 依赖编辑 ────────────────────────────────────────────────────────────

    private void AddDependency()
    {
        var candidate = SelectedAvailableDependency;
        if (string.IsNullOrWhiteSpace(candidate)) return;

        if (WouldCreateCycle(_project.Name, candidate))
        {
            SetError($"把「{candidate}」添加为「{_project.Name}」的依赖会形成循环依赖。");
            return;
        }

        Dependencies.Add(candidate);
        SelectedAvailableDependency = null;
        RebuildAvailableDependencies();
        SetError(null);
        RefreshDirty();
    }

    private void RemoveDependency()
    {
        var dependency = SelectedDependency;
        if (string.IsNullOrWhiteSpace(dependency)) return;

        Dependencies.Remove(dependency);
        SelectedDependency = null;
        RebuildAvailableDependencies();
        SetError(null);
        RefreshDirty();
    }

    /// <summary>
    /// 判断把 <paramref name="dependencyName"/> 设为 <paramref name="projectName"/> 的依赖是否会成环。
    /// 当前工程的依赖使用工作副本，其它工程使用已保存的依赖列表。
    /// </summary>
    public bool WouldCreateCycle(string projectName, string dependencyName)
    {
        var dependenciesByName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in _allProjects)
        {
            if (string.Equals(project.Name, projectName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!dependenciesByName.ContainsKey(project.Name))
                dependenciesByName[project.Name] = project.DependencyNames.ToList();
        }
        dependenciesByName[projectName] = Dependencies.ToList();

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(dependencyName);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (string.Equals(current, projectName, StringComparison.OrdinalIgnoreCase)) return true;
            if (!visited.Add(current)) continue;
            if (dependenciesByName.TryGetValue(current, out var dependencies))
                foreach (var dependency in dependencies)
                    pending.Push(dependency);
        }

        return false;
    }

    private void RebuildAvailableDependencies()
    {
        var previous = SelectedAvailableDependency;
        AvailableDependencies.Clear();

        foreach (var project in _allProjects)
        {
            if (string.Equals(project.Name, _project.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (Dependencies.Contains(project.Name, StringComparer.OrdinalIgnoreCase)) continue;
            if (AvailableDependencies.Contains(project.Name, StringComparer.OrdinalIgnoreCase)) continue;
            AvailableDependencies.Add(project.Name);
        }

        SelectedAvailableDependency =
            previous != null && AvailableDependencies.Contains(previous, StringComparer.OrdinalIgnoreCase)
                ? previous
                : null;
    }

    private bool DependenciesMatch() =>
        _project.DependencyNames.SequenceEqual(Dependencies, StringComparer.OrdinalIgnoreCase);

    // ── 脚本编辑 ────────────────────────────────────────────────────────────

    private ScriptEntryViewModel CreateScriptViewModel(ScriptEntry entry)
    {
        var vm = new ScriptEntryViewModel(entry, _project.AvailableConfigurations, _projectDirectory);
        vm.PropertyChanged += OnScriptPropertyChanged;
        vm.ConfigurationArguments.CollectionChanged += OnScriptArgumentsChanged;
        RewireArgumentSubscriptions(vm);
        return vm;
    }

    private void AddScript()
    {
        // 不默认指向工程目录：目录会被当成可执行文件启动，必然失败。空路径由用户补全。
        var vm = CreateScriptViewModel(new ScriptEntry { ScriptPath = string.Empty });
        Scripts.Add(vm);
        SelectedScript = vm;
        RefreshDirty();
    }

    private void RemoveScript()
    {
        var script = SelectedScript;
        if (script == null) return;

        var index = Scripts.IndexOf(script);
        DetachScriptViewModel(script);
        Scripts.Remove(script);
        SelectedScript = index < Scripts.Count ? Scripts[index] : Scripts.LastOrDefault();
        RefreshDirty();
    }

    private void BrowseScriptPath()
    {
        if (SelectedScript == null) return;

        var picked = _options.ScriptPathPicker != null
            ? _options.ScriptPathPicker()
            : ShowScriptPathDialog();

        if (string.IsNullOrWhiteSpace(picked)) return;
        SelectedScript.ScriptPath = picked;
        SetError(null);
    }

    private string? ShowScriptPathDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择脚本文件",
            Filter = "脚本文件 (*.ps1;*.bat;*.cmd)|*.ps1;*.bat;*.cmd|所有文件 (*.*)|*.*"
        };

        var initial = SelectedScript != null && !string.IsNullOrWhiteSpace(SelectedScript.ScriptPath)
            ? Path.GetDirectoryName(SelectedScript.ScriptPath)
            : _projectDirectory;
        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
            dialog.InitialDirectory = initial;

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void ResetScriptsFromProject()
    {
        foreach (var script in Scripts)
            DetachScriptViewModel(script);
        Scripts.Clear();

        foreach (var entry in _project.Scripts)
            Scripts.Add(CreateScriptViewModel(entry));

        SelectedScript = Scripts.FirstOrDefault();
    }

    private void DetachScriptViewModel(ScriptEntryViewModel vm)
    {
        vm.PropertyChanged -= OnScriptPropertyChanged;
        vm.ConfigurationArguments.CollectionChanged -= OnScriptArgumentsChanged;
        foreach (var argument in vm.ConfigurationArguments)
            argument.PropertyChanged -= OnArgumentPropertyChanged;
    }

    private void RewireArgumentSubscriptions(ScriptEntryViewModel vm)
    {
        foreach (var argument in vm.ConfigurationArguments)
        {
            argument.PropertyChanged -= OnArgumentPropertyChanged;
            argument.PropertyChanged += OnArgumentPropertyChanged;
        }
    }

    private void OnScriptPropertyChanged(object? sender, PropertyChangedEventArgs e) => RefreshDirty();

    private void OnArgumentPropertyChanged(object? sender, PropertyChangedEventArgs e) => RefreshDirty();

    private void OnScriptArgumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (sender is ScriptEntryViewModel vm) RewireArgumentSubscriptions(vm);
        RefreshDirty();
    }

    private bool ScriptsMatch()
    {
        if (Scripts.Count != _project.Scripts.Count) return false;
        for (var i = 0; i < Scripts.Count; i++)
            if (!ScriptEntryMatches(_project.Scripts[i], Scripts[i].ToScriptEntry()))
                return false;
        return true;
    }

    private static bool ScriptEntryMatches(ScriptEntry actual, ScriptEntry candidate)
    {
        return string.Equals(actual.Name, candidate.Name, StringComparison.Ordinal) &&
               string.Equals(actual.ScriptPath, candidate.ScriptPath, StringComparison.Ordinal) &&
               actual.RunAfterBuild == candidate.RunAfterBuild &&
               ArgumentsMatch(actual.Arguments, candidate.Arguments);
    }

    private static bool ArgumentsMatch(Dictionary<string, string> actual, Dictionary<string, string> candidate)
    {
        var left = NormalizeArguments(actual);
        var right = NormalizeArguments(candidate);
        if (left.Count != right.Count) return false;
        foreach (var pair in left)
            if (!right.TryGetValue(pair.Key, out var value) ||
                !string.Equals(value, pair.Value, StringComparison.Ordinal))
                return false;
        return true;
    }

    private static Dictionary<string, string> NormalizeArguments(Dictionary<string, string> arguments)
    {
        // 空参数在保存时会被移除（与工程管理器一致），脏比较也按同样规则归一化。
        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in arguments)
            if (!string.IsNullOrEmpty(pair.Value))
                normalized[pair.Key] = pair.Value;
        return normalized;
    }

    // ── 版本模板 ────────────────────────────────────────────────────────────

    private void LoadTemplateState()
    {
        var profile = TemplateProfileService.Load(ProfileRoot);
        _templateFilePath = profile.FilePath;
        _templateOutputFile = profile.OutputFile;
        _initialTemplateFilePath = profile.FilePath;
        _initialTemplateOutputFile = profile.OutputFile;
        ReloadTemplateContent();
    }

    private void ReloadTemplateContent()
    {
        _templateContentDirty = false;
        _suppressTemplateDirty = true;
        try
        {
            SetField(ref _templateContent, ReadTemplateContent(), nameof(TemplateContent));
        }
        finally
        {
            _suppressTemplateDirty = false;
        }
    }

    private string ReadTemplateContent()
    {
        if (string.IsNullOrWhiteSpace(_templateFilePath)) return string.Empty;

        try
        {
            var fullPath = FullTemplatePath(_templateFilePath);
            return File.Exists(fullPath) ? File.ReadAllText(fullPath) : string.Empty;
        }
        catch
        {
            // 读不到时按空内容展示；保存不会因为「没读到」而写盘（见 SaveTemplate）。
            return string.Empty;
        }
    }

    private string FullTemplatePath(string path)
    {
        if (Path.IsPathRooted(path)) return path;
        return Path.Combine(ProfileRoot, path.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>从磁盘重新读取模板内容，丢弃未保存的内容编辑。</summary>
    public bool LoadTemplate()
    {
        if (string.IsNullOrWhiteSpace(_templateFilePath)) return false;
        ReloadTemplateContent();
        RefreshDirty();
        return true;
    }

    /// <summary>
    /// 写模板内容；只在内容确实被编辑过时写盘。返回是否真的写了文件。
    /// 文件不存在且内容为空时保持不创建，避免把仓库里的 .j2 变成空模板。
    /// </summary>
    public bool SaveTemplate()
    {
        if (string.IsNullOrWhiteSpace(_templateFilePath)) return false;
        if (!_templateContentDirty) return false;

        var fullPath = FullTemplatePath(_templateFilePath);
        if (!File.Exists(fullPath) && string.IsNullOrWhiteSpace(_templateContent)) return false;

        try
        {
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(fullPath, _templateContent, new UTF8Encoding(false));
            _templateContentDirty = false;
            RefreshDirty();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetError($"无法写入版本模板 {fullPath}：{ex.Message}");
            RefreshDirty();
            return false;
        }
    }

    private void BrowseTemplateFile()
    {
        var picked = _options.TemplateFilePathPicker != null
            ? _options.TemplateFilePathPicker()
            : ShowTemplateFileDialog("选择版本模板文件");
        if (string.IsNullOrWhiteSpace(picked)) return;

        TemplateFilePath = ToProfileRelativePath(picked);
    }

    private void BrowseTemplateOutput()
    {
        var picked = _options.TemplateOutputFilePathPicker != null
            ? _options.TemplateOutputFilePathPicker()
            : ShowTemplateFileDialog("选择版本输出文件");
        if (string.IsNullOrWhiteSpace(picked)) return;

        TemplateOutputFile = ToProfileRelativePath(picked);
    }

    private string? ShowTemplateFileDialog(string title)
    {
        var dialog = new OpenFileDialog { Title = title };
        if (Directory.Exists(ProfileRoot)) dialog.InitialDirectory = ProfileRoot;
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private string ToProfileRelativePath(string file)
    {
        try
        {
            var relative = Path.GetRelativePath(ProfileRoot, file);
            if (!Path.IsPathRooted(relative) &&
                !relative.Equals("..", StringComparison.Ordinal) &&
                !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                return relative.Replace(Path.DirectorySeparatorChar, '/');
        }
        catch
        {
            // 不同盘符等情况退回绝对路径。
        }

        return file;
    }

    internal TemplateProfile ToTemplateProfile() => new()
    {
        FilePath = _templateFilePath,
        OutputFile = _templateOutputFile
    };

    // ── 写回 / 快照 ─────────────────────────────────────────────────────────

    private void ApplyToProject()
    {
        _project.SelectedConfiguration = _selectedConfiguration;

        _project.DependencyNames.Clear();
        foreach (var dependency in Dependencies)
            _project.DependencyNames.Add(dependency);

        _project.Scripts.Clear();
        foreach (var script in Scripts)
            _project.Scripts.Add(script.ToScriptEntry());
    }

    private ProjectState CaptureProjectState() => new(
        _project.SelectedConfiguration,
        _project.DependencyNames.ToList(),
        [.. _project.Scripts.Select(CloneScriptEntry)]);

    private void RestoreProjectState(ProjectState state)
    {
        _project.SelectedConfiguration = state.Configuration;

        _project.DependencyNames.Clear();
        foreach (var dependency in state.Dependencies)
            _project.DependencyNames.Add(dependency);

        _project.Scripts.Clear();
        foreach (var script in state.Scripts)
            _project.Scripts.Add(script);
    }

    private static ScriptEntry CloneScriptEntry(ScriptEntry entry) => new()
    {
        Name = entry.Name,
        ScriptPath = entry.ScriptPath,
        RunAfterBuild = entry.RunAfterBuild,
        Arguments = new Dictionary<string, string>(entry.Arguments, StringComparer.Ordinal)
    };

    private sealed record ProjectState(
        string Configuration,
        List<string> Dependencies,
        List<ScriptEntry> Scripts);

    // ── 通知辅助 ────────────────────────────────────────────────────────────

    private void RefreshDirty()
    {
        OnPropertyChanged(nameof(HasProjectEdits));
        OnPropertyChanged(nameof(HasTemplateContentEdits));
        OnPropertyChanged(nameof(HasTemplateProfileEdits));

        var dirty = IsDirty;
        if (_lastDirty == dirty) return;
        _lastDirty = dirty;
        OnPropertyChanged(nameof(IsDirty));
    }

    private void SetError(string? error) => LastError = error;
}
