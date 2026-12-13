using System.Reflection;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using RepoForge.Models.Pipeline;

namespace RepoForge.ViewModels.Pipeline;

/// <summary>参数分组的可绑定包装（对应属性面板中的一个 Expander）。</summary>
public sealed class ParameterGroupViewModel : ViewModelBase
{
    private bool _isExpanded;

    public string GroupName { get; }

    /// <summary>
    /// <c>Expander.IsExpanded</c> 默认为 TwoWay 绑定，因此该属性**必须可写**，
    /// 否则模板实例化时会抛 XamlParseException（只读属性不支持 TwoWay 绑定）。
    /// </summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public IReadOnlyList<ParameterItemViewModel> Parameters { get; }

    private bool _refreshing;

    public ParameterGroupViewModel(ParameterGroup group, NodeConfig config,
        Func<ParameterDef, IReadOnlyList<SelectOption>?>? optionsProvider = null,
        Func<ParameterDef, bool>? visibilityProvider = null,
        Func<ParameterDef, Task<IReadOnlyList<SelectOption>?>>? asyncOptionsProvider = null)
    {
        GroupName = group.GroupName;
        _isExpanded = group.IsExpanded;
        Parameters =
        [
            .. group.Parameters
                .OrderBy(p => p.Order)
                .Select(p =>
                {
                    var item = new ParameterItemViewModel(
                        p, config, optionsProvider, visibilityProvider, asyncOptionsProvider);
                    // 组内任一参数写入后刷新本组动态选项 / 可见性
                    //（例如选定 ProjectPath → Configuration / Platform 可选项变化；切换 Target → 隐藏无效参数）
                    item.ValueCommitted = _ => RefreshOptions();
                    return item;
                })
        ];
    }

    /// <summary>重新计算本组所有参数的动态选项（带重入保护）。</summary>
    public void RefreshOptions()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            foreach (var p in Parameters)
                p.RefreshOptions();
        }
        finally
        {
            _refreshing = false;
        }
    }
}

/// <summary>
/// 单个参数的可绑定包装：按 <see cref="ParameterDef.Key"/> 以反射读写
/// <see cref="NodeConfig"/> 上的同名属性，使属性面板对任意节点类型通用。
/// </summary>
public sealed class ParameterItemViewModel : ViewModelBase
{
    private static readonly Dictionary<(Type, string), PropertyInfo?> PropertyCache = [];

    private readonly NodeConfig _config;
    private readonly PropertyInfo? _property;
    private readonly Func<ParameterDef, IReadOnlyList<SelectOption>?>? _optionsProvider;
    private readonly Func<ParameterDef, Task<IReadOnlyList<SelectOption>?>>? _asyncOptionsProvider;
    private readonly Dispatcher? _uiDispatcher;
    private readonly SynchronizationContext? _uiSyncContext;

    /// <summary>
    /// **稳定**的项源：内容就地增删，绝不整体替换引用。
    /// 一旦替换引用，ComboBox 会重建项源并丢掉当前选中项
    ///（表现为"选定工程后 Configuration / Platform 下拉变空"）。
    /// </summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<SelectOption> _options = [];
    private readonly object _optionsLock = new();

    private readonly Func<ParameterDef, bool>? _visibilityProvider;
    private readonly System.Collections.ObjectModel.ObservableCollection<CheckListItemViewModel> _checkItems = [];

    private bool _isVisible = true;
    private bool _refreshingOptions;
    private int _optionsVersion;

    public ParameterDef Def { get; }

    public string Key => Def.Key;
    public string DisplayName => Def.DisplayName;
    public string? Description => Def.Description;
    public bool IsRequired => Def.IsRequired;
    public PropertyValueType ValueType => Def.ValueType;

    /// <summary>下拉选项：动态来源优先，其次 <see cref="ParameterDef.Options"/>。</summary>
    public IReadOnlyList<SelectOption> Options => _options;

    /// <summary>
    /// ComboBox 选中项。返回的实例**必然来自 <see cref="Options"/>**，
    /// 因此 WPF 可按引用匹配；项源就地变化后重新通知本属性即可确定性恢复选中项
    /// （不依赖 SelectedValue 的按值回填时机）。
    /// </summary>
    public SelectOption? SelectedOption
    {
        get
        {
            lock (_optionsLock)
                return _options.FirstOrDefault(o => string.Equals(o.Value, Value, StringComparison.Ordinal));
        }
        set { if (value != null) Value = value.Value; }
    }

    /// <summary>值写入成功后的回调，宿主据此刷新相关参数的动态选项。</summary>
    public Action<ParameterItemViewModel>? ValueCommitted { get; set; }

