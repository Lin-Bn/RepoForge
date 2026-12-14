using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using RepoForge.Services;
using RepoForge.Views;

namespace RepoForge.ViewModels;

/// <summary>
/// 运行历史窗口的状态筛选项。<see cref="Status"/> 是历史文件里的**原始**状态值
/// （Success / Partial / Failed / Cancelled），<c>null</c> 表示「全部」。
/// 界面显示中文名，但筛选始终基于原始值，展示层翻译不影响过滤结果。
/// </summary>
public sealed class RunHistoryStatusFilter
{
    public RunHistoryStatusFilter(string name, string? status)
    {
        Name = name;
        Status = status;
    }

    /// <summary>下拉框里显示的中文名。</summary>
    public string Name { get; }

    /// <summary>对应的原始 Status 值；<c>null</c> 表示不过滤。</summary>
    public string? Status { get; }

    /// <summary>「全部 + 四种原始状态」的唯一一份清单。</summary>
    public static IReadOnlyList<RunHistoryStatusFilter> All { get; } =
    [
        new("全部", null),
        new("成功", "Success"),
        new("部分成功", "Partial"),
        new("失败", "Failed"),
        new("已取消", "Cancelled")
    ];

    /// <summary>
    /// 某条记录的原始 Status 是否命中本筛选。旧历史文件里可能直接存了中文状态，
    /// 因此英文原始值与其中文展示值都算命中（大小写不敏感）。
    /// </summary>
    public bool Matches(string? entryStatus)
        => Status is null
           || string.Equals(entryStatus, Status, StringComparison.OrdinalIgnoreCase)
           || string.Equals(entryStatus, LegacyStatus, StringComparison.Ordinal);

    private string LegacyStatus => Status switch
    {
        "Success" => "成功",
        "Partial" => "部分成功",
        "Failed" => "失败",
        "Cancelled" => "已取消",
        _ => string.Empty
    };

    public override string ToString() => Name;
}

/// <summary>
/// 运行历史窗口的视图模型：加载记录、按搜索词 + 状态筛选出 <see cref="FilteredEntries"/>，
/// 并提供清空 / 导出命令。
/// <para>
/// 可测试性：确认清空与选择导出路径都通过构造参数注入（<see cref="Func{TResult}"/>）；
/// 生产环境用 <see cref="AppMessageBox"/> 与「另存为」对话框，测试可注入「取消」或固定路径，
/// 视图模型里不直接弹不可替换的模态框。
/// </para>
/// </summary>
public class RunHistoryViewModel : ViewModelBase
{
    private static readonly RunHistoryOperationConverter OperationText = new();
    private static readonly RunHistoryStatusConverter StatusText = new();

    private readonly RunHistoryService _service;
    private readonly Func<bool> _confirmClear;
    private readonly Func<string?> _chooseExportPath;
    private readonly List<RunHistoryEntry> _allEntries = [];

    private string _searchText = string.Empty;
    private RunHistoryStatusFilter _selectedStatusFilter = RunHistoryStatusFilter.All[0];
    private string? _lastError;
    private string? _lastExportedPath;

    public RunHistoryViewModel() : this(new RunHistoryService()) { }

    /// <param name="service">运行历史服务（窗口传入当前工作区的实例）。</param>
    /// <param name="confirmClear">
    /// 清空前的确认回调；返回 <c>true</c> 才真正清空。默认弹 <see cref="AppMessageBox"/>，
    /// 测试可注入「总是取消」或「总是确认」。
    /// </param>
    /// <param name="chooseExportPath">
    /// 选择导出目标路径的回调；返回 <c>null</c>/空白表示用户取消。默认弹「另存为」对话框，
    /// 测试可注入固定路径，避免真实文件对话框。
    /// </param>
    public RunHistoryViewModel(
        RunHistoryService service,
        Func<bool>? confirmClear = null,
        Func<string?>? chooseExportPath = null)
    {
        ArgumentNullException.ThrowIfNull(service);

        _service = service;
        _confirmClear = confirmClear ?? ConfirmClearWithMessageBox;
        _chooseExportPath = chooseExportPath ?? ChooseExportPathWithDialog;

        ClearCommand = new RelayCommand(Clear, () => HasEntries);
        ExportCommand = new RelayCommand(Export, () => FilteredEntries.Count > 0);
    }

