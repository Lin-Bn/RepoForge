using System.Text.Json;
using System.Text.Json.Serialization;

namespace RepoForge.Models.Pipeline;

/// <summary>
/// <see cref="NodeConfig"/> 的多态序列化器：用 <c>$type</c> 判别符 + <see cref="NodeConfigRegistry"/>，
/// 取代原先封闭的 <c>[JsonDerivedType]</c> 白名单，使外部插件也能定义自己的配置类型。
/// <para>
/// 兼容性：旧模板里的 <c>$type</c> 名称与内置注册表完全一致，因此无需迁移；
/// 未知判别符会抛出带名称与原因的错误，由载入方提示用户（而不是静默丢节点）。
/// </para>
/// </summary>
public sealed class NodeConfigConverter : JsonConverter<NodeConfig>
{
    private const string Discriminator = "$type";

    public override NodeConfig Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("节点配置必须是 JSON 对象。");

        if (!root.TryGetProperty(Discriminator, out var typeElement) ||
            typeElement.ValueKind != JsonValueKind.String)
            throw new JsonException($"节点配置缺少 \"{Discriminator}\" 判别符。");

        var discriminator = typeElement.GetString();
        if (!NodeConfigRegistry.TryResolve(discriminator, out var configType) || configType == null)
            throw new JsonException(
                $"未知的节点配置类型 \"{discriminator}\"：对应插件未加载，" +
                $"或插件没有在 INodeType.ConfigType 里声明配置类型。");

        return root.Deserialize(configType, options) as NodeConfig
               ?? throw new JsonException(
                   $"无法把节点配置 \"{discriminator}\" 反序列化为 {configType.Name}。");
    }

    public override void Write(Utf8JsonWriter writer, NodeConfig value, JsonSerializerOptions options)
    {
        var runtimeType = value.GetType();
        var discriminator = NodeConfigRegistry.GetDiscriminator(runtimeType) ?? runtimeType.Name;

        writer.WriteStartObject();
        writer.WriteString(Discriminator, discriminator);

        // 以**运行时类型**序列化负载（静态类型是具体配置类，不会再次进入本转换器）
        var payload = JsonSerializer.SerializeToElement(value, runtimeType, options);
        foreach (var property in payload.EnumerateObject())
        {
            if (property.NameEquals(Discriminator)) continue;
            property.WriteTo(writer);
        }

        writer.WriteEndObject();
    }

    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(NodeConfig);
}
