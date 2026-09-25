namespace RepoForge.Models.Pipeline;

/// <summary>
/// 节点类型自描述。插件通过此接口向编辑器声明自己能创建的节点类型及其参数。
/// </summary>
public interface INodeDescriptor
{
    string NodeTypeId { get; }
    string DisplayName { get; }
    string Category { get; }
    string Color { get; }
    bool CanUnload { get; }
    Type ConfigType { get; }
    IReadOnlyList<ParameterGroup> ParameterGroups { get; }

    NodeConfig CreateDefaultConfig();
    ValidationResult Validate(NodeConfig config);
}