    /// <summary>全部已加载记录（未过滤，最新在前）。</summary>
    public IReadOnlyList<RunHistoryEntry> AllEntries => _allEntries;

    /// <summary>当前搜索 + 状态筛选后的可见记录；运行历史窗口绑定这个集合。</summary>
    public ObservableCollection<RunHistoryEntry> FilteredEntries { get; } = [];

    /// <summary>
    /// 兼容旧绑定的可见集合别名：与 <see cref="FilteredEntries"/> 是**同一个实例**，
    /// 窗口上展示的一直是过滤后的内容（避免两份列表各写一半）。
    /// </summary>
    public ObservableCollection<RunHistoryEntry> Entries => FilteredEntries;

    /// <summary>状态筛选下拉项（全部 / 成功 / 部分成功 / 失败 / 已取消）。</summary>
    public IReadOnlyList<RunHistoryStatusFilter> StatusFilters => RunHistoryStatusFilter.All;

    /// <summary>
    /// 搜索词：空格分隔的多个关键词按 AND 匹配 Operation / Status / ProjectNames
    /// （大小写不敏感，中文展示文案也参与匹配）。
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value ?? string.Empty))
                ApplyFilter();
        }
    }

    /// <summary>当前状态筛选；赋 <c>null</c> 时保持原值（ComboBox 的合法空值不应清空筛选）。</summary>
    public RunHistoryStatusFilter SelectedStatusFilter
    {
        get => _selectedStatusFilter;
        set
        {
            if (value is null) return;
            if (SetField(ref _selectedStatusFilter, value))
                ApplyFilter();
        }
    }

    /// <summary>已加载的记录总数（不受筛选影响）。</summary>
    public int TotalCount => _allEntries.Count;

    /// <summary>当前可见记录数。</summary>
    public int FilteredCount => FilteredEntries.Count;

    /// <summary>是否加载到了任何历史（空态判断）。</summary>
    public bool HasEntries => _allEntries.Count > 0;

    /// <summary>完全没有历史（显示「暂无运行历史」引导）。</summary>
    public bool IsEmpty => !HasEntries;

    /// <summary>有历史但当前搜索/筛选没有匹配（显示「没有匹配」空态）。</summary>
    public bool HasNoMatches => HasEntries && FilteredEntries.Count == 0;

    /// <summary>当前是否处于搜索或状态筛选状态。</summary>
    public bool HasActiveFilter =>
        !string.IsNullOrWhiteSpace(_searchText) || SelectedStatusFilter.Status is not null;

    /// <summary>最近一次清空/导出失败的原因；成功或未操作为 <c>null</c>。</summary>
    public string? LastError
    {
        get => _lastError;
        private set
        {
            if (SetField(ref _lastError, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    /// <summary>是否有错误可展示。</summary>
    public bool HasError => !string.IsNullOrEmpty(_lastError);

    /// <summary>最近一次成功导出的目标路径；失败/未导出为 <c>null</c>。</summary>
    public string? LastExportedPath
    {
        get => _lastExportedPath;
        private set
        {
            if (SetField(ref _lastExportedPath, value))
                OnPropertyChanged(nameof(HasExportResult));
        }
    }

    /// <summary>是否有导出成功结果可展示。</summary>
    public bool HasExportResult => !string.IsNullOrEmpty(_lastExportedPath);

    /// <summary>清空当前工作区的全部运行历史（先确认，再内存清空 + 确定性落盘空数组）。</summary>
    public ICommand ClearCommand { get; }

    /// <summary>把当前可见记录导出为 JSON / CSV（格式由路径扩展名决定）。</summary>
    public ICommand ExportCommand { get; }

    /// <summary>从服务加载历史（重复调用先清空再填充），然后按当前搜索/筛选刷新可见集合。</summary>
    public void Load()
    {
        _allEntries.Clear();
        _allEntries.AddRange(_service.Load());
        LastError = null;
        ApplyFilter();
    }

    // ── 过滤 ────────────────────────────────────────────────────────────────

    private void ApplyFilter()
    {
        var matches = _allEntries.Where(MatchesCurrentFilter).ToList();

        FilteredEntries.Clear();
        foreach (var entry in matches)
            FilteredEntries.Add(entry);

        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(HasActiveFilter));

        RefreshCommandStates();
    }

    private bool MatchesCurrentFilter(RunHistoryEntry entry)
        => SelectedStatusFilter.Matches(entry.Status) && MatchesSearch(entry, _searchText);

    /// <summary>
    /// 搜索匹配规则：先按空格（含全角空格）切成多个关键词，**每个**关键词都必须在
    /// Operation / Status / ProjectNames（或其界面展示文案）中出现，即 AND 语义；
    /// 比较不区分大小写。
    /// </summary>
    internal static bool MatchesSearch(RunHistoryEntry entry, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;

        var haystacks = new[]
        {
            entry.Operation,
            OperationText.Convert(entry.Operation, typeof(string), new object(), CultureInfo.InvariantCulture) as string,
            entry.Status,
            StatusText.Convert(entry.Status, typeof(string), new object(), CultureInfo.InvariantCulture) as string,
            entry.ProjectNamesDisplay
        };

        foreach (var token in query.Split(
                     ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!haystacks.Any(text => text?.Contains(token, StringComparison.OrdinalIgnoreCase) == true))
                return false;
        }

        return true;
    }

    // ── 命令 ────────────────────────────────────────────────────────────────

    private void Clear()
    {
        if (!HasEntries) return;
        if (!_confirmClear()) return;

        try
        {
            // 清空是明确的用户操作：内存清空之后立刻 Flush，确保空数组已经落盘。
            _service.Clear();
            _service.Flush();
            Load();
            LastExportedPath = null;
        }
        catch (Exception ex)
        {
            LastError = $"清空运行历史失败：{ex.Message}";
        }
    }

    private void Export()
    {
        var entries = FilteredEntries.ToList();
        if (entries.Count == 0) return;

        var path = _chooseExportPath();
        if (string.IsNullOrWhiteSpace(path)) return;   // 用户取消「另存为」

        try
        {
            _service.Export(path, RunHistoryService.FormatFromExtension(path), entries);
            LastError = null;
            LastExportedPath = path;
        }
        catch (Exception ex)
        {
            LastExportedPath = null;
            LastError = ex.Message;
        }
    }

    /// <summary>命令可用性依赖计算属性，集合变化后必须显式触发一次重新求值。</summary>
    private static void RefreshCommandStates()
    {
        try
        {
            CommandManager.InvalidateRequerySuggested();
        }
        catch (InvalidOperationException)
        {
            // 无 WPF 消息泵的测试线程：调用方仍可直接查询 CanExecute。
        }
    }

    // ── 默认交互（生产环境） ────────────────────────────────────────────────

    private static bool ConfirmClearWithMessageBox()
        => AppMessageBox.Show(
               null,
               "将删除当前工作区的全部运行历史，且不可撤销。",
               "清空运行历史",
               AppMessageSeverity.Warning,
               AppMessageButtons.YesNo,
               primaryButtonText: "清空",
               secondaryButtonText: "取消") == AppMessageResult.Primary;

    private static string? ChooseExportPathWithDialog()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出运行历史",
            Filter = "运行历史 (*.json;*.csv)|*.json;*.csv|JSON 文件 (*.json)|*.json|CSV 文件 (*.csv)|*.csv",
            FileName = $"run-history-{DateTime.Now:yyyyMMdd-HHmmss}.json",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = true
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
