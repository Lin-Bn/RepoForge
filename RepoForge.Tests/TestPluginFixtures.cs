using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins;

namespace RepoForge.Tests;

/// <summary>
/// 模拟"外部插件"：自定义 <see cref="NodeConfig"/> 子类 + <see cref="INodeType"/> + <see cref="IPlugin"/>。
/// 用来验证 D1：新增配置类型不再需要改宿主里的序列化白名单。
/// </summary>
public sealed class TestExternalNodeConfig : NodeConfig
{
    public const string Discriminator = "Test.External";

    public string Payload { get; set; } = string.Empty;

    public override ValidationResult Validate() => ValidationResult.Ok();

    public override NodeConfig Clone() => new TestExternalNodeConfig
    {
        NodeTypeId = NodeTypeId,
        Payload = Payload
    };
}

public sealed class TestExternalNodeType : INodeType
{
    public const string TypeId = TestExternalNodeConfig.Discriminator;

    public string NodeTypeId => TypeId;
    public string DisplayName => "External";
    public string Category => "Test";
    public string Color => "#123456";
    public PipelineNodeKind Kind => PipelineNodeKind.Script;

    /// <summary>外部插件声明自己的配置类型 → 宿主据此登记 <c>$type</c>。</summary>
    public Type? ConfigType => typeof(TestExternalNodeConfig);

    public NodeConfig CreateDefaultConfig() => new TestExternalNodeConfig { NodeTypeId = TypeId };

    public IReadOnlyList<ParameterGroup> ParameterGroups { get; } =
    [
        new ParameterGroup
        {
            GroupName = "External",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(TestExternalNodeConfig.Payload),
                    DisplayName = "Payload",
                    ValueType = PropertyValueType.TextBox
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is TestExternalNodeConfig
            ? ValidationResult.Ok()
            : ValidationResult.Fail($"需要 {nameof(TestExternalNodeConfig)}。");

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context) => new TestExternalNode();
}

internal sealed class TestExternalNode : IPipelineNode
{
    public string Name => "External";

    public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
        => Task.FromResult(NodeResult.Ok());
}

public sealed class TestExternalPlugin : IPlugin
{
    public string Id => "RepoForge.Tests.External";
    public string DisplayName => "Test External";

    public void Activate(IPluginRegistry registry) => registry.RegisterNodeType(new TestExternalNodeType());
}
