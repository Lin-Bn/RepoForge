using RepoForge.Models.Pipeline;

namespace RepoForge.Pipeline;

/// <summary>
/// 旧模板兼容（Step 2 · D2）。
/// <para>
/// Step 1 之前，节点配置存放在 <see cref="PipelineNodeModel"/> 的扁平字段上（<c>ProjectName</c> /
/// <c>RepoRoot</c> / <c>ScriptPath</c> …），没有 <see cref="PipelineNodeModel.Config"/>。
/// 载入这类模板时，节点的 <c>Config</c> 为 <c>null</c> —— 而已迁移的 Kind 不再有 legacy 兜底分支，
/// 会直接变成「不可执行的节点」。
/// </para>
/// <para>
/// 这里按 Kind 找已注册的节点类型，交给它把自己的扁平字段搬成配置（<see cref="INodeType.MigrateLegacy"/>）。
/// 升级后 <c>HasConfig == true</c>，再保存即写出新格式 —— 老模板自动完成迁移。
/// 尚未迁移的 Kind 返回 <c>null</c>，保持原样，由宿主既有的 legacy 路径处理。
/// </para>
/// </summary>
public static class LegacyNodeUpgrader
{
    /// <summary>尝试升级单个节点；返回 <c>true</c> 表示已升级为 Config 驱动。</summary>
    public static bool TryUpgrade(PipelineNodeModel node, NodeTypeCatalog? catalog)
    {
        if (node.Config != null) return false;

        var config = catalog?.GetByKind(node.Kind)?.MigrateLegacy(node);
        if (config == null) return false;

        node.Config = config;
        // 升级后清空旧扁平字段：重新序列化时不再携带它们（旧模板读取不受影响）
        node.ClearLegacyFields();
        return true;
    }

    /// <summary>升级一批节点，返回实际升级的数量。</summary>
    public static int UpgradeAll(IEnumerable<PipelineNodeModel> nodes, NodeTypeCatalog? catalog)
    {
        int upgraded = 0;
        foreach (var node in nodes)
            if (TryUpgrade(node, catalog))
                upgraded++;

        return upgraded;
    }
}
