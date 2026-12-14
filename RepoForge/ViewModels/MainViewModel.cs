using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Git;
using RepoForge.Plugins.Script;
using RepoForge.Plugins.Version;
using RepoForge.Services;
using RepoForge.Views;
using RepoForge.Views.Pipeline;
using RepoForge.ViewModels.Pipeline;
using ThemeMode = RepoForge.Models.ThemeMode;

namespace RepoForge.ViewModels;

/// <summary>主界面「下一步」卡片的状态机。</summary>
public enum NextActionState { NoProjects, Ready, Running, Success, Failed }

/// <summary>一次运行对用户可见的结果：成功 / 失败 / 取消。</summary>
public enum RunOutcome { Succeeded, Failed, Cancelled }

/// <summary>
/// 一次运行结束（计数完成后）对外发布的快照。任务栏、通知等宿主据此呈现结果，
/// 与「下一步」卡片使用同一份计数，避免两处状态不一致。
/// </summary>
/// <param name="Kind">运行类型（构建 / 模板 / Git）。</param>
/// <param name="Outcome">用户可见结果。</param>
/// <param name="SucceededCount">成功的工程数（模板路径为 1 / 0）。</param>
/// <param name="FailedCount">失败的工程数（模板路径为 1 / 0）。</param>
/// <param name="Cancelled">运行期间是否被取消。</param>
public sealed record RunFinishedResult(
    RunKind Kind,
    RunOutcome Outcome,
    int SucceededCount,
    int FailedCount,
    bool Cancelled);

public class MainViewModel : ViewModelBase, IDisposable
{
    private readonly WorkspaceService _workspaceService;
    private readonly IThemeService _themeService;
    private ProjectConfigService _configService = null!;
    private RunHistoryService _runHistory = null!;
    private WorkspaceInfo? _currentWorkspace;
    private readonly PluginLoader _pluginLoader;
    private readonly PipelineExecutor _pipelineExecutor;
    private readonly PipelineRunProjector _summaryProjector = new();
    private readonly RunCoordinator _runCoordinator;
    private readonly NodeTypeCatalog _nodeTypes;
    private readonly object _outputLinesLock = new();
    private ProjectItem? _selectedProject;
    private bool _isProjectInspectorOpen;
    private ProjectInspectorViewModel? _inspectorEditor;
    private bool _isBuilding;
    private bool _isGitRunning;
    private string _globalConfiguration = "Debug";
    private VersionManagerViewModel? _versionVM;
    private HashSet<string>? _lastLoadedProjectNames;
    private bool _isVersionTabActive;
    private StageExecutionMode _buildExecutionMode = StageExecutionMode.Sequential;
    private int _buildMaxParallelism = 4;
    private StageExecutionMode _gitExecutionMode = StageExecutionMode.Parallel;
    private int _gitMaxParallelism = 4;
    private int _gitTimeoutSeconds;
    private int _buildTimeoutSeconds;
    private bool _autoMigrateDuplicateNames = true;
    private bool _confirmBeforeRun;
    private bool _notifyOnRunComplete;
    private bool _expandProjectDetails;
    private bool _expandBottomPanel;
    private ThemeMode _themeMode = ThemeMode.Light;
    private bool _lastRunCompleted;
    private bool _lastRunCancelled;
    private int _lastRunSucceededCount;
    private int _lastRunFailedCount;
    private RunKind _activeRunKind = RunKind.Build;
    private RunFinishedResult? _lastRunResult;
    private bool _suppressSettingsSave;
    private bool _suppressProjectSave;
    private bool _persistWarningShown;
    private string _projectFilter = string.Empty;
    private ICollectionView? _projectsView;
    private string? _toastMessage;
    private int _toastVersion;
    // 按**实例**索引：允许不同目录下存在同名工程，名字不再作为唯一键
    private readonly Dictionary<ProjectItem, ProjectDetailViewModel> _projectDetails = [];
    private readonly Dictionary<ProjectItem, Window> _openDetailWindows = [];

    public ObservableCollection<ProjectItem> Projects { get; } = [];
    public ObservableCollection<OutputLine> Problems { get; } = [];
    public ObservableCollection<WorkspaceInfo> Workspaces { get; } = [];
    public ObservableCollection<OutputLine> OutputLines { get; } = [];
    /// <summary>Summary 树的运行列表（投影器持有；名字保持不变以兼容既有绑定）。</summary>
    public ObservableCollection<RunSummary> SummaryEntries => _summaryProjector.Runs;
    public ObservableCollection<string> GlobalConfigurations { get; } = ["Debug", "Release"];

    /// <summary>Summary 投影器（测试用）。</summary>
    internal PipelineRunProjector SummaryProjector => _summaryProjector;

    /// <summary>左侧工程列表的筛选视图（按名称/路径过滤，不影响勾选与批量操作的范围）。</summary>
    public ICollectionView ProjectsView => _projectsView ??= CreateProjectsView();

    /// <summary>工程过滤关键字；空 = 显示全部。</summary>
    public string ProjectFilter
    {
        get => _projectFilter;
        set
        {
            if (!SetField(ref _projectFilter, value ?? string.Empty)) return;
            ProjectsView.Refresh();
            OnPropertyChanged(nameof(FilteredProjectsSummary));
        }
    }

    /// <summary>「已选/总数」摘要，让批量操作的范围始终可见。</summary>
    public string SelectionSummary =>
        $"{Projects.Count(p => p.IsSelected)}/{Projects.Count} 已选";

    public string FilteredProjectsSummary =>
        string.IsNullOrWhiteSpace(_projectFilter)
            ? SelectionSummary
            : $"{SelectionSummary} · 筛选 {ProjectsView.Cast<object>().Count()} 项";

    public bool HasProjects => Projects.Count > 0;

    /// <summary>「下一步」卡片的状态：空工程 / 就绪 / 运行中 / 成功 / 失败。</summary>
    public NextActionState NextAction =>
        Projects.Count == 0 ? NextActionState.NoProjects
        : IsOperationRunning ? NextActionState.Running
        : _lastRunCompleted ? (_lastRunFailedCount > 0 ? NextActionState.Failed : NextActionState.Success)
        : NextActionState.Ready;

    public string NextActionTitle => NextAction switch
    {
        NextActionState.NoProjects => "开始使用 RepoForge",
        NextActionState.Running => "正在运行",
        NextActionState.Success => "运行完成",
        NextActionState.Failed => _lastRunCancelled ? "运行已取消" : "运行未通过",
        _ => "准备就绪"
    };