    /// <summary>当前配置下是否显示该参数（由节点类型按 Target 等判定）。</summary>
    public bool IsVisible
    {
        get => _isVisible;
        private set => SetField(ref _isVisible, value);
    }

    /// <summary>多选开关项（仅用于 <see cref="PropertyValueType.CheckBoxList"/>）。</summary>
    public IReadOnlyList<CheckListItemViewModel> CheckItems => _checkItems;

    // ── 编辑器选择（供 XAML 用 Visibility 切换） ─────────────────────────
    public bool IsPicker => ValueType is PropertyValueType.FilePicker or PropertyValueType.DirectoryPicker;
    public bool IsOptions => ValueType == PropertyValueType.ComboBox && Options.Count > 0;
    public bool IsMultiLine => ValueType == PropertyValueType.MultiLineText;
    public bool IsCheck => ValueType == PropertyValueType.CheckBox;
    public bool IsCheckList => ValueType == PropertyValueType.CheckBoxList;
    public bool IsText => !IsOptions && !IsMultiLine && !IsCheck && !IsCheckList;

    public ICommand BrowseCommand { get; }

    public ParameterItemViewModel(ParameterDef def, NodeConfig config,
        Func<ParameterDef, IReadOnlyList<SelectOption>?>? optionsProvider = null,
        Func<ParameterDef, bool>? visibilityProvider = null,
        Func<ParameterDef, Task<IReadOnlyList<SelectOption>?>>? asyncOptionsProvider = null)
    {
        Def = def;
        _config = config;
        _optionsProvider = optionsProvider;
        _asyncOptionsProvider = asyncOptionsProvider;
        _visibilityProvider = visibilityProvider;
        // 构造发生在 UI 线程：把上下文记下来，异步结果回到**这个**线程，而不是回调时的 Application.Current
        // 构造发生在 UI 线程：把上下文记下来，异步结果回到**这个**线程，而不是回调时的 Application.Current。
        // 宿主没有 Application 时用同步上下文兜底（WPF UI 线程通常带 DispatcherSynchronizationContext）；
        // 两者都没有（单元测试线程）则直接执行，避免把结果投递到无人泵送的队列。
        _uiDispatcher = Application.Current?.Dispatcher;
        _uiSyncContext = SynchronizationContext.Current;

        // 允许后台线程（异步选项）就地更新项源：WPF 绑定在访问时会取这把锁。
        // 生产环境结果通常已回投 UI 线程，这里主要给「没有 Application 的宿主」兜底。
        BindingOperations.EnableCollectionSynchronization(_options, _optionsLock);

        lock (_optionsLock)
            foreach (var option in ResolveOptions())
                _options.Add(option);

        var cacheKey = (config.GetType(), def.Key);
        if (!PropertyCache.TryGetValue(cacheKey, out _property))
        {
            _property = config.GetType().GetProperty(
                def.Key, BindingFlags.Public | BindingFlags.Instance);
            PropertyCache[cacheKey] = _property;
        }

        if (ValueType == PropertyValueType.CheckBoxList && def.Options != null)
            foreach (var option in def.Options)
                _checkItems.Add(new CheckListItemViewModel(
                    option.Value, option.Display, ReadSwitch(option.Value), SetSwitch));

        RefreshVisibility();
        BrowseCommand = new RelayCommand(Browse);

        // 异步选项在构造后立即发起：UI 线程先用同步值/占位渲染，后台结果回来再就地更新
        ScheduleAsyncOptionsRefresh();
    }

    /// <summary>从配置的 <c>List&lt;string&gt;</c> 中读取某个开关是否勾选。</summary>
    private bool ReadSwitch(string value)
        => _property?.GetValue(_config) is List<string> list && list.Contains(value);

    /// <summary>勾选/取消某个开关（直接写回配置）。</summary>
    private void SetSwitch(string value, bool enabled)
    {
        if (_property?.GetValue(_config) is not List<string> list) return;

        if (enabled)
        {
            if (!list.Contains(value)) list.Add(value);
        }
        else
        {
            list.Remove(value);
        }

        if (!_refreshingOptions) ValueCommitted?.Invoke(this);
    }

    private void RefreshVisibility()
        => IsVisible = _visibilityProvider?.Invoke(Def) ?? true;

    /// <summary>从配置回读全部开关勾选状态（加载模板后同步）。</summary>
    private void SyncCheckItems()
    {
        foreach (var item in _checkItems)
            item.SyncFrom(ReadSwitch(item.Value));
    }

