using RepoForge.Models.Pipeline;

namespace RepoForge.Pipeline;

/// <summary>
/// 节点类型目录：聚合当前可用的全部节点类型（普通列表，无需通用插件注册表）。
/// 工具箱、属性面板与建节点均从此目录取用。
/// </summary>
public sealed class NodeTypeCatalog
{
    private readonly Dictionary<string, INodeType> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<INodeType> _ordered = [];

    public NodeTypeCatalog(IEnumerable<INodeType> types)
    {
        foreach (var type in types)
            if (_byId.TryAdd(type.NodeTypeId, type))
                _ordered.Add(type);
    }

    /// <summary>全部节点类型（注册顺序）。</summary>
    public IReadOnlyList<INodeType> All => _ordered;

    /// <summary>按类型标识取节点类型。</summary>
    public INodeType? Get(string? nodeTypeId)
        => !string.IsNullOrWhiteSpace(nodeTypeId) && _byId.TryGetValue(nodeTypeId, out var t) ? t : null;

    /// <summary>按画布节点种类取节点类型（用于工具箱与画布集成，别名 Kind 也可命中）。</summary>
    public INodeType? GetByKind(PipelineNodeKind kind)
        => _ordered.FirstOrDefault(t => t.Kind == kind || t.AliasKinds.Contains(kind));

    public bool IsEmpty => _ordered.Count == 0;
}
