using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace RepoForge.Plugins;

/// <summary>
/// 单个外部插件的加载上下文。
/// <para>
/// 插件主 DLL 由 <see cref="PluginLoader"/> 显式 <see cref="AssemblyLoadContext.LoadFromAssemblyPath(string)"/>，
/// 它引用的依赖则由本上下文按**确定性顺序**探测：先插件目录，再各级子目录（浅层优先、同层按路径序数排序）。
/// 文件名大小写不敏感，同一程序集只会命中一个路径（探测结果按简单名缓存）。
/// </para>
/// <para>
/// 宿主自己的程序集（<c>RepoForge</c>）与框架/系统程序集必须返回 <c>null</c>，让默认上下文解析——
/// 否则插件里会出现第二套 <see cref="IPlugin"/>/<see cref="Pipeline.INodeType"/> 类型，
/// 宿主对插件的 <c>IsAssignableFrom</c> 判定会失败。
/// </para>
/// <para>
/// 找不到依赖时返回 <c>null</c> 交回默认上下文（通常由运行时抛 <see cref="FileNotFoundException"/>）；
/// 文件存在但不是合法托管程序集时**不吞** <see cref="BadImageFormatException"/>，让失败原因可见，
/// 由 <see cref="PluginLoader"/> 现有的「跳过该 DLL」逻辑收尾。
/// </para>
/// <para>
/// 边界：探测只按程序集简单名做文件名匹配，**不参与版本选择**（同一依赖的多个版本只能留一个，
/// 取确定性首命中）；除宿主/框架程序集外不与其他上下文共享，插件私有的第三方依赖一律加载进本上下文。
/// </para>
/// </summary>
public class PluginLoadContext : AssemblyLoadContext
{
    /// <summary>宿主程序集简单名：必须共享，不能随插件复制一份。</summary>
    private static readonly string HostAssemblyName =
        typeof(PluginLoadContext).Assembly.GetName().Name ?? "RepoForge";