    /// <summary>动态选项优先；无动态来源时退回静态选项。</summary>
    private List<SelectOption> ResolveOptions()
    {
        if (_optionsProvider?.Invoke(Def) is { Count: > 0 } dynamic)
            return [.. dynamic];
        return Def.Options is { Count: > 0 } statics ? [.. statics] : [];
    }

    /// <summary>
    /// 依据当前配置重新计算动态选项：同步部分（缓存/占位/静态）立即生效，
    /// 慢速来源（如 Git 分支枚举）交给后台任务，避免 UI 线程等待。
    /// 仅在取值集合**真正变化**时就地更新项源（不替换引用），并在当前取值
    /// 已不在新选项中时回退到首项，避免下拉框出现空白选择。
    /// </summary>
    public void RefreshOptions()
    {
        if (_refreshingOptions) return;
        _refreshingOptions = true;
        try
        {
            // 占位项不参与回退（见 ApplyOptions 内的 IsPlaceholder 判定）
            ApplyOptions(ResolveOptions(), allowFallback: true);
            ScheduleAsyncOptionsRefresh();
        }
        finally
        {
            _refreshingOptions = false;
        }
    }

    /// <summary>
    /// 发起一次后台选项刷新。结果回到 UI 线程后，只有仍是**最新一次**请求才应用
    /// （避免快速修改 RepoRoot 时旧结果覆盖新结果）。
    /// </summary>
    public void ScheduleAsyncOptionsRefresh()
    {
        var provider = _asyncOptionsProvider;
        if (provider == null) return;

        var version = ++_optionsVersion;
        _ = Task.Run(async () =>
        {
            IReadOnlyList<SelectOption>? next;
            try
            {
                next = await provider(Def).ConfigureAwait(false);
            }
            catch
            {
                return;   // 选项加载失败时保留同步值，不影响面板可用性
            }

            PostToUi(() =>
            {
                if (version != _optionsVersion) return;
                _refreshingOptions = true;   // 回退写值不要反向触发宿主刷新
                try
                {
                    // 异步结果是权威值：此时才允许把"已不存在的分支"回退到首项
                    ApplyOptions(next ?? ResolveStaticOptions(), allowFallback: true);
                }
                finally
                {
                    _refreshingOptions = false;
                }
            });
        });
    }

    /// <summary>把选项集合应用到绑定集合（必须在 UI 线程调用）。</summary>
    private void ApplyOptions(IReadOnlyList<SelectOption> next, bool allowFallback)
    {
        SelectOption? first = null;
        bool currentValueMissing = false;

        lock (_optionsLock)
        {
            if (!OptionsEqual(next, _options))
            {
                _options.Clear();
                foreach (var option in next)
                    _options.Add(option);
            }

            first = _options.FirstOrDefault();
            currentValueMissing = _options.Count > 0 &&
                                  !_options.Any(o => string.Equals(o.Value, Value, StringComparison.Ordinal));
        }

        // 全是占位项时不是权威结果：不能因为它把用户已配置的值回退掉
        var placeholderOnly = next.Count > 0 && next.All(o => o.IsPlaceholder);

        if (allowFallback && !placeholderOnly && IsOptions && currentValueMissing && first != null)
            Value = first.Value;   // 自动回退（刷新期间不再回调宿主，避免重入）

        // 项源已就地变化：重新通知选中项，让 ComboBox 按实例重新匹配（确定性恢复选中）
        OnPropertyChanged(nameof(IsOptions));
        OnPropertyChanged(nameof(SelectedOption));
        // IsText 是由 IsOptions 派生的 —— 少了这条通知，选项从空变为非空时
        // 文本框与下拉框会同时可见（旧文本框不会自行隐藏）
        OnPropertyChanged(nameof(IsText));

        // 目标等变化后：可见性与多选状态都需重算
        RefreshVisibility();
        SyncCheckItems();
    }

    private List<SelectOption> ResolveStaticOptions()
        => Def.Options is { Count: > 0 } statics ? [.. statics] : [];

    /// <summary>把动作投递回 UI 线程；没有 Application/已在 UI 线程时直接执行（测试环境）。</summary>
    private void PostToUi(Action action)
    {
        // 优先用构造时捕获的 UI 上下文；宿主没有 Application/Dispatch 时直接执行（测试环境）
        if (_uiDispatcher != null)
        {
            if (_uiDispatcher.CheckAccess()) { action(); return; }
            _uiDispatcher.BeginInvoke(DispatcherPriority.Background, action);
            return;
        }

        if (_uiSyncContext != null && !ReferenceEquals(SynchronizationContext.Current, _uiSyncContext))
        {
            _uiSyncContext.Post(_ => action(), null);
            return;
        }

        action();
    }

