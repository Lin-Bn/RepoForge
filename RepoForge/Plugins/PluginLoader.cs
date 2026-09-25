using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using RepoForge.Pipeline;

namespace RepoForge.Plugins;

public sealed class PluginLoader : IPluginRegistry
{
    private readonly List<IPlugin> _plugins = [];
    private readonly Dictionary<string, object> _factories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, INodeType> _nodeTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<INodeType> _nodeTypesOrdered = [];
    private readonly List<AssemblyLoadContext> _loadContexts = [];

    // ── IPlugin 注册/卸载 ────────────────────────────────────────────────

    public void Register(IPlugin plugin)
    {
        _plugins.Add(plugin);
        plugin.Activate(this);
    }

    /// <summary>逻辑卸载插件。调用者应在此之前手动 UnregisterNodeType/UnregisterFactory。</summary>
    public void Unload(string pluginId)
    {
        var plugin = _plugins.FirstOrDefault(p =>
            string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (plugin == null) return;
        _plugins.Remove(plugin);
    }

    /// <summary>移除一个已注册的工厂。</summary>
    public void UnregisterFactory(string nodeTypeId)
        => _factories.Remove(nodeTypeId);

    /// <summary>扫描目录加载外部 DLL 插件。</summary>
    public void LoadFromDirectory(string directory)
    {
        if (!Directory.Exists(directory)) return;

        foreach (var dllPath in Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var ctx = new AssemblyLoadContext(Path.GetFileNameWithoutExtension(dllPath), isCollectible: true);
                _loadContexts.Add(ctx);

                var assembly = ctx.LoadFromAssemblyPath(dllPath);
                var pluginTypes = assembly.GetExportedTypes()
                    .Where(t => t.IsClass && !t.IsAbstract && typeof(IPlugin).IsAssignableFrom(t));

                foreach (var type in pluginTypes)
                {
                    if (Activator.CreateInstance(type) is IPlugin plugin)
                        Register(plugin);
                }
            }
            catch
            {
                // 跳过无法加载的 DLL
            }
        }
    }

    // ── Factory 注册表 ───────────────────────────────────────────────────

    void IPluginRegistry.RegisterFactory<TParams>(IPipelineNodeFactory<TParams> factory)
        => _factories[factory.NodeTypeId] = factory;

    public IPipelineNodeFactory<TParams>? GetFactory<TParams>(string nodeTypeId)
        => _factories.TryGetValue(nodeTypeId, out var f) && f is IPipelineNodeFactory<TParams> typed
            ? typed
            : null;

    // ── NodeType 注册表（统一建节点入口） ────────────────────────────────

    public void RegisterNodeType(INodeType nodeType)
    {
        if (_nodeTypes.TryAdd(nodeType.NodeTypeId, nodeType))
            _nodeTypesOrdered.Add(nodeType);
    }

    public void UnregisterNodeType(string nodeTypeId)
    {
        if (_nodeTypes.Remove(nodeTypeId, out var removed))
            _nodeTypesOrdered.Remove(removed);
    }

    public INodeType? GetNodeType(string nodeTypeId)
        => _nodeTypes.TryGetValue(nodeTypeId, out var t) ? t : null;

    /// <summary>当前已注册的全部节点类型（注册顺序）。</summary>
    public IReadOnlyList<INodeType> NodeTypes => _nodeTypesOrdered;

    public IReadOnlyList<IPlugin> Plugins => _plugins;
}
