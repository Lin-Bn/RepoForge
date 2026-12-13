using System.Text.Json.Serialization;

namespace RepoForge.Models.Pipeline;

/// <summary>
/// 节点配置基类。
/// <para>
/// 序列化走 <see cref="NodeConfigConverter"/>（<c>$type</c> 判别符 + <see cref="NodeConfigRegistry"/>），
/// 因此**不再需要**在宿主里维护 <c>[JsonDerivedType]</c> 白名单：
/// 外部插件只要在 <see cref="Pipeline.INodeType.ConfigType"/> 里声明配置类型即可。
/// </para>
/// </summary>
[JsonConverter(typeof(NodeConfigConverter))]
public abstract class NodeConfig
{
    public string NodeTypeId { get; init; } = string.Empty;
    public abstract ValidationResult Validate();
    public abstract NodeConfig Clone();
}