    /// <summary>
    /// 应交给默认上下文解析的框架/系统程序集（除 <c>System.*</c> / <c>Microsoft.Win32.*</c> 前缀外）。
    /// 插件目录里即使出现了这些 DLL 的同名副本，也不应加载第二份。
    /// </summary>
    private static readonly HashSet<string> SharedFrameworkAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "mscorlib",
        "netstandard",
        "System",
        "System.Xaml",
        "WindowsBase",
        "PresentationCore",
        "PresentationFramework",
        "WindowsFormsIntegration",
        "Accessibility",
        "UIAutomationClient",
        "UIAutomationClientSideProviders",
        "UIAutomationProvider",
        "UIAutomationTypes",
        "Microsoft.CSharp",
        "Microsoft.VisualBasic",
        "Microsoft.VisualBasic.Core",
    };

    private readonly object _cacheGate = new();

    /// <summary>简单程序集名 → 探测到的绝对路径；<c>null</c> 表示确认找不到（负缓存，避免重复遍历目录）。</summary>
    private readonly Dictionary<string, string?> _pathCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>用插件主 DLL 的完整路径构造上下文；上下文名取 DLL 文件名（不含扩展名）。</summary>
    public PluginLoadContext(string pluginAssemblyPath)
        : base(GetContextName(pluginAssemblyPath), isCollectible: true)
    {
        PluginAssemblyPath = Path.GetFullPath(pluginAssemblyPath);
        PluginDirectory = Path.GetDirectoryName(PluginAssemblyPath)
            ?? throw new ArgumentException("插件 DLL 路径没有父目录。", nameof(pluginAssemblyPath));
    }

    /// <summary>用插件目录 + 主 DLL 文件名构造上下文。</summary>
    public PluginLoadContext(string pluginDirectory, string pluginAssemblyFileName)
        : this(Path.Combine(
            pluginDirectory ?? throw new ArgumentNullException(nameof(pluginDirectory)),
            pluginAssemblyFileName ?? throw new ArgumentNullException(nameof(pluginAssemblyFileName))))
    {
    }

    /// <summary>插件主 DLL 的绝对路径。</summary>
    public string PluginAssemblyPath { get; }

    /// <summary>插件主 DLL 所在目录（依赖探测的根；不会越过它）。</summary>
    public string PluginDirectory { get; }

    private static bool IsWindows => OperatingSystem.IsWindows();

    private static StringComparison PathComparison =>
        IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string GetContextName(string pluginAssemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginAssemblyPath);
        return Path.GetFileNameWithoutExtension(pluginAssemblyPath);
    }

    /// <summary>
    /// 该程序集是否必须由默认上下文提供（返回 <c>null</c>）：宿主自身、框架/系统程序集。
    /// </summary>
    public static bool ShouldUseDefaultContext(AssemblyName assemblyName)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);

        var name = assemblyName.Name;
        if (string.IsNullOrEmpty(name))
            return true; // 无名程序集（动态程序集等）交给运行时处理

        if (string.Equals(name, HostAssemblyName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (SharedFrameworkAssemblies.Contains(name))
            return true;

        return name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Microsoft.Win32.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 在插件目录及其子目录里探测依赖程序集的绝对路径；找不到或应共享时返回 <c>null</c>。
    /// 同一简单名的探测结果会被缓存，保证多次调用命中同一路径。
    /// </summary>
    public string? ResolveAssemblyPath(AssemblyName assemblyName)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);

        if (ShouldUseDefaultContext(assemblyName))
            return null;

        var name = assemblyName.Name;
        if (!IsSafeAssemblySimpleName(name))
            return null; // 带目录分隔符/上跳段的"程序集名"：拒绝，绝不在插件目录之外探测

        lock (_cacheGate)
        {
            if (_pathCache.TryGetValue(name!, out var cached))
                return cached;
        }

        var resolved = ProbeDependencyPath(name!);

        lock (_cacheGate)
        {
            _pathCache[name!] = resolved;
        }
        return resolved;
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // 1) 宿主/框架程序集回落到默认上下文，避免两套 RepoForge 类型。
        if (ShouldUseDefaultContext(assemblyName))
            return null;

        // 2) 插件目录（含子目录）里的依赖。
        var path = ResolveAssemblyPath(assemblyName);
        if (path == null)
            return null; // 找不到：仍然返回 null，让默认上下文尝试；通常以 FileNotFoundException 收尾

        // 3) 同一上下文里已加载过（重复 Load）时直接复用，避免 LoadFromAssemblyPath 抛 FileLoadException。
        foreach (var loaded in Assemblies)
        {
            if (AssemblyName.ReferenceMatchesDefinition(loaded.GetName(), assemblyName))
                return loaded;
        }

        // 不在此捕获加载异常：路径命中但文件不是合法托管程序集（BadImageFormatException 等）
        // 属于真实错误，应暴露给「跳过该插件」的调用方，而不是静默变成"找不到"。
        return LoadFromAssemblyPath(path);
    }

    // ── 路径探测 ──────────────────────────────────────────────────────────

    private string? ProbeDependencyPath(string simpleName)
    {
        var fileName = simpleName + ".dll";
        foreach (var directory in EnumerateProbeDirectories())
        {
            var match = FindFileIgnoreCase(directory, fileName);
            if (match != null)
                return match;
        }
        return null;
    }

    /// <summary>
    /// 探测顺序：插件目录 → 深度 1 的子目录（按绝对路径序数排序）→ 深度 2 ……，
    /// 保证同一目录树每次得到相同结果，且"插件目录优先、浅层优先"。
    /// </summary>
    private IEnumerable<string> EnumerateProbeDirectories()
    {
        yield return PluginDirectory;

        var visited = new HashSet<string>(StringComparer.FromComparison(PathComparison)) { PluginDirectory };
        var currentLevel = new List<string> { PluginDirectory };

        while (currentLevel.Count > 0)
        {
            var nextLevel = new List<string>();
            foreach (var parent in currentLevel)
            {
                string[] children;
                try
                {
                    children = Directory.GetDirectories(parent);
                }
                catch (IOException)
                {
                    continue; // 目录枚举失败只意味着这一支探测不到，不影响其他路径
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var child in children)
                {
                    string full;
                    try
                    {
                        full = Path.GetFullPath(child);
                        // 不跟随符号链接/junction：既避免目录环，也避免探测到插件目录之外
                        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                            continue;
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if (!IsUnderPluginDirectory(full))
                        continue;
                    if (visited.Add(full))
                        nextLevel.Add(full);
                }
            }

            nextLevel.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var directory in nextLevel)
                yield return directory;

            currentLevel = nextLevel;
        }
    }

    /// <summary>在单个目录里按文件名（大小写不敏感）找 DLL；同目录多个仅大小写不同的候选取序数最小者。</summary>
    private static string? FindFileIgnoreCase(string directory, string fileName)
    {
        try
        {
            string? best = null;
            foreach (var candidate in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                if (!string.Equals(Path.GetFileName(candidate), fileName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (best == null || string.CompareOrdinal(candidate, best) < 0)
                    best = candidate;
            }
            return best == null ? null : Path.GetFullPath(best);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool IsUnderPluginDirectory(string fullPath)
    {
        if (string.Equals(fullPath, PluginDirectory, PathComparison))
            return true;

        var prefix = PluginDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? PluginDirectory
            : PluginDirectory + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, PathComparison);
    }

    /// <summary>
    /// 只接受"纯文件名"级别的简单名：带路径分隔符、上跳段或非法文件名字符的一律拒绝，
    /// 从根上避免 <c>..\..\evil</c> 之类的路径穿越（也兼容只认 <c>/</c> 的 AssemblyName 写法）。
    /// </summary>
    private static bool IsSafeAssemblySimpleName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        if (name is "." or "..")
            return false;
        if (name.Contains("..", StringComparison.Ordinal))
            return false;
        return name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }
}
