using System.Text.Json;
using RepoForge.Models.Pipeline;
using RepoForge.Plugins;

namespace RepoForge.Tests;

/// <summary>
/// D1：节点配置类型的动态注册。内置 9 种通过静态注册表映射，外部插件通过
/// <see cref="INodeType.ConfigType"/> 自动登记——模板里的 <c>$type</c> 不再依赖宿主的封闭白名单。
/// </summary>
[TestClass]
public class NodeConfigRegistryTests
{
    [DataTestMethod]
    [DataRow("MSBuild", typeof(MSBuildNodeConfig))]
    [DataRow("Git", typeof(GitNodeConfig))]
    [DataRow("GitCommit", typeof(GitCommitNodeConfig))]
    [DataRow("GitTag", typeof(GitTagNodeConfig))]
    [DataRow("GitPush", typeof(GitPushNodeConfig))]
    [DataRow("Script", typeof(ScriptNodeConfig))]
    [DataRow("VersionSave", typeof(VersionSaveNodeConfig))]
    [DataRow("VersionRead", typeof(VersionReadNodeConfig))]
    [DataRow("VersionBump", typeof(VersionBumpNodeConfig))]
    public void BuiltInDiscriminator_ResolvesToConfigType(string discriminator, Type expected)
    {
        Assert.IsTrue(NodeConfigRegistry.TryResolve(discriminator, out var actual));
        Assert.AreEqual(expected, actual, $"旧模板里的 $type=\"{discriminator}\" 必须仍能解析。");
    }

    [TestMethod]
    public void Register_SamePairTwice_IsIdempotent()
    {
        NodeConfigRegistry.Register("Test.Idempotent", typeof(IdempotentConfig));
        NodeConfigRegistry.Register("Test.Idempotent", typeof(IdempotentConfig));   // 不应抛

        Assert.IsTrue(NodeConfigRegistry.TryResolve("Test.Idempotent", out var resolved));
        Assert.AreEqual(typeof(IdempotentConfig), resolved);
    }

    [TestMethod]
    public void Register_ConflictingDiscriminator_Throws()
    {
        var ex = Assert.ThrowsException<InvalidOperationException>(
            () => NodeConfigRegistry.Register("MSBuild", typeof(GitNodeConfig)));

        StringAssert.Contains(ex.Message, "MSBuild");
    }

    [TestMethod]
    public void Register_NonNodeConfigType_Throws()
    {
        Assert.ThrowsException<ArgumentException>(
            () => NodeConfigRegistry.Register("Test.NotAConfig", typeof(string)));
    }

    [TestMethod]
    public void PluginRegistration_MakesExternalConfigRoundTrip()
    {
        var loader = new PluginLoader();
        loader.Register(new TestExternalPlugin());

        Assert.IsTrue(NodeConfigRegistry.TryResolve(TestExternalNodeConfig.Discriminator, out var resolved));
        Assert.AreEqual(typeof(TestExternalNodeConfig), resolved, "插件应自动登记自己的配置类型。");

        var model = new PipelineCanvasModel
        {
            Nodes =
            [
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.Script,
                    DisplayName = "External",
                    Config = new TestExternalNodeConfig
                    {
                        NodeTypeId = TestExternalNodeType.TypeId,
                        Payload = "hello"
                    }
                }
            ]
        };

        var json = JsonSerializer.Serialize(model);

        using (var doc = JsonDocument.Parse(json))
        {
            var discriminator = doc.RootElement
                .GetProperty("Nodes")[0]
                .GetProperty("Config")
                .GetProperty("$type")
                .GetString();
            Assert.AreEqual(TestExternalNodeConfig.Discriminator, discriminator,
                "序列化应写出插件的判别符。");
        }

        var restored = JsonSerializer.Deserialize<PipelineCanvasModel>(json);
        Assert.IsNotNull(restored);
        var config = restored.Nodes[0].Config as TestExternalNodeConfig;
        Assert.IsNotNull(config, "外部插件的配置类型应能被反序列化。");
        Assert.AreEqual("hello", config.Payload);
    }

    [TestMethod]
    public void UnknownDiscriminator_ThrowsJsonExceptionMentioningIt()
    {
        const string json = """
            {
              "Nodes": [
                { "Id": "n1", "Kind": "Script", "Config": { "$type": "Does.Not.Exist", "NodeTypeId": "x" } }
              ],
              "Edges": []
            }
            """;

        var ex = Assert.ThrowsException<JsonException>(
            () => JsonSerializer.Deserialize<PipelineCanvasModel>(json));

        StringAssert.Contains(ex.Message, "Does.Not.Exist");
    }

    [TestMethod]
    public void UnregisterNodeType_ReleasesConfigDiscriminator_ForHotReload()
    {
        var loader = new PluginLoader();
        try
        {
            loader.Register(new TestExternalPlugin());
            Assert.IsTrue(NodeConfigRegistry.TryResolve(TestExternalNodeConfig.Discriminator, out _),
                "插件注册后应登记自己的 $type。");

            loader.UnregisterNodeType(TestExternalNodeType.TypeId);

            Assert.IsFalse(NodeConfigRegistry.TryResolve(TestExternalNodeConfig.Discriminator, out _),
                "卸载节点类型必须同时注销配置判别符，否则重载同名插件会因判别符被占用而静默失败。");

            // 模拟热重载：同一判别符/类型应能重新登记
            loader.Register(new TestExternalPlugin());
            Assert.IsTrue(NodeConfigRegistry.TryResolve(TestExternalNodeConfig.Discriminator, out var resolved));
            Assert.AreEqual(typeof(TestExternalNodeConfig), resolved);
        }
        finally
        {
            loader.Unload("RepoForge.Tests.External");
        }
    }

    [TestMethod]
    public void MissingDiscriminator_ThrowsJsonException()
    {
        const string json = """
            {
              "Nodes": [
                { "Id": "n1", "Kind": "Script", "Config": { "NodeTypeId": "x" } }
              ],
              "Edges": []
            }
            """;

        var ex = Assert.ThrowsException<JsonException>(
            () => JsonSerializer.Deserialize<PipelineCanvasModel>(json));

        StringAssert.Contains(ex.Message, "$type");
    }

    /// <summary>只服务幂等性测试的独立配置类型，避免与插件夹具共用反向映射。</summary>
    private sealed class IdempotentConfig : NodeConfig
    {
        public override ValidationResult Validate() => ValidationResult.Ok();
        public override NodeConfig Clone() => new IdempotentConfig { NodeTypeId = NodeTypeId };
    }
}
