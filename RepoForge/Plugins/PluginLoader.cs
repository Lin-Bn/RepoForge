using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.Plugins;

public sealed class PluginLoader : IPluginRegistry
{
    /// <summary>一个已激活的插件 + 它注册过的节点类型 + 它来自哪个 ALC。</summary>
    private sealed class PluginEntry
    {
        public required IPlugin Plugin { get; init; }
        public required RecordingRegistry Registry { get; init; }
        public AssemblyLoadContext? Context { get; set; }
    }

    private readonly List<PluginEntry> _entries = [];
    private readonly Dictionary<string, INodeType> _nodeTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<INodeType> _nodeTypesOrdered = [];
    private readonly List<AssemblyLoadContext> _loadContexts = [];

    // ── IPlugin 注册/卸载 ────────────────────────────────────────────────

    public void Register(IPlugin plugin) => Register(plugin, null);

    private void Register(IPlugin plugin, AssemblyLoadContext? context)
    {
        var registry = new RecordingRegistry(this);
        var entry = new PluginEntry { Plugin = plugin, Registry = registry, Context = context };
        _entries.Add(entry);

        try
        {
            plugin.Activate(registry);
        }
        catch
        {
            // 激活抛异常：回滚**本插件新增**的节点类型（与 Unload 同一套归属判定，
            // 否则一个 id 重名且激活失败的 DLL 会把内置的 MSBuild 一并注销掉）
            _entries.Remove(entry);
            foreach (var id in registry.RegisteredIds)
            {
                if (_entries.Any(e => e.Registry.RegisteredIds.Contains(id, StringComparer.OrdinalIgnoreCase)))
                    continue;
                UnregisterNodeType(id);
            }
            throw;
        }
    }

    /// <summary>
    /// 卸载插件：注销它注册过的节点类型，并在没有其他插件占用时真正卸载它的 ALC。
    /// （只从列表里移除插件对象是不够的：节点类型仍握着 ALC 里的类型，ALC 永远不会释放。）
    /// </summary>
    public void Unload(string pluginId)
    {
        var entry = _entries.FirstOrDefault(e =>
            string.Equals(e.Plugin.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return;

        _entries.Remove(entry);

        foreach (var id in entry.Registry.RegisteredIds)
        {
            // 同一个节点类型可能被多个插件注册，最后一个卸载后才真正注销
            if (_entries.Any(e => e.Registry.RegisteredIds.Contains(id, StringComparer.OrdinalIgnoreCase)))
                continue;
            UnregisterNodeType(id);
        }

        var ctx = entry.Context;
        if (ctx != null && !_entries.Any(e => ReferenceEquals(e.Context, ctx)))
        {
            _loadContexts.Remove(ctx);
            ctx.Unload();
        }
    }

    /// <summary>
    /// 扫描目录加载外部 DLL 插件。只扫**顶层** <c>*.dll</c>；插件的依赖 DLL 可以放在插件目录的子目录里，
    /// 由每个插件自己的 <see cref="PluginLoadContext"/> 按确定性顺序解析。
    /// </summary>
    public void LoadFromDirectory(string directory)
    {
        if (!Directory.Exists(directory)) return;

        var pluginDirectory = Path.GetFullPath(directory);
        foreach (var dllPath in Directory.EnumerateFiles(pluginDirectory, "*.dll", SearchOption.TopDirectoryOnly))
        {
            AssemblyLoadContext? ctx = null;
            try
            {
                ctx = new PluginLoadContext(dllPath);
                var assembly = ctx.LoadFromAssemblyPath(dllPath);
                var pluginTypes = assembly.GetExportedTypes()
                    .Where(t => t.IsClass && !t.IsAbstract && typeof(IPlugin).IsAssignableFrom(t))
                    .ToList();

                if (pluginTypes.Count == 0)
                {
                    // 没有插件的 DLL 不留 ALC，否则重复扫描会一路堆积
                    ctx.Unload();
                    continue;
                }

                _loadContexts.Add(ctx);
                foreach (var type in pluginTypes)
                {
                    if (Activator.CreateInstance(type) is IPlugin plugin)
                        Register(plugin, ctx);
                }
            }
            catch
            {
                // 跳过无法加载的 DLL。上下文若已无人引用（全部插件都激活失败）就一并丢掉，
                // 否则这个可卸载 ALC 会被 _loadContexts 永远引用，重复扫描会一路堆积。
                if (ctx != null && !_entries.Any(e => ReferenceEquals(e.Context, ctx)))
                    _loadContexts.Remove(ctx);
            }
        }
    }

    // ── NodeType 注册表（统一建节点入口） ────────────────────────────────

    public void RegisterNodeType(INodeType nodeType)
    {
        if (_nodeTypes.TryAdd(nodeType.NodeTypeId, nodeType))
            _nodeTypesOrdered.Add(nodeType);

        // 模板反序列化依赖「$type → 配置类型」注册表；内置类型已在 NodeConfigRegistry
        // 静态构造里登记，这里主要服务外部插件。
        RegisterConfigType(nodeType);
    }

    private static void RegisterConfigType(INodeType nodeType)
    {
        try
        {
            var configType = nodeType.ConfigType ?? nodeType.CreateDefaultConfig()?.GetType();
            if (configType != null)
                NodeConfigRegistry.Register(nodeType.NodeTypeId, configType);
        }
        catch
        {
            // 插件自身实现有问题不应让整个加载失败；对应模板节点会在载入时报"未知配置类型"
        }
    }

    public void UnregisterNodeType(string nodeTypeId)
    {
        if (_nodeTypes.Remove(nodeTypeId, out var removed))
        {
            _nodeTypesOrdered.Remove(removed);

            // 配置类型注册也要撤销：否则重载同名插件会因判别符被占用而静默失败
            Type? configType = removed.ConfigType;
            if (configType == null)
            {
                try { configType = removed.CreateDefaultConfig()?.GetType(); }
                catch { /* 插件实现有问题时不要阻断卸载 */ }
            }
            if (configType != null)
                NodeConfigRegistry.Unregister(nodeTypeId, configType);
        }
    }

    public INodeType? GetNodeType(string nodeTypeId)
        => _nodeTypes.TryGetValue(nodeTypeId, out var t) ? t : null;

    /// <summary>当前已注册的全部节点类型（注册顺序）。</summary>
    public IReadOnlyList<INodeType> NodeTypes => _nodeTypesOrdered;

    public IReadOnlyList<IPlugin> Plugins => [.. _entries.Select(e => e.Plugin)];

    /// <summary>记下插件激活期间注册了哪些节点类型，卸载时才能精确注销。</summary>
    private sealed class RecordingRegistry(IPluginRegistry inner) : IPluginRegistry
    {
        public List<string> RegisteredIds { get; } = [];

        public void RegisterNodeType(INodeType nodeType)
        {
            inner.RegisterNodeType(nodeType);
            if (!RegisteredIds.Contains(nodeType.NodeTypeId, StringComparer.OrdinalIgnoreCase))
                RegisteredIds.Add(nodeType.NodeTypeId);
        }

        public void UnregisterNodeType(string nodeTypeId)
        {
            inner.UnregisterNodeType(nodeTypeId);
            RegisteredIds.RemoveAll(id => string.Equals(id, nodeTypeId, StringComparison.OrdinalIgnoreCase));
        }
    }
}