    public string NextActionDescription => NextAction switch
    {
        NextActionState.NoProjects => "添加第一个工程文件或 Git 仓库；也可以先打开流水线编辑器做一条模板。",
        NextActionState.Running => string.IsNullOrEmpty(RunStatusText) ? "正在执行所选工程…" : RunStatusText,
        NextActionState.Success => $"上次运行：{_lastRunSucceededCount} 成功 / {_lastRunFailedCount} 失败。",
        NextActionState.Failed => _lastRunCancelled
            ? "上次运行被取消；已完成的部分见输出，可修正后重试。"
            : $"上次运行：{_lastRunFailedCount} 失败 / {_lastRunSucceededCount} 成功。先看问题列表定位。",
        _ => $"{Projects.Count(p => p.IsSelected)} 个工程已选，其中 " +
             $"{Projects.Count(p => p.IsSelected &&
                                    p.Scripts.Any(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath)))} " +
             "个含构建后脚本。"
    };

    public string NextActionPrimaryText => NextAction switch
    {
        NextActionState.NoProjects => "添加工程",
        NextActionState.Running => "取消运行",
        NextActionState.Failed => "查看问题",
        NextActionState.Success => "再运行一次",
        _ => "运行"
    };

    public string NextActionSecondaryText => NextAction switch
    {
        NextActionState.NoProjects => "查看示例模板",
        NextActionState.Running => "查看输出",
        NextActionState.Failed => "重试",
        NextActionState.Success => "查看输出",
        _ => "检查构建方式"
    };

    public bool IsBottomPanelExpanded
    {
        get => _expandBottomPanel;
        set { if (SetField(ref _expandBottomPanel, value)) SaveSettings(); }
    }

    public bool HasProblems => Problems.Count > 0;
    public int ProblemCount => Problems.Count;

    public bool IsRunStatusVisible => _runCoordinator.HasStatus;
    public string RunStatusText => _runCoordinator.StatusText;

    public bool IsToastVisible => !string.IsNullOrEmpty(_toastMessage);
    public string? ToastMessage => _toastMessage;

    /// <summary>运行前确认（默认关闭）。关闭后 Run 直接执行，范围在命令旁摘要里可见。</summary>
    public bool ConfirmBeforeRun
    {
        get => _confirmBeforeRun;
        set { if (SetField(ref _confirmBeforeRun, value)) SaveSettings(); }
    }

    /// <summary>
    /// 运行完成后，若主窗口不在前台或已最小化，弹出一条系统通知（默认关闭）。
    /// 窗口在前台时始终不打扰——运行结果已经由窗口内 Toast 与任务栏进度呈现。
    /// </summary>
    public bool NotifyOnRunComplete
    {
        get => _notifyOnRunComplete;
        set { if (SetField(ref _notifyOnRunComplete, value)) SaveSettings(); }
    }

    /// <summary>左侧工程列表的“明细”模式：展开每行的构建方式与脚本勾选。</summary>
    public bool ExpandProjectDetails
    {
        get => _expandProjectDetails;
        set { if (SetField(ref _expandProjectDetails, value)) SaveSettings(); }
    }

    /// <summary>可绑定到主题菜单的三档主题（浅色 / 深色 / 高对比度）。</summary>
    public IReadOnlyList<ThemeMode> AvailableThemeModes => ThemeModes.All;

    /// <summary>
    /// 运行时主题。setter 立即持久化并调用 <see cref="IThemeService"/> 切换（不重启）；
    /// 未知枚举值按浅色处理，保证旧配置/手改 JSON 不会把界面留在不可用状态。
    /// </summary>
    public ThemeMode ThemeMode
    {
        get => _themeMode;
        set
        {
            var normalized = ThemeModes.Normalize(value);
            if (!SetField(ref _themeMode, normalized)) return;
            SaveSettings();
            if (!_themeService.Apply(normalized) && !string.IsNullOrWhiteSpace(_themeService.LastError))
                AppendOutput($"[WARN] 主题切换失败：{_themeService.LastError}");
        }
    }

    public string GlobalConfiguration
    {
        get => _globalConfiguration;
        set
        {
            // 重建 GlobalConfigurations（Clear + Add）时，绑定的 ComboBox 会先把 SelectedItem 置空并回写 null ——
            // 那不是用户的选择，忽略它；否则用户选定的配置会被冲成字母序第一个并写回设置
            if (_rebuildingGlobalConfigurations && value is null) return;

            if (SetField(ref _globalConfiguration, value))
            {
                ApplyGlobalConfig();
                SaveSettings();
            }
        }
    }

    private bool _rebuildingGlobalConfigurations;

    /// <summary>构建阶段的节点执行模式（Sequential / Parallel / ParallelBounded）。可绑定到 UI 设置。</summary>
    public StageExecutionMode BuildExecutionMode
    {
        get => _buildExecutionMode;
        set { if (SetField(ref _buildExecutionMode, value)) SaveSettings(); }
    }

    /// <summary>当 <see cref="BuildExecutionMode"/> 为 ParallelBounded 时的最大并发数，默认 4。</summary>
    public int BuildMaxParallelism
    {
        get => _buildMaxParallelism;
        set { if (SetField(ref _buildMaxParallelism, value > 0 ? value : 1)) SaveSettings(); }
    }

    /// <summary>Git Pull 阶段的节点执行模式，默认并行（多仓库同时拉取）。</summary>
    public StageExecutionMode GitExecutionMode
    {
        get => _gitExecutionMode;
        set { if (SetField(ref _gitExecutionMode, value)) SaveSettings(); }
    }

    /// <summary>当 <see cref="GitExecutionMode"/> 为 ParallelBounded 时的最大并发数，默认 4。</summary>
    public int GitMaxParallelism
    {
        get => _gitMaxParallelism;
        set { if (SetField(ref _gitMaxParallelism, value > 0 ? value : 1)) SaveSettings(); }
    }

    /// <summary>
    /// 程序化 Git Pull / Fetch 的超时秒数；<c>0</c> = 不超时（默认，保持历史行为）。
    /// 单次操作也可以用工具栏的 Cancel 打断。
    /// </summary>
    public int GitTimeoutSeconds
    {
        get => _gitTimeoutSeconds;
        set
        {
            var clamped = Math.Clamp(value, 0, 3600);
            if (SetField(ref _gitTimeoutSeconds, clamped)) SaveSettings();
        }
    }

    /// <summary>
    /// 主窗口程序化构建（MSBuild）的超时秒数；0 = 不超时（默认，避免长时间构建被 300s 误杀）。
    /// 节点编排里的 MSBuild 节点使用各自节点配置，不受此项影响。
    /// </summary>
    public int BuildTimeoutSeconds
    {
        get => _buildTimeoutSeconds;
        set
        {
            var clamped = Math.Clamp(value, 0, 3600);
            if (SetField(ref _buildTimeoutSeconds, clamped)) SaveSettings();
        }
    }

    /// <summary>可选：供 UI 绑定的执行模式枚举列表。</summary>
    public IReadOnlyList<StageExecutionMode> AvailableExecutionModes { get; } =
        [StageExecutionMode.Sequential, StageExecutionMode.Parallel, StageExecutionMode.ParallelBounded];

    public ProjectItem? SelectedProject
    {
        get => _selectedProject;
        set
        {
            if (ReferenceEquals(_selectedProject, value)) return;

            if (_inspectorEditor is { IsDirty: true } &&
                !ReferenceEquals(value, _inspectorEditor.Project) &&
                !ConfirmDiscardInspectorEdits())
            {
                // 绑定已经把 ListView 的选中项改掉了；通知回旧值，让界面与 ViewModel 保持一致。
                OnPropertyChanged();
                return;
            }

            if (_inspectorEditor is { IsDirty: true })
                _inspectorEditor.Cancel();

            _selectedProject = value;
            OnPropertyChanged();
            SyncVersionSelectedRepo();
            RebuildInspectorEditor();
        }
    }

    /// <summary>是否展开右侧的内联工程详情面板（不阻塞主窗口其他操作）。</summary>
    public bool IsProjectInspectorOpen
    {
        get => _isProjectInspectorOpen;
        set
        {
            if (_isProjectInspectorOpen == value) return;
            if (!value && !ConfirmDiscardInspectorEdits())
            {
                OnPropertyChanged();
                return;
            }

            _isProjectInspectorOpen = value;
            OnPropertyChanged();
            if (!value && _inspectorEditor is { IsDirty: true })
                _inspectorEditor.Cancel();
            RebuildInspectorEditor();
        }
    }

    /// <summary>右侧完整编辑器的当前编辑会话；未打开或未选工程时为 null。</summary>
    public ProjectInspectorViewModel? InspectorEditor
    {
        get => _inspectorEditor;
        private set
        {
            if (ReferenceEquals(_inspectorEditor, value)) return;
            _inspectorEditor = value;
            OnPropertyChanged();
        }
    }

    /// <summary>测试/宿主可注入未保存修改的确认逻辑；为空时使用 Fluent 对话框。</summary>
    internal Func<bool>? ConfirmInspectorDiscard { get; set; }

    public bool IsBuilding
    {
        get => _isBuilding;
        set
        {
            if (!SetField(ref _isBuilding, value)) return;
            OnPropertyChanged(nameof(IsOperationRunning));
            OnPropertyChanged(nameof(WindowTitle));
            NotifyNextAction();
        }
    }

    public bool IsGitRunning
    {
        get => _isGitRunning;
        set
        {
            if (!SetField(ref _isGitRunning, value)) return;
            OnPropertyChanged(nameof(IsOperationRunning));
            OnPropertyChanged(nameof(WindowTitle));
            NotifyNextAction();
        }
    }

    public bool IsOperationRunning => IsBuilding || IsGitRunning;

    /// <summary>构建 / Git / 版本页批量操作任意一个在跑时，都不应再启动会互相干扰的命令。</summary>
    private bool IsAnyOperationRunning => IsOperationRunning || VersionVM?.IsRunning == true;

    /// <summary>是否有任务在运行（供窗口关闭确认等 UI 判断）。</summary>
    public bool IsBusy => IsAnyOperationRunning;

    /// <summary>
    /// 退出前等待在途任务结束（取消后续体里才会 Kill 子进程）。
    /// 返回是否在超时内变为空闲。
    /// </summary>
    public bool WaitForIdle(TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (IsBusy && Environment.TickCount64 < deadline)
            Thread.Sleep(50);

        return !IsBusy;
    }

    /// <summary>节点类型目录（测试/诊断用；UI 通过工具箱与节点类型间接消费）。</summary>
    internal NodeTypeCatalog NodeTypes => _nodeTypes;

    // ── 工作区 ──────────────────────────────────────────────────────────────

    /// <summary>
    /// 当前工作区。绑定到工具栏下拉；赋值即切换（运行中赋值会被拒绝并回退显示）。
    /// </summary>
    public WorkspaceInfo? CurrentWorkspace
    {
        get => _currentWorkspace;
        set
        {
            if (value == null || value.Equals(_currentWorkspace)) return;

            if (!TrySwitchWorkspace(value))
                OnPropertyChanged();   // 切换被拒绝：把下拉框恢复成实际值
        }
    }

    /// <summary>窗口标题跟随工作区名称。</summary>
    public string WindowTitle => _currentWorkspace == null
        ? "RepoForge — Multi-Project Build Manager"
        : $"RepoForge — {_currentWorkspace.Name}" + (IsOperationRunning ? "  ·  运行中" : "");

    /// <summary>「打开工作区目录」按钮的提示（直接显示真实路径，省得用户去翻 LocalAppData）。</summary>
    public string WorkspaceFolderToolTip => _currentWorkspace == null
        ? "在资源管理器中打开工作区目录"
        : $"在资源管理器中打开：{_currentWorkspace.Directory}";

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
    public ICommand CancelBuildCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand DeselectAllCommand { get; }
    public ICommand InvertSelectionCommand { get; }
    public ICommand SetAllBuildCommand { get; }
    public ICommand SetAllRebuildCommand { get; }
    public ICommand ClearOutputCommand { get; }
    public ICommand SaveOutputCommand { get; }
    public ICommand GitPullCommand { get; }
    public ICommand GitFetchCommand { get; }
    public ICommand ClearSummaryCommand { get; }
    public ICommand OpenAboutCommand { get; }
    public ICommand OpenRunHistoryCommand { get; }
    public ICommand OpenPipelineEditorCommand { get; }
    public ICommand RunTemplateCommand { get; }
    public ICommand DismissToastCommand { get; }
    public ICommand ClearProblemsCommand { get; }
    public ICommand OpenProjectDetailCommand { get; }
    public ICommand CloseProjectInspectorCommand { get; }
    public ICommand ClearProjectFilterCommand { get; }
    public ICommand NextActionPrimaryCommand { get; }
    public ICommand NextActionSecondaryCommand { get; }

    /// <summary>「下一步」卡片请求宿主切到问题/输出页。</summary>
    public event Action? ShowProblemsRequested;
    public event Action? ShowOutputRequested;

    /// <summary>
    /// 一次运行结束且成功/失败计数已落定后触发一次（Build / Template / Git 三条路径统一）。
    /// 取消也走这里（<see cref="RunOutcome.Cancelled"/>）；运行以异常中断时不触发。
    /// </summary>
    public event Action<RunFinishedResult>? RunFinished;

    /// <summary>最近一次运行的结果快照；新一次运行开始时复位为 <c>null</c>。</summary>
    public RunFinishedResult? LastRunResult
    {
        get => _lastRunResult;
        private set
        {
            if (ReferenceEquals(_lastRunResult, value)) return;
            _lastRunResult = value;
            OnPropertyChanged();
        }
    }
    public ICommand NewWorkspaceCommand { get; }
    public ICommand RenameWorkspaceCommand { get; }
    public ICommand DeleteWorkspaceCommand { get; }
    public ICommand OpenWorkspaceFolderCommand { get; }
    public ICommand RefreshWorkspacesCommand { get; }

    /// <summary>
    /// Optional callback invoked before Build, Rebuild, or Run Scripts executes.
    /// Return <c>false</c> to abort.
    /// </summary>
    public Func<OperationConfirmArgs, bool>? ConfirmOperation { get; set; }

    public MainViewModel() : this(new WorkspaceService()) { }

    /// <summary>可注入工作区服务（测试用：根目录指向临时目录）。</summary>
    internal MainViewModel(WorkspaceService workspaceService, IThemeService? themeService = null)
    {
        _workspaceService = workspaceService;
        _themeService = themeService ?? new ThemeService();

        // 工作区先于一切数据访问解析：首次运行会把旧版（程序目录）配置迁移到默认工作区
        var startupWorkspace = _workspaceService.ResolveStartupWorkspace();
        var listedWorkspaces = _workspaceService.List();
        // 用列表里的**同一个实例**作为当前项，避免下拉框因引用不同而显示为空
        _currentWorkspace = listedWorkspaces.FirstOrDefault(w => w.Equals(startupWorkspace)) ?? startupWorkspace;
        _configService = new ProjectConfigService(_currentWorkspace.Directory);
        _runHistory = new RunHistoryService(_currentWorkspace.RunHistoryPath);

        foreach (var ws in listedWorkspaces)
            Workspaces.Add(ws);
        if (!Workspaces.Any(w => w.Equals(_currentWorkspace)))
            Workspaces.Add(_currentWorkspace);   // 工作区根不可写时的降级工作区不在列表里

        // 插件系统由应用级宿主统一加载：主窗口与编辑器共用同一份加载器与类型目录，
        // 外部 DLL 不会被加载两次，"加插件"也只需改 PluginHost 一处。
        _pluginLoader = PluginHost.Shared.Loader;
        _nodeTypes = PluginHost.Shared.NodeTypes;
        _pipelineExecutor = new PipelineExecutor(_summaryProjector);
        _runCoordinator = new RunCoordinator
        {
            Started = OnRunStarted,
            Finished = OnRunFinished,
            StatusChanged = OnRunStatusChanged,
            Tick = OnRunTick
        };

        // 加载持久化设置（在属性和命令初始化之后、LoadProjects 之前）
        _suppressSettingsSave = true;
        ApplySettingsFrom(_configService.LoadSettings(), notify: false);
        _suppressSettingsSave = false;

        // 启动时应用已保存主题：此处 MainWindow 尚未创建，Loaded 类处理器会在首帧渲染前
        // 把主题套到主窗口上；换工作区时 ApplySettingsFrom 会重新应用该工作区的主题。
        _themeService.Apply(_themeMode);

        OpenProjectManagerCommand = new RelayCommand(OpenProjectManager, () => !IsAnyOperationRunning);
        BuildCommand    = new AsyncRelayCommand(() => BuildAsync(), () => !IsAnyOperationRunning && Projects.Count > 0);
        CancelBuildCommand = new RelayCommand(CancelBuild, () => IsBuilding || IsGitRunning);
        SelectAllCommand       = new RelayCommand(() => SetSelectionForAll(_ => true));
        DeselectAllCommand     = new RelayCommand(() => SetSelectionForAll(_ => false));
        InvertSelectionCommand = new RelayCommand(() => SetSelectionForAll(p => !p.IsSelected));
        SetAllBuildCommand     = new RelayCommand(() => SetBuildFlagForAll(p => p.DoBuild = true));
        SetAllRebuildCommand   = new RelayCommand(() => SetBuildFlagForAll(p => p.DoRebuild = true));
        ClearOutputCommand = new RelayCommand(ClearOutput, () => OutputLines.Count > 0);
        SaveOutputCommand = new RelayCommand(SaveOutputToFile, () => OutputLines.Count > 0);
        ClearSummaryCommand = new RelayCommand(ClearSummaries, () => SummaryEntries.Count > 0);
        OpenAboutCommand = new RelayCommand(OpenAbout);
        OpenRunHistoryCommand = new RelayCommand(OpenRunHistory);
        OpenPipelineEditorCommand = new RelayCommand(OpenPipelineEditor);
        RunTemplateCommand = new AsyncRelayCommand(RunTemplateAsync, () => !IsAnyOperationRunning);
        DismissToastCommand = new RelayCommand(DismissToast);
        ClearProblemsCommand = new RelayCommand(ClearProblems);
        OpenProjectDetailCommand = new RelayCommand(OpenProjectDetail, () => SelectedProject != null);
        CloseProjectInspectorCommand = new RelayCommand(() => IsProjectInspectorOpen = false);
        ClearProjectFilterCommand = new RelayCommand(() =>
        {
            ProjectFilter = string.Empty;
            OnPropertyChanged(nameof(FilteredProjectsSummary));
        });
        Projects.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(SelectionSummary));
            OnPropertyChanged(nameof(FilteredProjectsSummary));
            OnPropertyChanged(nameof(HasProjects));
            NotifyNextAction();
        };
        NextActionPrimaryCommand = new RelayCommand(ExecuteNextAction);
        NextActionSecondaryCommand = new RelayCommand(ExecuteNextActionSecondary);
        NewWorkspaceCommand = new RelayCommand(NewWorkspace, () => CanChangeWorkspace);
        RenameWorkspaceCommand = new RelayCommand(RenameWorkspace,
            () => CanChangeWorkspace && CurrentWorkspace != null);
        DeleteWorkspaceCommand = new RelayCommand(DeleteCurrentWorkspace,
            () => CanChangeWorkspace && Workspaces.Count > 1);
        OpenWorkspaceFolderCommand = new RelayCommand(OpenWorkspaceFolder,
            () => CurrentWorkspace != null);
        RefreshWorkspacesCommand = new RelayCommand(RefreshWorkspaceList, () => CanChangeWorkspace);
        GitPullCommand         = new AsyncRelayCommand(GitPullAsync,
                () => !IsAnyOperationRunning && Projects.Count > 0);
        GitFetchCommand        = new AsyncRelayCommand(GitFetchAsync,
                () => !IsAnyOperationRunning && Projects.Count > 0);
        BindingOperations.EnableCollectionSynchronization(OutputLines, _outputLinesLock);
        BindingOperations.EnableCollectionSynchronization(Problems, _outputLinesLock);
        LoadProjects();
    }

    private void OpenAbout()
    {
        var win = new AboutWindow(_pluginLoader.Plugins) { Owner = Application.Current.MainWindow };
        win.ShowDialog();
    }

    private void OpenRunHistory()
    {
        var win = new RunHistoryWindow(_runHistory)
        {
            Owner = Application.Current.MainWindow,
            Title = _currentWorkspace == null
                ? "运行历史"
                : $"运行历史 — {_currentWorkspace.Name}"
        };
        win.ShowDialog();
    }

    private void OpenPipelineEditor()
    {
        var win = new PipelineWindow(_currentWorkspace?.TemplatesDirectory)
        {
            Owner = Application.Current.MainWindow
        };
        // 非模态：编辑器打开时仍可观察主窗口的运行/日志
        win.Show();
    }

    // ── 运行模板（主窗口入口） ──────────────────────────────────────────────

    private async Task RunTemplateAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "运行流水线模板",
            Filter = "流水线模板 (*.pipeline.json)|*.pipeline.json|所有文件 (*.*)|*.*",
            DefaultExt = ".pipeline.json",
            InitialDirectory = _currentWorkspace != null && System.IO.Directory.Exists(_currentWorkspace.TemplatesDirectory)
                ? _currentWorkspace.TemplatesDirectory
                : string.Empty
        };
        if (dlg.ShowDialog() != true) return;

        await RunTemplateFileAsync(dlg.FileName);
    }

    /// <summary>
    /// 载入一个 <c>*.pipeline.json</c> 并直接执行——与编辑器「Run Pipeline」等价，
    /// 但运行时上下文用主窗口的活对象（工程集合 / 分项目输出 / 版本仓库）。
    /// 返回整条流水线是否全部成功。
    /// </summary>
    internal async Task<bool> RunTemplateFileAsync(string filePath)
    {
        if (IsOperationRunning)
        {
            AppendOutput("[WARN] 有任务正在运行，无法再运行模板。");
            return false;
        }

        PipelineCanvasViewModel canvas;
        try
        {
            canvas = new PipelineCanvasViewModel();
            canvas.SetNodeTypes(_nodeTypes);
            canvas.DeserializeFromJson(System.IO.File.ReadAllText(filePath));
        }
        catch (Exception ex)
        {
            AppendOutput($"[ERROR] 模板载入失败：{ex.Message}");
            return false;
        }

        var stages = canvas.TopologicalStages(out var unordered);
        if (unordered.Count > 0)
        {
            AppendOutput($"[ERROR] 模板存在循环依赖，涉及 {unordered.Count} 个节点："
                         + string.Join("、", unordered.Select(n => n.DisplayName)));
            return false;
        }
        if (stages.Count == 0)
        {
            AppendOutput("[INFO] 模板没有任何节点。");
            return false;
        }

        var context = TemplateContext();
        var pipelineStages = new List<PipelineStage>();
        foreach (var stageNodes in stages)
        {
            var nodes = new List<IPipelineNode>();
            foreach (var model in stageNodes)
            {
                var error = model.Validate();
                if (error != null)
                {
                    AppendOutput($"[SKIP] {model.DisplayName} — {error}");
                    continue;
                }

                var config = model.Config;
                var type = config == null ? null : _nodeTypes.Get(config.NodeTypeId);
                if (config == null || type == null)
                {
                    AppendOutput($"[SKIP] {model.DisplayName} — 节点缺少配置或类型未注册（插件未加载？）");
                    continue;
                }

                nodes.Add(type.CreateNode(config, context));
            }

            if (nodes.Count > 0)
                pipelineStages.Add(new PipelineStage($"Stage {pipelineStages.Count + 1}", nodes)
                {
                    ExecutionMode = canvas.ExecutionMode,
                    MaxParallelism = canvas.MaxParallelism,
                    ContinueOnFailure = canvas.ContinueOnFailure
                });
        }

        if (pipelineStages.Count == 0)
        {
            AppendOutput("[WARN] 模板里没有可执行节点（检查必填参数）。");
            return false;
        }

        var name = System.IO.Path.GetFileNameWithoutExtension(filePath);
        var startedAt = DateTime.Now;
        lock (_outputLinesLock) OutputLines.Clear();
        ClearSummaries();
        AppendHeading($"Template · {System.IO.Path.GetFileName(filePath)}  ·  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var definition = new PipelineDefinition($"Template: {name}", pipelineStages);
        var result = await _runCoordinator.RunAsync(
            RunKind.Template,
            "正在运行模板",
            token => _pipelineExecutor.RunAsync(definition, AppendOutput, token));

        AppendOutput(new string('─', 60));
        AppendOutput(result.Succeeded ? "✔  Template complete." : "✘  Template finished with failures.");
        ShowToast(result.Succeeded ? $"模板完成：{name}" : $"模板失败：{name}");
        CompleteRunSummary(result.Succeeded ? 1 : 0, result.Succeeded ? 0 : 1, result.Cancelled);
        AppendRunHistory($"Template: {name}", startedAt, [],
            result.Cancelled ? "Cancelled" : result.Succeeded ? "Success" : "Failed");
        return result.Succeeded;
    }

    /// <summary>
    /// 模板运行时的建节点上下文：注入活工程对象与分项目输出，
    /// 但**不**设置 OnProjectStatus —— 同一个回调无法同时正确映射 Build 与 Git 状态。
    /// </summary>
    private NodeCreationContext TemplateContext() => new()
    {
        OnOutput = AppendOutput,
        OnProjectBuildOutput = AppendProjectBuildOutput,
        OnProjectScriptOutput = AppendProjectScriptOutput,
        OnProjectGitOutput = AppendProjectGitOutput,
        Projects = [.. Projects],
        Repos = VersionVM?.Repos.Select(r => r.Info).ToList() ?? []
    };

    // ── 工作区管理 ──────────────────────────────────────────────────────────

    private void ApplySettingsFrom(AppSettings settings, bool notify)
    {
        _buildExecutionMode  = settings.BuildExecutionMode;
        _buildMaxParallelism = settings.BuildMaxParallelism;
        _gitExecutionMode    = settings.GitExecutionMode;
        _gitMaxParallelism   = settings.GitMaxParallelism;
        _gitTimeoutSeconds   = Math.Clamp(settings.GitTimeoutSeconds, 0, 3600);
        _buildTimeoutSeconds = Math.Clamp(settings.BuildTimeoutSeconds, 0, 3600);
        _autoMigrateDuplicateNames = settings.AutoMigrateDuplicateProjectNames;
        _confirmBeforeRun = settings.ConfirmBeforeRun;
        _notifyOnRunComplete = settings.NotifyOnRunComplete;
        _expandProjectDetails = settings.ExpandProjectDetails;
        _expandBottomPanel = settings.ExpandBottomPanel;
        _themeMode = ThemeModes.Normalize(settings.ThemeMode);
        // 历史设置里可能存了 null（旧版本的 Clear() 回写缺陷造成）—— 必须兜底，否则整个下拉会失去选中项
        _globalConfiguration = string.IsNullOrWhiteSpace(settings.GlobalConfiguration)
            ? "Debug"
            : settings.GlobalConfiguration;

        if (!notify) return;
        OnPropertyChanged(nameof(BuildExecutionMode));
        OnPropertyChanged(nameof(BuildMaxParallelism));
        OnPropertyChanged(nameof(GitExecutionMode));
        OnPropertyChanged(nameof(GitMaxParallelism));
        OnPropertyChanged(nameof(GitTimeoutSeconds));
        OnPropertyChanged(nameof(BuildTimeoutSeconds));
        OnPropertyChanged(nameof(ConfirmBeforeRun));
        OnPropertyChanged(nameof(NotifyOnRunComplete));
        OnPropertyChanged(nameof(ExpandProjectDetails));
        OnPropertyChanged(nameof(IsBottomPanelExpanded));
        OnPropertyChanged(nameof(ThemeMode));
        OnPropertyChanged(nameof(GlobalConfiguration));

        // 工作区切换时 settings.json 里的主题可能不同：立即应用，而不是等下次重启。
        _themeService.Apply(_themeMode);
    }

    /// <summary>切换工作区；运行中被拒绝并返回 <c>false</c>（调用方据此回退 UI 选中项）。</summary>
    internal bool TrySwitchWorkspace(WorkspaceInfo target)
    {
        if (!CanChangeWorkspace)
        {
            AppendOutput("[WARN] 有任务正在运行，已取消切换工作区；请先取消或等待完成。");
            return false;
        }

        if (_inspectorEditor is { IsDirty: true } && !ConfirmDiscardInspectorEdits())
        {
            AppendOutput("[WARN] 工程详情有未保存的修改，已取消切换工作区。");
            return false;
        }
        if (_inspectorEditor is { IsDirty: true })
            _inspectorEditor.Cancel();

        ApplyWorkspace(target);
        return true;
    }

    private void ApplyWorkspace(WorkspaceInfo target)
    {
        if (target.Equals(_currentWorkspace)) return;

        TearDownWorkspace();

        // 上一个工作区可能有尚未落盘的历史（防抖写盘），切换前先写完
        _runHistory.Flush();

        _currentWorkspace = target;
        _configService = new ProjectConfigService(target.Directory);
        _runHistory = new RunHistoryService(target.RunHistoryPath);
        try
        {
            System.IO.Directory.CreateDirectory(target.Directory);
            System.IO.Directory.CreateDirectory(target.TemplatesDirectory);
        }
        catch
        {
            // 目录不可建时保持可用，具体保存在各自动作里报错
        }
        _workspaceService.SetLastWorkspaceId(target.Id);

        _suppressSettingsSave = true;
        ApplySettingsFrom(_configService.LoadSettings(), notify: true);
        _suppressSettingsSave = false;

        OnPropertyChanged(nameof(CurrentWorkspace));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(WorkspaceFolderToolTip));

        LoadProjects();
        AppendOutput($"工作区：{target.Name}  ·  {target.Directory}");
        if (IsVersionTabActive) _ = LoadVersionDataAsync();
    }

    /// <summary>清空与上一个工作区相关的内存状态（不碰磁盘）。</summary>
    private void TearDownWorkspace()
    {
        _runCoordinator.Cancel();
        IsBuilding = false;
        IsGitRunning = false;

        foreach (var window in _openDetailWindows.Values.ToList())
        {
            try { window.Close(); } catch { /* 窗口可能已在关闭中 */ }
        }
        _openDetailWindows.Clear();
        _projectDetails.Clear();

        VersionVM = null;          // 先解绑项目上的选择事件，再清空项目集合
        Projects.Clear();
        SelectedProject = null;
        _lastLoadedProjectNames = null;
        _versionLoadGeneration++;  // 在途的版本数据加载结果作废
        _lastRunCompleted = false;
        _lastRunCancelled = false;
        _lastRunSucceededCount = 0;
        _lastRunFailedCount = 0;
        NotifyNextAction();

        lock (_outputLinesLock) OutputLines.Clear();
        ClearSummaries();
    }

    internal WorkspaceInfo AddWorkspace(string name)
    {
        var workspace = _workspaceService.Create(name);
        Workspaces.Add(workspace);
        ApplyWorkspace(workspace);
        return workspace;
    }

    internal bool RenameCurrentWorkspace(string name)
    {
        if (_currentWorkspace == null) return false;
        if (!_workspaceService.Rename(_currentWorkspace.Id, name)) return false;

        _currentWorkspace.Name = name.Trim();
        OnPropertyChanged(nameof(WindowTitle));
        return true;
    }

    /// <summary>删除工作区：先切走再删目录，至少保留一个。</summary>
    internal bool DeleteWorkspace(string id)
    {
        if (Workspaces.Count <= 1) return false;

        var target = Workspaces.FirstOrDefault(w =>
            string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));
        if (target == null) return false;

        if (target.Equals(_currentWorkspace))
        {
            var next = Workspaces.First(w => !w.Equals(target));
            ApplyWorkspace(next);
        }

        if (!_workspaceService.Delete(id)) return false;

        Workspaces.Remove(target);
        return true;
    }

    /// <summary>运行中（含版本页的操作）不允许切换 / 新建 / 删除工作区。</summary>
    private bool CanChangeWorkspace => !IsAnyOperationRunning;

    /// <summary>批量切换勾选：期间不逐项落盘，结束后只写一次 projects.json。</summary>
    private void SetSelectionForAll(Func<ProjectItem, bool> selector)
    {
        _suppressProjectSave = true;
        try
        {
            foreach (var project in Projects)
                project.IsSelected = selector(project);
        }
        finally
        {
            _suppressProjectSave = false;
        }

        SaveProjects();
    }

    /// <summary>批量设置 Build/Rebuild：期间不逐项落盘，结束后只写一次。</summary>
    private void SetBuildFlagForAll(Action<ProjectItem> apply)
    {
        _suppressProjectSave = true;
        try
        {
            foreach (var project in Projects.Where(p => !p.GitOnly))
                apply(project);
        }
        finally
        {
            _suppressProjectSave = false;
        }

        SaveProjects();
    }

    /// <summary>
    /// 重新扫描工作区目录（例如用户手工拷贝了一个工作区进来）。
    /// 当前工作区按 Id 重新匹配列表里的实例，保持下拉选中项不变。
    /// </summary>
    internal void RefreshWorkspaceList()
    {
        var currentId = _currentWorkspace?.Id;
        var listed = _workspaceService.List();

        Workspaces.Clear();
        foreach (var workspace in listed)
            Workspaces.Add(workspace);

        var match = Workspaces.FirstOrDefault(w =>
            string.Equals(w.Id, currentId, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            // 同一目录，数据路径不变；只换成列表里的实例，让下拉框与显示名保持一致
            _currentWorkspace = match;
            OnPropertyChanged(nameof(CurrentWorkspace));
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(WorkspaceFolderToolTip));
        }
        else if (_currentWorkspace != null)
        {
            // 当前工作区已不在磁盘上：保留它（数据还在内存里），否则下拉框会空掉
            Workspaces.Add(_currentWorkspace);
            OnPropertyChanged(nameof(CurrentWorkspace));
            AppendOutput($"[WARN] 当前工作区「{_currentWorkspace.Name}」的目录已不存在。");
        }

        AppendOutput($"已刷新工作区列表（{Workspaces.Count} 个）。");
    }

    private void OpenWorkspaceFolder()
    {
        var dir = _currentWorkspace?.Directory;
        if (string.IsNullOrWhiteSpace(dir)) return;

        try
        {
            System.IO.Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppendOutput($"[WARN] 无法打开工作区目录：{ex.Message}");
        }
    }

    private void NewWorkspace()
    {
        if (IsOperationRunning)
        {
            AppendOutput("[WARN] 有任务正在运行，无法新建工作区。");
            return;
        }

        var dlg = new WorkspaceNameWindow("新建工作区", $"工作区 {Workspaces.Count + 1}")
        {
            Owner = Application.Current?.MainWindow
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.ResultName)) return;

        try
        {
            var workspace = AddWorkspace(dlg.ResultName!);
            AppendOutput($"已创建工作区「{workspace.Name}」：{workspace.Directory}");
        }
        catch (Exception ex)
        {
            // 目录不可写 / 名称非法等：给出可见错误，而不是冒到全局未处理异常框
            AppendOutput($"[ERROR] 新建工作区失败：{ex.Message}");
        }
    }

    private void RenameWorkspace()
    {
        if (CurrentWorkspace == null || IsOperationRunning) return;

        var dlg = new WorkspaceNameWindow("重命名工作区", CurrentWorkspace.Name)
        {
            Owner = Application.Current?.MainWindow
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.ResultName)) return;

        if (RenameCurrentWorkspace(dlg.ResultName!))
            AppendOutput($"工作区已重命名为「{CurrentWorkspace?.Name}」。");
        else
            AppendOutput("[ERROR] 重命名工作区失败（描述文件不可写）。");
    }

    private void DeleteCurrentWorkspace()
    {
        if (CurrentWorkspace == null || IsOperationRunning) return;

        if (Workspaces.Count <= 1)
        {
            AppendOutput("[WARN] 至少保留一个工作区。");
            return;
        }

        var name = CurrentWorkspace.Name;
        var confirmed = AppMessageBox.Show(
            Application.Current?.MainWindow,
            $"将删除工作区「{name}」的全部数据：\n\n{CurrentWorkspace.Directory}\n\n" +
            "包括工程列表、应用设置、模板目录与运行历史。此操作不可撤销。",
            "删除工作区",
            AppMessageSeverity.Warning,
            AppMessageButtons.YesNo);
        if (confirmed != AppMessageResult.Primary) return;

        if (DeleteWorkspace(CurrentWorkspace.Id))
            AppendOutput($"已删除工作区「{name}」。");
        else
            AppendOutput($"[ERROR] 删除工作区「{name}」失败（目录被占用或不可写）。");
    }

    private void SaveOutputToFile()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存构建输出",
            Filter = "日志文件 (*.log)|*.log|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            FileName = $"repoforge-output-{DateTime.Now:yyyyMMdd-HHmmss}.log",
            DefaultExt = ".log"
        };
        if (dlg.ShowDialog() != true) return;

        var lines = OutputLines.Select(l => l.Text).ToArray();
        System.IO.File.WriteAllLines(dlg.FileName, lines, System.Text.Encoding.UTF8);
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
        if (vm.LastError != null) AppendOutput($"[WARN] {vm.LastError}");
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
            _projectDetails[item] = detailVM;
            Projects.Add(item);
        }
        SelectedProject = Projects.FirstOrDefault();
        RefreshGlobalConfigurations();
        SaveProjects();

        // 工程集合变了：让版本页失效并按需重载，避免继续显示已删除的仓库
        _lastLoadedProjectNames = null;
        VersionVM = null;
        if (IsVersionTabActive) _ = LoadVersionDataAsync();
    }

    /// <summary>版本页加载的代际号：切换工作区/新请求会让旧结果失效。</summary>
    private int _versionLoadGeneration;

    private async Task LoadVersionDataAsync()
    {
        var selected = Projects.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0) return;

        var selectedNames = selected.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (VersionVM != null && selectedNames.SetEquals(_lastLoadedProjectNames ?? []))
            return;

        var generation = ++_versionLoadGeneration;
        var workspaceId = _currentWorkspace?.Id;

        List<RepoVersionInfo> repos;
        try
        {
            repos = await Task.Run(() =>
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
        }
        catch (Exception ex)
        {
            // 目录被删/无权限时不能让异常变成未观察异常：明确报错并允许下次重试
            if (generation != _versionLoadGeneration) return;
            AppendOutput($"[ERROR] 版本数据加载失败：{ex.Message}");
            _lastLoadedProjectNames = null;
            return;
        }

        // 加载期间可能已经切了工作区或发起了更新的请求：旧结果必须丢弃
        if (generation != _versionLoadGeneration) return;
        if (!string.Equals(workspaceId, _currentWorkspace?.Id, StringComparison.OrdinalIgnoreCase)) return;

        _lastLoadedProjectNames = selectedNames;
        VersionVM = new VersionManagerViewModel(repos);
    }

    private async Task BuildAsync()
    {
        var allSelected = Projects.Where(p => p.IsSelected).ToList();
        BuildPlan plan;
        try
        {
            plan = BuildPlanner.Create(Projects, allSelected);
        }
        catch (InvalidOperationException ex)
        {
            AppendOutput($"[ERROR] {ex.Message}");
            return;
        }

        var toBuild = plan.ToBuild;
        var ordered = plan.Ordered;
        var scriptsOnly = plan.ScriptsOnly;
        // 所有需要跑「构建后脚本」的项目：既包含只跑脚本的项目，也包含**既构建又配了脚本**的项目。
        var scriptProjects = plan.ScriptProjects;

        if (toBuild.Count == 0 && scriptProjects.Count == 0)
        {
            AppendOutput("No projects selected for build or scripts.");
            return;
        }

        if (_confirmBeforeRun && ConfirmOperation != null)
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
                return new OperationConfirmRow(p.Name, "仅脚本", string.Join(", ", scripts));
            });
            var allRows = buildRows.Concat(scriptRows).ToArray();
            var desc = ordered.Count > 0
                ? $"{ordered.Count} 个项目将构建/重新构建" +
                  (scriptsOnly.Count > 0 ? $"，另有 {scriptsOnly.Count} 个仅运行脚本：" : "，顺序如下：")
                : $"{scriptsOnly.Count} 个项目将仅运行脚本：";
            if (!ConfirmOperation(new OperationConfirmArgs(
                    "确认运行",
                    desc, "项目", "配置", allRows, "构建后脚本")))
                return;
        }

        var startedAt = DateTime.Now;
        lock (_outputLinesLock) OutputLines.Clear();
        ClearSummaries();
        AppendHeading($"Build  ·  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        foreach (var p in ordered) p.BuildOutputLines.Clear();
        foreach (var p in scriptProjects) p.ScriptOutputLines.Clear();
        foreach (var p in Projects) p.BuildStatus = BuildStatus.Idle;
        foreach (var p in Projects.Where(p => p.IsSelected && p.GitOnly))
            p.BuildStatus = BuildStatus.Skipped;

        // 构建阶段列表
        var buildNodeType = _nodeTypes.Get(MSBuildNodeType.TypeId)
            ?? throw new InvalidOperationException($"节点类型 '{MSBuildNodeType.TypeId}' 未注册。");
        var scriptNodeType = _nodeTypes.Get(ScriptNodeType.TypeId)
            ?? throw new InvalidOperationException($"节点类型 '{ScriptNodeType.TypeId}' 未注册。");
        var buildContext = new NodeCreationContext
        {
            OnOutput = AppendOutput,
            OnProjectBuildOutput = AppendProjectBuildOutput,
            OnProjectScriptOutput = AppendProjectScriptOutput,
            // 脚本节点用这个回调上报项目级状态；缺了它，"只跑脚本"的项目在收尾统计里永远是 0
            OnProjectStatus = BuildPlanner.ApplyBuildStatus,
            Projects = [.. Projects]
        };

        var stages = new List<PipelineStage>();

        if (ordered.Count > 0)
        {
            var waves = plan.Waves;

            if (waves.Count == 1)
            {
                AppendOutput($"Build order: {string.Join(" → ", ordered.Select(p => p.Name))}");
            }
            else
            {
                AppendOutput($"Build waves ({waves.Count}):");
                for (int i = 0; i < waves.Count; i++)
                    AppendOutput($"  Wave {i + 1}: {string.Join(", ", waves[i].Select(p => p.Name))}");
            }
            if (scriptsOnly.Count > 0)
                AppendOutput($"Scripts only: {string.Join(", ", scriptsOnly.Select(p => p.Name))}");
            AppendOutput(new string('─', 60));

            for (int wi = 0; wi < waves.Count; wi++)
            {
                var wave = waves[wi];
                var stageName = waves.Count == 1 ? "Build" : $"Build Wave {wi + 1}";
                var buildNodes = wave.Select(p => buildNodeType.CreateNode(BuildConfigFor(p), buildContext));
                stages.Add(new PipelineStage(stageName, buildNodes)
                {
                    ExecutionMode  = BuildExecutionMode,
                    MaxParallelism = BuildMaxParallelism
                });
            }
        }

        if (scriptProjects.Count > 0)
        {
            var scriptNode = scriptNodeType.CreateNode(new ScriptNodeConfig
            {
                NodeTypeId = ScriptNodeType.TypeId,
                ProjectPaths = [.. scriptProjects.Select(p => p.FilePath)]
            }, buildContext);
            stages.Add(new PipelineStage("Scripts", [scriptNode]));
        }

        if (scriptProjects.Count > 0)
            AppendOutput($"Post-build scripts: {string.Join(", ", scriptProjects.Select(p => p.Name))}");

        var definition = new PipelineDefinition(ordered.Count > 0 ? "Run" : "Script Run", stages);

        var result = await _runCoordinator.RunAsync(
            RunKind.Build,
            "正在构建",
            token => _pipelineExecutor.RunAsync(definition, AppendOutput, token));

        AppendOutput(new string('─', 60));
        int succeeded = ordered.Count(p => p.BuildStatus == BuildStatus.Success)
                      + scriptsOnly.Count(p => p.BuildStatus == BuildStatus.Success);
        int failed    = ordered.Count(p => p.BuildStatus == BuildStatus.Failed)
                      + scriptsOnly.Count(p => p.BuildStatus == BuildStatus.Failed);
        var cancelled = result.Cancelled;
        var label2 = ordered.Count > 0 ? "Run" : "Script run";
        AppendOutput(cancelled
            ? $"{label2} cancelled — {succeeded} succeeded, {failed} failed."
            : $"{label2} complete — {succeeded} succeeded, {failed} failed.");
        ShowToast(cancelled
            ? $"{label2} 已取消：{succeeded} 成功 / {failed} 失败"
            : $"{label2} 完成：{succeeded} 成功 / {failed} 失败");
        CompleteRunSummary(succeeded, failed, cancelled);

        var projectNames = ordered.Select(p => p.Name).Concat(scriptsOnly.Select(p => p.Name)).ToList();
        RecordRunHistory(ordered.Count > 0 ? "Build" : "Script Run", startedAt, projectNames,
            succeeded, failed, cancelled);
    }

    private void CancelBuild() => _runCoordinator.Cancel();

    /// <summary>
    /// 把工程状态映射为 MSBuild 节点配置。
    /// P1-b：直接挂上运行时活对象（<see cref="MSBuildNodeConfig.Project"/>），保留其勾选/依赖等状态。
    /// </summary>
    internal MSBuildNodeConfig BuildConfigFor(ProjectItem p)
    {
        var parts = p.SelectedConfiguration.Split('|');
        return new MSBuildNodeConfig
        {
            NodeTypeId = MSBuildNodeType.TypeId,
            ProjectPath = p.FilePath,
            Configuration = parts[0].Trim(),
            Platform = parts.Length > 1 ? parts[1].Trim() : "Any CPU",
            Target = p.DoRebuild ? "Rebuild" : "Build",
            TimeoutSeconds = _buildTimeoutSeconds,
            Project = p
        };
    }

    /// <summary>
    /// Git 操作的运行时上下文：注入项目集合（供 <c>ProjectsInRepo</c> 按仓库分组）
    /// 与输出/状态回调。
    /// </summary>
    private NodeCreationContext GitContext() => new()
    {
        OnOutput = AppendOutput,
        OnProjectGitOutput = AppendProjectGitOutput,
        OnProjectStatus = ApplyGitStatus,
        Projects = [.. Projects]
    };

    /// <summary>
    /// Git 节点通过 <c>OnProjectStatus</c> 回调上报项目状态（旧 <c>GitPullNode</c> 是直接改
    /// <see cref="ProjectItem.GitStatus"/>），这里映射回 <see cref="GitStatus"/>，
    /// 保持主界面的配色与「成功/失败计数」不变。
    /// </summary>
    internal static void ApplyGitStatus(ProjectItem project, OperationStatus status)
        => project.GitStatus = status switch
        {
            OperationStatus.Running   => GitStatus.Pulling,
            OperationStatus.Succeeded => GitStatus.Success,
            OperationStatus.Failed    => GitStatus.Failed,
            _                         => GitStatus.Idle
        };

    private Task GitPullAsync()
        => RunGitOperationAsync(GitNodeType.OperationPull, "Git Pull", "pull", "update");

    private Task GitFetchAsync()
        => RunGitOperationAsync(GitNodeType.OperationFetch, "Git Fetch", "fetch", "fetch");

    /// <summary>
    /// 程序化 Git 操作的共用路径（pull/fetch 只差操作名与少量文案）。
    /// 生命周期：建节点 → 置运行标志/CTS → 执行 → 计数/历史 → 收尾。
    /// </summary>
    private async Task RunGitOperationAsync(string operation, string title, string verb, string targetWord)
    {
        var selected = Projects.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
        {
            AppendOutput($"No projects selected for git {verb}.");
            return;
        }

        var startedAt = DateTime.Now;
        lock (_outputLinesLock) OutputLines.Clear();
        ClearSummaries();
        AppendHeading($"{title}  ·  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        foreach (var p in selected) p.GitOutputLines.Clear();
        foreach (var p in Projects) p.GitStatus = GitStatus.Idle;

        // 按 git 仓库根目录分组，每组一个节点
        var gitNodeType = _nodeTypes.Get(GitNodeType.TypeId)
            ?? throw new InvalidOperationException($"节点类型 '{GitNodeType.TypeId}' 未注册。");
        var gitContext = GitContext();

        var resolved = selected
            .Select(p => (Project: p, Root: GitService.FindGitRoot(p.FilePath)))
            .ToList();

        // 无 git 根的项目直接标记跳过
        foreach (var (proj, root) in resolved.Where(x => x.Root == null))
        {
            proj.GitStatus = GitStatus.NotARepo;
            AppendOutput($"⚠  {proj.Name} — not a git repository, skipped.");
        }

        var repoGroups = resolved
            .Where(x => x.Root != null)
            .GroupBy(x => x.Root!, StringComparer.OrdinalIgnoreCase)
            .ToList();

        AppendOutput($"Git {verb} — {repoGroups.Count} repository(-ies) to {targetWord}.");
        AppendOutput(new string('─', 60));

        var nodes = repoGroups.Select(g => gitNodeType.CreateNode(new GitNodeConfig
        {
            NodeTypeId = GitNodeType.TypeId,
            RepoRoot = g.Key,
            Operation = operation,
            TimeoutSeconds = _gitTimeoutSeconds   // 0（默认）= 不超时，可在工具栏配置
        }, gitContext));

        var definition = new PipelineDefinition(title,
        [
            new PipelineStage(title, nodes)
            {
                ExecutionMode  = GitExecutionMode,
                MaxParallelism = GitMaxParallelism
            }
        ]);

        var result = await _runCoordinator.RunAsync(
            RunKind.Git,
            $"正在同步 {title}",
            token => _pipelineExecutor.RunAsync(definition, AppendOutput, token));

        AppendOutput(new string('─', 60));
        int succeeded = selected.Count(p => p.GitStatus == GitStatus.Success);
        int failed    = selected.Count(p => p.GitStatus == GitStatus.Failed);
        int skipped   = selected.Count(p => p.GitStatus == GitStatus.NotARepo);
        var cancelled = result.Cancelled;
        AppendOutput(cancelled
            ? $"Git {verb} cancelled — {succeeded} succeeded, {failed} failed, {skipped} skipped (no repo)."
            : $"Git {verb} complete — {succeeded} succeeded, {failed} failed, {skipped} skipped (no repo).");
        ShowToast(cancelled
            ? $"Git {verb} 已取消：{succeeded} 成功 / {failed} 失败 / {skipped} 跳过"
            : $"Git {verb} 完成：{succeeded} 成功 / {failed} 失败 / {skipped} 跳过");
        CompleteRunSummary(succeeded, failed, cancelled);

        RecordRunHistory(title, startedAt, selected.Select(p => p.Name).ToList(), succeeded, failed, cancelled);
    }

    private void AppendOutput(string line)
    {
        var entry = OutputLine.From(line);
        lock (_outputLinesLock)
        {
            OutputLines.Add(entry);
            if (entry.Type is OutputLineType.Error or OutputLineType.Warning)
            {
                Problems.Add(entry);
                // 问题列表只是导航辅助：限制长度，避免长构建把内存撑大
                if (Problems.Count > 500) Problems.RemoveAt(0);
            }
        }
    }

    private void AppendHeading(string text)
    {
        lock (_outputLinesLock)
            OutputLines.Add(new OutputLine(text, OutputLineType.Heading));
    }

    // ── Per-project output dispatch ──────────────────────────────────────
    private void AppendProjectBuildOutput(string line, ProjectItem project)
        => project.BuildOutputLines.Add(OutputLine.From(line));

    private void AppendProjectScriptOutput(string line, ProjectItem project)
        => project.ScriptOutputLines.Add(OutputLine.From(line));

    private void AppendProjectGitOutput(string line, ProjectItem project)
        => project.GitOutputLines.Add(OutputLine.From(line));

    // ── Summary output system ────────────────────────────────────────────
    private void ClearSummaries() => _summaryProjector.Clear();

    private void ClearOutput()
    {
        lock (_outputLinesLock)
        {
            OutputLines.Clear();
            Problems.Clear();
        }
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(ProblemCount));
    }

    private void ClearProblems()
    {
        lock (_outputLinesLock) Problems.Clear();
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(ProblemCount));
    }

    private ICollectionView CreateProjectsView()
    {
        var view = CollectionViewSource.GetDefaultView(Projects);
        view.Filter = candidate =>
        {
            if (candidate is not ProjectItem project) return false;
            if (string.IsNullOrWhiteSpace(_projectFilter)) return true;

            return project.Name.Contains(_projectFilter, StringComparison.OrdinalIgnoreCase) ||
                   project.FilePath.Contains(_projectFilter, StringComparison.OrdinalIgnoreCase);
        };
        return view;
    }

    private void NotifySelectionSummary()
    {
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(FilteredProjectsSummary));
    }

    // ── 运行生命周期回调（由 RunCoordinator 触发） ──────────────────────────

    /// <summary>运行开始：复位「下一步」卡片并按运行类型置运行标志。</summary>
    private void OnRunStarted(RunKind kind)
    {
        _lastRunCompleted = false;
        _activeRunKind = kind;
        LastRunResult = null;   // 新一次运行开始：上一次的结果不再代表当前状态
        if (kind == RunKind.Git) IsGitRunning = true;
        else IsBuilding = true;
        OnRunStatusChanged();
        NotifyNextAction();
    }

    /// <summary>运行结束（正常 / 取消 / 异常都会触发）：复位运行标志与状态条。</summary>
    private void OnRunFinished(RunKind kind)
    {
        if (kind == RunKind.Git) IsGitRunning = false;
        else IsBuilding = false;
        OnRunStatusChanged();
    }

    private void OnRunStatusChanged()
    {
        OnPropertyChanged(nameof(RunStatusText));
        OnPropertyChanged(nameof(IsRunStatusVisible));
    }

    /// <summary>计时器每秒刷新 Summary 已用时间与状态条文本。</summary>
    private void OnRunTick()
    {
        _summaryProjector.UpdateElapsed();
        OnRunStatusChanged();
    }

    /// <summary>短暂提示（运行完成/失败计数）；8 秒后自动消失，也可手动关闭。</summary>
    private void ShowToast(string message)
    {
        _toastMessage = message;
        var version = ++_toastVersion;
        OnPropertyChanged(nameof(ToastMessage));
        OnPropertyChanged(nameof(IsToastVisible));

        var context = SynchronizationContext.Current;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            if (version != _toastVersion) return;
            context?.Post(_ => DismissToast(), null);
        });
    }

    private void DismissToast()
    {
        _toastMessage = null;
        _toastVersion++;
        OnPropertyChanged(nameof(ToastMessage));
        OnPropertyChanged(nameof(IsToastVisible));
    }

    private void NotifyNextAction()
    {
        OnPropertyChanged(nameof(NextAction));
        OnPropertyChanged(nameof(NextActionTitle));
        OnPropertyChanged(nameof(NextActionDescription));
        OnPropertyChanged(nameof(NextActionPrimaryText));
        OnPropertyChanged(nameof(NextActionSecondaryText));
    }

    /// <summary>
    /// 记录一次运行的结果，供「下一步」卡片展示；失败/取消自动展开问题面板。
    /// 计数落定后统一发布一次 <see cref="RunFinished"/>，任务栏等宿主在同一个点收尾。
    /// </summary>
    internal void CompleteRunSummary(int succeeded, int failed, bool cancelled)
    {
        _lastRunCompleted = true;
        _lastRunCancelled = cancelled;
        _lastRunSucceededCount = succeeded;
        _lastRunFailedCount = failed;
        if (failed > 0 || cancelled) IsBottomPanelExpanded = true;
        NotifyNextAction();

        // 与 NextAction 的判定保持一致：取消优先，其次有失败工程；否则成功。
        var outcome = cancelled ? RunOutcome.Cancelled
            : failed > 0 ? RunOutcome.Failed
            : RunOutcome.Succeeded;
        var result = new RunFinishedResult(
            _activeRunKind, outcome, succeeded, failed, cancelled);
        LastRunResult = result;
        RunFinished?.Invoke(result);
    }

    private void ExecuteNextAction()
    {
        switch (NextAction)
        {
            case NextActionState.NoProjects:
                OpenProjectManagerCommand.Execute(null);
                break;
            case NextActionState.Running:
                CancelBuildCommand.Execute(null);
                break;
            case NextActionState.Failed:
                IsBottomPanelExpanded = true;
                ShowProblemsRequested?.Invoke();
                break;
            default:
                if (BuildCommand.CanExecute(null)) BuildCommand.Execute(null);
                break;
        }
    }

    private void ExecuteNextActionSecondary()
    {
        switch (NextAction)
        {
            case NextActionState.NoProjects:
                OpenPipelineEditorCommand.Execute(null);
                break;
            case NextActionState.Ready:
                ExpandProjectDetails = true;
                break;
            case NextActionState.Running:
            case NextActionState.Success:
                IsBottomPanelExpanded = true;
                ShowOutputRequested?.Invoke();
                break;
            case NextActionState.Failed:
                if (BuildCommand.CanExecute(null)) BuildCommand.Execute(null);
                break;
        }
    }

    private void LoadProjects()
    {
        var config = _configService.Load();
        if (_configService.LastError != null)
            AppendOutput($"[WARN] {_configService.LastError}；已按空项目列表启动。");
        ApplyDuplicateNameMigration(config);

        foreach (var entry in config.Projects)
        {
            var item = new ProjectItem
            {
                Name = entry.Name,
                FilePath = entry.FilePath,
                IsSelected = entry.IsSelected,
                DoBuild = entry.DoBuild,
                DoRebuild = entry.DoRebuild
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
            _projectDetails[item] = detailVM;
            Projects.Add(item);
        }
        RefreshGlobalConfigurations();
        SelectedProject ??= Projects.FirstOrDefault();
    }

    /// <summary>
    /// 旧数据迁移：重名工程改成唯一名字，依赖同步重映射。
    /// 无重名时零写入；写盘前先备份；备份失败时只在内存中唯一化并明确报错。
    /// </summary>
    private void ApplyDuplicateNameMigration(ProjectConfig config)
    {
        if (!DuplicateNameMigrator.HasDuplicates(config.Projects)) return;

        if (!_autoMigrateDuplicateNames)
        {
            AppendOutput("[WARN] 存在重名工程；自动迁移已关闭"
                         + "（settings.json：AutoMigrateDuplicateProjectNames=false）。");
            return;
        }

        var migration = DuplicateNameMigrator.Plan(config.Projects);
        if (!migration.Changed) return;

        var backedUp = _configService.BackupConfig();
        DuplicateNameMigrator.Apply(migration);   // 本次运行先唯一化，避免依赖歧义

        if (backedUp && _configService.Save(config))
        {
            AppendOutput("[MIGRATE] 检测到重名工程，已自动唯一化并写回 projects.json"
                         + "（原文件备份为 projects.json.bak）：");
        }
        else if (!backedUp)
        {
            AppendOutput($"[ERROR] 未写盘（无法备份 projects.json）：{_configService.LastError}；"
                         + "本次运行使用唯一化后的名字，下次启动会重试。");
        }
        else
        {
            AppendOutput($"[ERROR] 同名工程迁移未能写盘：{_configService.LastError}；"
                         + "本次运行使用唯一化后的名字，下次启动会重试。");
        }

        foreach (var line in migration.Describe())
            AppendOutput(line);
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

        _rebuildingGlobalConfigurations = true;
        try
        {
            GlobalConfigurations.Clear();
            foreach (var n in list)
                GlobalConfigurations.Add(n);
        }
        finally
        {
            _rebuildingGlobalConfigurations = false;
        }

        if (!GlobalConfigurations.Contains(_globalConfiguration, StringComparer.OrdinalIgnoreCase))
        {
            GlobalConfiguration = GlobalConfigurations.FirstOrDefault() ?? "Debug";
        }
        else
        {
            // 值没变，SetField 不会发通知 —— 但列表重建时 ComboBox 已经把自己清空了，
            // 必须重新通知一次，否则界面显示为空而实际值还在（用户以为选择丢了）。
            OnPropertyChanged(nameof(GlobalConfiguration));
        }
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
                DoRebuild = p.DoRebuild,
                SelectedConfiguration = p.SelectedConfiguration,
                DependencyNames = [.. p.DependencyNames],
                Scripts = [.. p.Scripts]
            })]
        };
        if (!_configService.Save(config)) WarnPersistFailure();
    }

    private void SaveSettings()
    {
        if (_suppressSettingsSave) return;
        var saved = _configService.SaveSettings(new AppSettings
        {
            GlobalConfiguration  = _globalConfiguration,
            BuildExecutionMode   = _buildExecutionMode,
            BuildMaxParallelism  = _buildMaxParallelism,
            GitExecutionMode     = _gitExecutionMode,
            GitMaxParallelism    = _gitMaxParallelism,
            GitTimeoutSeconds    = _gitTimeoutSeconds,
            BuildTimeoutSeconds  = _buildTimeoutSeconds,
            AutoMigrateDuplicateProjectNames = _autoMigrateDuplicateNames,
            ConfirmBeforeRun      = _confirmBeforeRun,
            NotifyOnRunComplete   = _notifyOnRunComplete,
            ExpandProjectDetails  = _expandProjectDetails,
            ExpandBottomPanel     = _expandBottomPanel,
            ThemeMode             = _themeMode
        });
        if (!saved) WarnPersistFailure();
    }

    /// <summary>持久化失败只提示一次，避免每次属性变更都往输出面板刷同一行。</summary>
    private void WarnPersistFailure()
    {
        if (_persistWarningShown) return;
        _persistWarningShown = true;
        AppendOutput($"[WARN] {_configService.LastError}（本次会话不再重复提示）");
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
        {
            SyncVersionRepoChecked();
            NotifySelectionSummary();
        }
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
        if (_suppressProjectSave) return;

        // 勾选与单工程配置此前不落盘：只改 ☑ / Configuration 后重启会全部回退
        if (e.PropertyName is nameof(ProjectItem.DoBuild) or nameof(ProjectItem.DoRebuild)
            or nameof(ProjectItem.SelectedConfiguration) or nameof(ProjectItem.IsSelected))
            SaveProjects();
    }

    private void OnProjectIsSelectedForLoad(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectItem.IsSelected) && IsVersionTabActive)
            _ = LoadVersionDataAsync();
    }

    /// <summary>打开/重建右侧完整编辑会话；关闭或未选工程时清空。</summary>
    private void RebuildInspectorEditor()
    {
        if (!_isProjectInspectorOpen || _selectedProject == null)
        {
            InspectorEditor = null;
            return;
        }

        InspectorEditor = new ProjectInspectorViewModel(
            _selectedProject,
            Projects,
            new ProjectInspectorEditorOptions
            {
                SaveCallback = _ => SaveProjects()
            });
    }

    /// <summary>
    /// 切换工程/收起 Inspector 前确认放弃未保存修改。无 Application 的测试环境默认放行，
    /// 由编辑器自身的保存/取消测试覆盖具体语义。
    /// </summary>
    private bool ConfirmDiscardInspectorEdits()
    {
        if (_inspectorEditor is not { IsDirty: true }) return true;
        if (ConfirmInspectorDiscard != null) return ConfirmInspectorDiscard();
        if (Application.Current is null) return true;

        return AppMessageBox.Show(
            Application.Current.MainWindow,
            "当前工程有未保存的修改。\n\n放弃修改并继续吗？",
            "未保存的工程修改",
            AppMessageSeverity.Warning,
            AppMessageButtons.YesNo) == AppMessageResult.Primary;
    }

    /// <summary>窗口关闭/收起 Inspector 前的守卫：确认放弃后才收起，返回是否允许继续。</summary>
    public bool TryCloseProjectInspector()
    {
        if (!ConfirmDiscardInspectorEdits()) return false;
        if (_inspectorEditor is { IsDirty: true })
            _inspectorEditor.Cancel();
        IsProjectInspectorOpen = false;
        return true;
    }

    public void OpenProjectDetail()
    {
        var project = SelectedProject;
        if (project == null) return;

        if (_openDetailWindows.TryGetValue(project, out var existing) && existing.IsLoaded)
        {
            existing.Activate();
            return;
        }

        if (!_projectDetails.TryGetValue(project, out var detailVM)) return;

        var win = new ProjectDetailWindow { DataContext = detailVM };
        win.Closed += (_, _) => _openDetailWindows.Remove(project);
        _openDetailWindows[project] = win;
        win.Show();
    }

    private void RecordRunHistory(string operation, DateTime startedAt,
        IReadOnlyList<string> projectNames, int succeeded, int failed, bool cancelled = false)
    {
        // 取消的运行里 0 succeeded / 0 failed 是常态（节点被标为 Skipped/Cancelled），
        // 不能因为计数为 0 就当成成功。
        var status = cancelled ? "Cancelled"
            : failed > 0 ? (succeeded > 0 ? "Partial" : "Failed")
            : "Success";

        AppendRunHistory(operation, startedAt, projectNames, status);
    }

    private void AppendRunHistory(string operation, DateTime startedAt,
        IReadOnlyList<string> projectNames, string status)
    {
        var elapsed = DateTime.Now - startedAt;
        _runHistory.Append(new RunHistoryEntry
        {
            Operation    = operation,
            StartedAt    = startedAt,
            Elapsed      = elapsed.TotalSeconds >= 60
                ? $"{(int)elapsed.TotalMinutes}m {(int)elapsed.TotalSeconds % 60}s"
                : $"{(int)elapsed.TotalSeconds}s",
            Status       = status,
            ProjectNames = [.. projectNames]
        });
    }

    public void Dispose()
    {
        _runCoordinator.Dispose();
        _runHistory.Flush();   // 退出前把防抖中的历史写完
    }
}
