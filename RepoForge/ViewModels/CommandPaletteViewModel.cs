using System.Collections.ObjectModel;
using System.Windows.Input;

namespace RepoForge.ViewModels;

/// <summary>
/// 命令面板中的一条命令元数据：标题 / 分类 / 快捷键 / 可执行命令。
/// 只描述命令，不引用任何窗口或 MainViewModel，宿主负责把现有命令包装后注入。
/// </summary>
public sealed class PaletteCommand
{
    private readonly Func<bool>? _canExecute;
    private readonly bool? _fixedCanExecute;

    /// <summary>
    /// 创建命令元数据。<paramref name="canExecute"/> 为可选的动态可用性函数；
    /// 未提供时回退到 <see cref="ICommand.CanExecute(object?)"/>。
    /// </summary>
    public PaletteCommand(
        string title,
        string category,
        string gesture,
        ICommand command,
        Func<bool>? canExecute = null)
    {
        Title = title ?? string.Empty;
        Category = category ?? string.Empty;
        Gesture = gesture ?? string.Empty;
        Command = command ?? throw new ArgumentNullException(nameof(command));
        _canExecute = canExecute;
    }

    /// <summary>创建固定可用性的命令元数据（例如外部状态未知时的静态条目）。</summary>
    public PaletteCommand(string title, string category, string gesture, ICommand command, bool canExecute)
        : this(title, category, gesture, command, (Func<bool>?)null)
    {
        _fixedCanExecute = canExecute;
    }

    public string Title { get; }

    public string Category { get; }

    public string Gesture { get; }

    public ICommand Command { get; }

    /// <summary>
    /// 当前是否可执行。优先使用构造时显式指定的固定值/函数，
    /// 否则实时查询 <see cref="ICommand.CanExecute(object?)"/>，保证运行状态变化能即时反映。
    /// </summary>
    public bool CanExecute => _fixedCanExecute ?? (_canExecute?.Invoke() ?? Command.CanExecute(null));

    /// <summary>命令在不区分大小写的标题/分类/快捷键任一字段中是否匹配查询。</summary>
    public bool Matches(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;

        // 多个空格分隔的词按 AND 匹配，允许「git 拉取」这类跨字段查询。
        foreach (var token in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Contains(Title, token) && !Contains(Category, token) && !Contains(Gesture, token))
                return false;
        }

        return true;
    }

    private static bool Contains(string value, string token)
        => value.Contains(token, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Title;
}

/// <summary>
/// 快捷键帮助窗口的一组命令（同一分类）。复用 <see cref="PaletteCommand"/> 元数据，
/// 不重复维护快捷键清单。
/// </summary>
public sealed class PaletteCommandGroup
{
    public PaletteCommandGroup(string name, IReadOnlyList<PaletteCommand> commands)
    {
        Name = name ?? string.Empty;
        Commands = commands ?? throw new ArgumentNullException(nameof(commands));
    }

    public string Name { get; }

    public IReadOnlyList<PaletteCommand> Commands { get; }

    /// <summary>
    /// 按分类分组快捷键条目：只保留配置了 Gesture 的命令，分类与标题均按序数排序，
    /// 保证帮助窗口的静态顺序稳定且可测试。
    /// </summary>
    public static IReadOnlyList<PaletteCommandGroup> FromCommands(IEnumerable<PaletteCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        return commands
            .Where(command => command is not null && !string.IsNullOrWhiteSpace(command.Gesture))
            .GroupBy(command => string.IsNullOrWhiteSpace(command.Category) ? "其他" : command.Category)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new PaletteCommandGroup(
                group.Key,
                group.OrderBy(command => command.Title, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();
    }
}

/// <summary>
/// 命令面板视图模型：按标题/分类/快捷键过滤命令，维护选中项并执行命令。
/// 执行成功后触发 <see cref="CloseRequested"/>，由窗口决定关闭时机（模型不直接操作窗口）。
/// </summary>
public class CommandPaletteViewModel : ViewModelBase
{
    private readonly List<PaletteCommand> _allCommands;
    private string _searchText = string.Empty;
    private PaletteCommand? _selectedCommand;

    public CommandPaletteViewModel(IEnumerable<PaletteCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        _allCommands = commands.Where(command => command is not null).ToList();
        AllCommands = _allCommands.AsReadOnly();
        Results = new ObservableCollection<PaletteCommand>();
        RefreshResults();
    }

    /// <summary>宿主注入的全部命令（原始顺序，供快捷键帮助等场景复用）。</summary>
    public IReadOnlyList<PaletteCommand> AllCommands { get; }

    /// <summary>当前过滤后的结果；空搜索时按分类、标题排序。</summary>
    public ObservableCollection<PaletteCommand> Results { get; }

    /// <summary>搜索文本；值变化立即过滤（简单即时过滤，不做防抖）。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value ?? string.Empty))
                RefreshResults();
        }
    }

    /// <summary>当前高亮的命令；结果为空时为 null。</summary>
    public PaletteCommand? SelectedCommand
    {
        get => _selectedCommand;
        set => SetField(ref _selectedCommand, value);
    }

    public bool IsEmpty => Results.Count == 0;

    public bool HasResults => Results.Count > 0;

    /// <summary>某个命令真正被执行后触发，窗口据此关闭。</summary>
    public event EventHandler? CloseRequested;

    /// <summary>上下移动选中项；越界时钳制在首/末项，不会环绕或越界。</summary>
    public void MoveSelection(int delta)
    {
        if (Results.Count == 0)
        {
            SelectedCommand = null;
            return;
        }

        var currentIndex = SelectedCommand is null ? -1 : Results.IndexOf(SelectedCommand);
        if (currentIndex < 0)
            currentIndex = delta < 0 ? Results.Count : -1;

        var target = Math.Clamp(currentIndex + delta, 0, Results.Count - 1);
        SelectedCommand = Results[target];
    }

    /// <summary>执行当前选中项；不可执行或未选中时返回 false 且不触发关闭。</summary>
    public bool ExecuteSelected()
        => SelectedCommand is { } command && Execute(command);

    /// <summary>执行指定命令；成功执行后触发一次 <see cref="CloseRequested"/>。</summary>
    public bool Execute(PaletteCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!command.CanExecute) return false;

        command.Command.Execute(null);
        CloseRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void RefreshResults()
    {
        var previous = SelectedCommand;
        var matches = _allCommands
            .Where(command => command.Matches(_searchText))
            .OrderBy(command => command.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(command => command.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Results.Clear();
        foreach (var command in matches)
            Results.Add(command);

        // 过滤后仍存在的原选中项保持不变，否则回退到首项（空结果即 null）。
        SelectedCommand = previous is not null && Results.Contains(previous)
            ? previous
            : Results.FirstOrDefault();

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasResults));
    }
}
