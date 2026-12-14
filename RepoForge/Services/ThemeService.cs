using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Models;
using ThemeMode = RepoForge.Models.ThemeMode;

namespace RepoForge.Services;

/// <summary>主题枚举的合法性与显示名。未知枚举值（旧配置/手改 JSON）一律回退到 Light。</summary>
public static class ThemeModes
{
    public static IReadOnlyList<ThemeMode> All { get; } =
        [ThemeMode.Light, ThemeMode.Dark, ThemeMode.HighContrast];

    public static ThemeMode Normalize(ThemeMode mode) =>
        mode is ThemeMode.Light or ThemeMode.Dark or ThemeMode.HighContrast
            ? mode
            : ThemeMode.Light;

    public static string GetDisplayName(ThemeMode mode) => Normalize(mode) switch
    {
        ThemeMode.Dark => "深色",
        ThemeMode.HighContrast => "高对比度",
        _ => "浅色"
    };
}

/// <summary>
/// 主题服务的最小契约：<see cref="MainViewModel"/> 依赖它，测试可注入假实现。
/// </summary>
public interface IThemeService
{
    /// <summary>当前生效的主题。</summary>
    ThemeMode Current { get; }

    /// <summary>最近一次切换失败的原因；成功时为 <c>null</c>。</summary>
    string? LastError { get; }

    /// <summary>切换主题；实现方保证不抛异常（失败时返回 <c>false</c>）。</summary>
    bool Apply(ThemeMode mode);
}

public sealed class ThemeChangedEventArgs : EventArgs
{
    public ThemeChangedEventArgs(ThemeMode oldMode, ThemeMode newMode)
    {
        OldMode = oldMode;
        NewMode = newMode;
    }

    public ThemeMode OldMode { get; }
    public ThemeMode NewMode { get; }
}

/// <summary>
/// 运行时主题切换（不重启）。
/// <para>
/// 机制：三套 <c>Themes/Tokens.*.xaml</c> 键集合完全一致；<see cref="Apply(ThemeMode)"/> 把目标字典的
/// 每个 token **就地写入当前活动窗口/UserControl/Application 资源中的 Tokens 字典**。
/// 所有主题引用（AppTheme/Controls）均已改为 <c>DynamicResource</c>，因此写入值会立即触发
/// DynamicResource 重新解析，已有窗口不会保留旧画刷；也不需要重建窗口。
/// </para>
/// <para>
/// 新窗口：应用启动后首次 <see cref="Apply(ThemeMode)"/> 会注册 Window/UserControl 的 Loaded 类处理器，
/// 之后创建的窗口/UserControl 在 Loaded 时自动套用当前主题（早于首帧渲染，不会闪烁）。
/// 没有 <see cref="Application"/> 的测试/无头环境不会注册全局处理器，显式传入 root 即可切换。
/// </para>
/// <para>线程：必须在拥有窗口的 UI 线程上切换；若从其他线程调用且有 Application，会同步切回 UI 线程。</para>
/// </summary>
public sealed class ThemeService : IThemeService
{
    /// <summary>用于识别“这是一份主题 token 字典”的哨兵键（三套字典都直接声明它）。</summary>
    private const string TokenSentinelKey = "AppBackgroundBrush";

    private static readonly object GlobalHandlerGate = new();
    private static bool _globalHandlersRegistered;
    private static ThemeService? _active;

    private ThemeMode _current = ThemeMode.Light;

    /// <inheritdoc />
    public ThemeMode Current => _current;

    /// <summary>最近一次切换失败的原因；成功时为 <c>null</c>。</summary>
    public string? LastError { get; private set; }

    /// <summary>主题真正发生变化后触发；重复应用同一主题不会触发。</summary>
    public event EventHandler<ThemeChangedEventArgs>? ThemeChanged;

    /// <inheritdoc />
    public bool Apply(ThemeMode mode) => Apply(mode, extraRoots: null);