    private static bool OptionsEqual(IReadOnlyList<SelectOption> a, IReadOnlyList<SelectOption> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            // Display 也要比：切换分支后「（当前）」标记需要刷新
            if (!string.Equals(a[i].Value, b[i].Value, StringComparison.Ordinal) ||
                !string.Equals(a[i].Display, b[i].Display, StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>文本值（TextBox / MultiLineText / FilePicker / DirectoryPicker / ComboBox 共用）。</summary>
    public string Value
    {
        get => _property?.GetValue(_config)?.ToString() ?? string.Empty;
        set
        {
            if (_property == null) return;

            // ComboBox 在重建项源 / 清空选择时会写回 null（或空串），不应据此清空配置。
            // 例外：显式声明 AllowEmptyValue 的下拉 —— 其空值本身有语义（如 Git Branch = 当前分支）。
            if (string.IsNullOrEmpty(value) && ValueType == PropertyValueType.ComboBox && !Def.AllowEmptyValue)
                return;

            var target = Nullable.GetUnderlyingType(_property.PropertyType) ?? _property.PropertyType;

            // 集合 / 字典等复合类型不支持经面板编辑：强行写回会抛 ArgumentException。
            // 这类参数不应出现在 ParameterGroups 中（例如 ScriptNodeConfig.ProjectPaths 只在程序化路径使用）。
            if (target != typeof(string) && target != typeof(int) &&
                target != typeof(double) && target != typeof(bool))
                return;

            object? converted;
            if (target == typeof(int))
                converted = ClampInt(int.TryParse(value, out var i) ? i : (Def.DefaultValue is int d ? d : 0));
            else if (target == typeof(double))
                converted = ClampDouble(double.TryParse(value, out var dbl) ? dbl : 0d);
            else
                converted = value;

            if (Equals(_property.GetValue(_config), converted)) return;
            _property.SetValue(_config, converted);
            OnPropertyChanged();

            if (!_refreshingOptions) ValueCommitted?.Invoke(this);
        }
    }

    // ── 数值范围（ParameterDef.MinValue / MaxValue） ────────────────────────
    // 这两个字段此前是「有写者无读者」：节点类型认真标了范围，面板却从不检查，
    // 于是一个 Timeout=5（下限 10）或 -5 的值可以原样写进配置，直到执行期才发现。
    // 这里选择「夹紧」而非「拒绝」：Number 走文本框编辑，逐字符输入时拒绝会让合法值也输不进去。

    private int ClampInt(int value)
    {
        if (Def.MinValue is double min && value < min) value = (int)Math.Ceiling(min);
        if (Def.MaxValue is double max && value > max) value = (int)Math.Floor(max);
        return value;
    }

    private double ClampDouble(double value)
    {
        if (Def.MinValue is double min && value < min) value = min;
        if (Def.MaxValue is double max && value > max) value = max;
        return value;
    }

    /// <summary>布尔值（CheckBox 用）。</summary>
    public bool BoolValue
    {
        get => _property?.GetValue(_config) is bool b && b;
        set
        {
            if (_property == null || _property.PropertyType != typeof(bool)) return;
            if (Equals(_property.GetValue(_config), value)) return;
            _property.SetValue(_config, value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Value));

            if (!_refreshingOptions) ValueCommitted?.Invoke(this);
        }
    }

    private void Browse()
    {
        if (ValueType == PropertyValueType.DirectoryPicker)
        {
            var folder = new Microsoft.Win32.OpenFolderDialog { Title = DisplayName };
            if (folder.ShowDialog() == true) Value = folder.FolderName;
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = DisplayName,
            Filter = Def.FileFilter ?? "All files (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true) Value = dialog.FileName;
    }
}

/// <summary>多选列表中的一项（用于 <see cref="PropertyValueType.CheckBoxList"/>）。</summary>
public sealed class CheckListItemViewModel : ViewModelBase
{
    private readonly Action<string, bool> _write;
    private bool _isChecked;

    public string Value { get; }
    public string Label { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (!SetField(ref _isChecked, value)) return;
            _write(Value, value);
        }
    }

    internal CheckListItemViewModel(string value, string label, bool initial,
        Action<string, bool> write)
    {
        Value = value;
        Label = label;
        _isChecked = initial;
        _write = write;
    }

    /// <summary>从配置回读勾选状态（不触发写回）。</summary>
    internal void SyncFrom(bool value) => SetField(ref _isChecked, value, nameof(IsChecked));
}
