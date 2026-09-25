using System.Text.Json;
using RepoForge.Models;
using RepoForge.Models.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 节点模型与节点配置的集成：<see cref="PipelineNodeModel.Config"/> 的校验委托、
/// 克隆语义，以及模板 JSON 的多态往返（P1-b：运行时引用不落盘）。
/// </summary>
[TestClass]
public class PipelineNodeConfigTests
{
    // ── 校验委托 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void Validate_NoConfig_UsesLegacyKindSwitch()
    {
        var node = new PipelineNodeModel { Kind = PipelineNodeKind.MSBuild };

        Assert.IsFalse(node.HasConfig);
        Assert.IsNotNull(node.Validate(), "未迁移节点应走原有 Kind 校验分支。");
    }

    [TestMethod]
    public void Validate_WithIncompleteConfig_DelegatesToConfig()
    {
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.MSBuild,
            Config = new MSBuildNodeConfig { NodeTypeId = "MSBuild" }
        };

        Assert.IsTrue(node.HasConfig);
        Assert.AreEqual("Project path is required.", node.Validate());
    }

    [TestMethod]
    public void Validate_WithValidConfig_ReturnsNull()
    {
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.MSBuild,
            Config = new MSBuildNodeConfig
            {
                NodeTypeId = "MSBuild",
                ProjectPath = @"C:\repo\App.csproj"
            }
        };

        Assert.IsNull(node.Validate());
    }

    // ── 克隆语义 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void Clone_CopiesConfigButDropsRuntimeReference()
    {
        var live = new ProjectItem { Name = "Live", FilePath = @"C:\repo\Live.csproj" };
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.MSBuild,
            Config = new MSBuildNodeConfig
            {
                NodeTypeId = "MSBuild",
                ProjectPath = live.FilePath,
                Project = live
            }
        };

        var clone = node.Clone();

        Assert.IsNotNull(clone.Config);
        Assert.AreNotSame(node.Config, clone.Config, "配置应被复制而非共享引用。");
        var clonedCfg = (MSBuildNodeConfig)clone.Config!;
        Assert.AreEqual(live.FilePath, clonedCfg.ProjectPath);
        Assert.IsNull(clonedCfg.Project, "运行时引用不应参与克隆（模板序列化语义）。");
    }

    [TestMethod]
    public void Clone_NoConfig_KeepsLegacyFields()
    {
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.Script,
            DisplayName = "Legacy",
            X = 5,
            Y = 7,
            ScriptPath = @"C:\run.ps1"
        };

        var clone = node.Clone();

        Assert.IsNull(clone.Config);
        Assert.AreEqual("Legacy", clone.DisplayName);
        Assert.AreEqual(@"C:\run.ps1", clone.ScriptPath);
        Assert.AreEqual(5, clone.X);
        Assert.AreEqual(7, clone.Y);
    }

    // ── 模板 JSON 往返 ──────────────────────────────────────────────────────

    [TestMethod]
    public void Json_RoundTripsPolymorphicConfig_AndOmitsRuntimeReference()
    {
        var model = new PipelineCanvasModel
        {
            TemplateName = "Release",
            Nodes =
            [
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.MSBuild,
                    DisplayName = "MSBuild",
                    X = 10,
                    Y = 20,
                    Config = new MSBuildNodeConfig
                    {
                        NodeTypeId = "MSBuild",
                        ProjectPath = @"C:\repo\App.csproj",
                        Configuration = "Release",
                        // 运行时活对象：不应被序列化
                        Project = new ProjectItem { Name = "Live", FilePath = @"C:\repo\App.csproj" }
                    }
                }
            ]
        };

        var json = JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = true });

        StringAssert.Contains(json, "\"NodeTypeId\"");
        StringAssert.Contains(json, "\"ProjectPath\"");
        Assert.IsFalse(json.Contains("\"Project\""), "运行时引用（[JsonIgnore]）不应出现在模板 JSON 中。");

        var restored = JsonSerializer.Deserialize<PipelineCanvasModel>(json);

        Assert.IsNotNull(restored);
        Assert.AreEqual(1, restored!.Nodes.Count);

        var cfg = restored.Nodes[0].Config as MSBuildNodeConfig;
        Assert.IsNotNull(cfg, "多态配置应还原为 MSBuildNodeConfig。");
        Assert.AreEqual(@"C:\repo\App.csproj", cfg!.ProjectPath);
        Assert.AreEqual("Release", cfg.Configuration);
        Assert.AreEqual("MSBuild", cfg.NodeTypeId);
        Assert.IsNull(cfg.Project);
    }

    [TestMethod]
    public void Json_NodeWithoutConfig_RoundTripsAsNull()
    {
        var model = new PipelineCanvasModel
        {
            Nodes = [new PipelineNodeModel { Kind = PipelineNodeKind.Script, DisplayName = "Legacy" }]
        };

        var restored = JsonSerializer.Deserialize<PipelineCanvasModel>(JsonSerializer.Serialize(model));

        Assert.IsNotNull(restored);
        Assert.IsNull(restored!.Nodes[0].Config);
        Assert.IsFalse(restored.Nodes[0].HasConfig);
    }

    // ── 模板 JSON 降噪：派生 / 瞬态字段不落盘 ───────────────────────────────

    [TestMethod]
    public void Json_DoesNotPersistDerivedOrTransientState()
    {
        var model = new PipelineCanvasModel
        {
            Nodes =
            [
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.MSBuild,
                    DisplayName = "App",
                    X = 10,
                    Y = 20,
                    IsSelected = true,
                    IsRunning = true,
                    RunSuccess = true,
                    Config = new MSBuildNodeConfig
                    {
                        NodeTypeId = "MSBuild",
                        ProjectPath = @"C:\repo\App.csproj"
                    }
                }
            ]
        };

        var json = JsonSerializer.Serialize(model);

        foreach (var noise in new[]
                 {
                     "\"InputPort\"", "\"OutputPort\"", "\"HasConfig\"",
                     "\"IsSelected\"", "\"IsRunning\"", "\"RunSuccess\""
                 })
            Assert.IsFalse(json.Contains(noise), $"模板 JSON 不应包含派生/瞬态字段 {noise}。");

        // 真正需要持久化的字段必须保留
        StringAssert.Contains(json, "\"X\"");
        StringAssert.Contains(json, "\"Y\"");
        StringAssert.Contains(json, "\"DisplayName\"");
        StringAssert.Contains(json, "\"Config\"");
        StringAssert.Contains(json, "\"ProjectPath\"");
    }

    [TestMethod]
    public void Json_RestoredNode_ResetsTransientStateButKeepsPlacement()
    {
        var model = new PipelineCanvasModel
        {
            Nodes =
            [
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.MSBuild,
                    DisplayName = "App",
                    X = 10,
                    Y = 20,
                    IsSelected = true,
                    RunSuccess = true
                }
            ]
        };

        var restored = JsonSerializer.Deserialize<PipelineCanvasModel>(JsonSerializer.Serialize(model));

        var node = restored!.Nodes[0];
        Assert.AreEqual(10.0, node.X);
        Assert.AreEqual(20.0, node.Y);
        Assert.AreEqual("App", node.DisplayName);

        Assert.IsFalse(node.IsSelected, "瞬态选中状态不应随模板还原（否则与 SelectedNode 不一致）。");
        Assert.IsFalse(node.IsRunning, "执行中标志不应随模板还原。");
        Assert.IsNull(node.RunSuccess, "上次执行结果不应随模板还原。");
    }
}