    /// <summary>
    /// 切换主题。<paramref name="extraRoots"/> 用于没有 <see cref="Application"/> 的宿主/测试：
    /// 显式传入需要立即换肤的窗口或 UserControl。
    /// </summary>
    public bool Apply(ThemeMode mode, IEnumerable<DependencyObject>? extraRoots)
    {
        var normalized = ThemeModes.Normalize(mode);
        var previous = _current;
        _current = normalized;
        LastError = null;

        var ok = ApplyToActiveRoots(normalized, extraRoots);

        if (previous != normalized)
            ThemeChanged?.Invoke(this, new ThemeChangedEventArgs(previous, normalized));

        return ok;
    }

    /// <summary>
    /// 把**当前主题**应用到指定元素及其资源树（含子元素里的 UserControl 资源）。
    /// 生产代码通常不需要调用：<see cref="Apply(ThemeMode)"/> 已覆盖所有活动窗口。
    /// </summary>
    public bool ApplyTo(DependencyObject root) => ApplyTo(root, includeDescendants: true);

    private bool ApplyTo(DependencyObject root, bool includeDescendants)
    {
        if (root is null) return false;
        try
        {
            var values = LoadThemeValues(_current);
            ApplyToElement(root, values, includeDescendants);
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private bool ApplyToActiveRoots(ThemeMode mode, IEnumerable<DependencyObject>? extraRoots)
    {
        var app = Application.Current;
        if (app is null)
        {
            // 无 Application（单元测试/无头宿主）：只处理调用方显式给的元素。
            return extraRoots is null || ApplyToRoots(mode, extraRoots);
        }

        if (!app.Dispatcher.CheckAccess())
        {
            if (app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
            {
                LastError = "UI 线程已关闭，主题切换被忽略。";
                return false;
            }

            try
            {
                // 同步切回 UI 线程：调用方（例如设置页的 setter）返回时主题已经生效。
                app.Dispatcher.Invoke(() => ApplyToActiveRootsCore(mode, extraRoots, app));
                return LastError is null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        ApplyToActiveRootsCore(mode, extraRoots, app);
        return LastError is null;
    }

    private void ApplyToActiveRootsCore(
        ThemeMode mode,
        IEnumerable<DependencyObject>? extraRoots,
        Application app)
    {
        try
        {
            EnsureGlobalHandlers();

            var values = LoadThemeValues(mode);

            // App 级资源（App.xaml 也合并了 AppTheme）——先更新，保证没有窗口时也有正确 token。
            ApplyToDictionaryTree(app.Resources, values);

            foreach (Window window in app.Windows)
            {
                try
                {
                    ApplyToElement(window, values, includeDescendants: true);
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }
            }

            if (extraRoots is not null)
                ApplyToRoots(mode, extraRoots, values);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private bool ApplyToRoots(ThemeMode mode, IEnumerable<DependencyObject> roots, Dictionary<string, object>? values = null)
    {
        try
        {
            values ??= LoadThemeValues(mode);
            foreach (var root in roots)
            {
                if (root is null) continue;
                ApplyToElement(root, values, includeDescendants: true);
            }

            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private static Dictionary<string, object> LoadThemeValues(ThemeMode mode)
    {
        // 延迟构造 pack URI：没有 Application/窗口的宿主不会走到这里；真实启动时 WPF 的
        // pack:// UriParser 已由 App.xaml / 窗口 BAML 完成注册。
        var dictionary = new ResourceDictionary { Source = ThemeUri(mode) };
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var key in dictionary.Keys)
        {
            if (key is string name)
                values[name] = dictionary[key];
        }

        return values;
    }

    private static Uri ThemeUri(ThemeMode mode) => new(
        mode switch
        {
            ThemeMode.Dark => "pack://application:,,,/RepoForge;component/Themes/Tokens.Dark.xaml",
            ThemeMode.HighContrast => "pack://application:,,,/RepoForge;component/Themes/Tokens.HighContrast.xaml",
            _ => "pack://application:,,,/RepoForge;component/Themes/Tokens.Light.xaml"
        });

    private void ApplyToElement(
        DependencyObject element,
        Dictionary<string, object> values,
        bool includeDescendants)
    {
        var visitedDictionaries = new HashSet<ResourceDictionary>(ReferenceEqualityComparer.Instance);
        var visitedElements = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);

        void Visit(DependencyObject node)
        {
            if (!visitedElements.Add(node)) return;

            if (node is FrameworkElement frameworkElement)
                ApplyToDictionaryTree(frameworkElement.Resources, values, visitedDictionaries);

            if (!includeDescendants) return;

            // 逻辑树覆盖 UserControl 及其内容；视觉树覆盖模板展开后的元素。
            foreach (var child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is DependencyObject childObject)
                    Visit(childObject);
            }

            if (node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D)
            {
                var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                    Visit(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
            }
        }

        Visit(element);
    }

    private void ApplyToDictionaryTree(
        ResourceDictionary dictionary,
        Dictionary<string, object> values,
        HashSet<ResourceDictionary>? visited = null)
    {
        visited ??= new HashSet<ResourceDictionary>(ReferenceEqualityComparer.Instance);
        if (!visited.Add(dictionary)) return;

        // 只改“直接声明了 token”的字典；Tokens.xaml 兼容入口本身是 wrapper，会被递归到 Light 字典。
        if (ContainsDirectToken(dictionary))
        {
            foreach (var pair in values)
            {
                // 画刷优先“就地改色”。这样即使某个模板（例如 FocusVisualStyle 的焦点框）
                // 在加载时用 StaticResource 捕获了同一个 Brush 对象，切换主题后也会跟着变。
                // 未被冻结的 SolidColorBrush 可安全修改；已冻结或非画刷 token 则替换字典值。
                if (pair.Value is SolidColorBrush target
                    && dictionary[pair.Key] is SolidColorBrush existing
                    && !existing.IsFrozen)
                {
                    if (existing.Color != target.Color)
                        existing.Color = target.Color;
                }
                else
                {
                    dictionary[pair.Key] = pair.Value;
                }
            }
        }

        foreach (var merged in dictionary.MergedDictionaries.ToList())
            ApplyToDictionaryTree(merged, values, visited);
    }

    private static bool ContainsDirectToken(ResourceDictionary dictionary)
    {
        foreach (var key in dictionary.Keys)
        {
            if (key is string name && string.Equals(name, TokenSentinelKey, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        var active = _active;
        if (active is null || sender is not DependencyObject root) return;

        // 只关心 Window / UserControl（两者都是 ContentControl）；其他内容控件不做资源遍历。
        if (root is not (Window or UserControl)) return;

        try
        {
            // 浅色是字典的默认值：新窗口/新 UserControl 加载后本来就是浅色，无需解析。
            if (active.Current == ThemeMode.Light) return;

            // 只处理该元素自己的资源：子级 UserControl 会在自己的 Loaded 里处理。
            var values = LoadThemeValues(active.Current);
            active.ApplyToElement(root, values, includeDescendants: false);
        }
        catch (Exception ex)
        {
            active.LastError = ex.Message;
        }
    }

    /// <summary>
    /// 注册一次全局 Loaded 处理器，让切换主题之后新建的窗口/UserControl 自动套用当前主题。
    /// 只有存在 <see cref="Application"/> 时才注册（测试宿主不注册，避免跨测试污染）。
    /// </summary>
    private void EnsureGlobalHandlers()
    {
        lock (GlobalHandlerGate)
        {
            _active = this;
            if (_globalHandlersRegistered) return;

            // 实测：分别注册 Window / UserControl 时，UserControl 的 Loaded 类处理器不会触发；
            // 注册在 ContentControl 上可同时覆盖两者（Window 与 UserControl 都派生自 ContentControl）。
            EventManager.RegisterClassHandler(
                typeof(ContentControl),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler(OnRootLoaded));
            _globalHandlersRegistered = true;
        }
    }
}
