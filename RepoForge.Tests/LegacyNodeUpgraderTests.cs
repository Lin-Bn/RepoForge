using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Script;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// 旧模板兼容（Step 2 · D2）：Step 1 之前的模板把配置存在 <see cref="PipelineNodeModel"/> 的
/// 扁平字段上，载入时须由节点类型把它们搬进 <see cref="PipelineNodeModel.Config"/>。
/// 未迁移的 Kind 必须保持原样（由既有 legacy 路径处理）。
/// </summary>
[TestClass]
public class LegacyNodeUpgraderTests
{
    private static NodeTypeCatalog Catalog() => new(new INodeType[]
    {
        new MSBuildNodeType(new BuildService()),
        new ScriptNodeType()
    });

    // ── 已迁移 Kind：扁平字段 → Config ──────────────────────────────────────

    [TestMethod]
    public void MsBuild_FlatFields_MigrateIntoConfig()
    {
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.MSBuild,
            DisplayName = "MSBuild",
            ProjectName = @"C:\repo\App\App.csproj",
            Configuration = "Release",
            Platform = "x64",
            Target = "Rebuild",
            ExtraArgs = "/warnAsError",
            Verbosity = "normal",
            TimeoutSeconds = 120
        };

        Assert.IsNull(node.Config);
        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(node, Catalog()));

        var cfg = node.Config as MSBuildNodeConfig;
        Assert.IsNotNull(cfg);
        Assert.AreEqual("MSBuild", cfg!.NodeTypeId);
        Assert.AreEqual(@"C:\repo\App\App.csproj", cfg.ProjectPath);
        Assert.AreEqual("Release", cfg.Configuration);
        Assert.AreEqual("x64", cfg.Platform);
        Assert.AreEqual("Rebuild", cfg.Target);
        Assert.AreEqual("/warnAsError", cfg.ExtraArguments);
        Assert.AreEqual("normal", cfg.Verbosity);
        Assert.AreEqual(120, cfg.TimeoutSeconds);

        Assert.IsTrue(node.HasConfig);
        Assert.IsNull(node.Validate(), "迁移后校验应委托给配置并通过。");
    }

    [TestMethod]
    public void Script_FlatFields_MigrateIntoConfig()
    {
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.Script,
            DisplayName = "Run Script",
            ScriptPath = @"C:\repo\tools\build.ps1",
            ScriptArgs = "--fast"
        };

        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(node, Catalog()));

        var cfg = node.Config as ScriptNodeConfig;
        Assert.IsNotNull(cfg);
        Assert.AreEqual("Script", cfg!.NodeTypeId);
        Assert.AreEqual(@"C:\repo\tools\build.ps1", cfg.ScriptPath);
        Assert.AreEqual("--fast", cfg.Arguments,
            "旧扁平字段 ScriptArgs 过去从未被读取，迁移后应真正生效。");
    }

    [TestMethod]
    public void MsBuild_BlankOrNullFlatStrings_FallBackToDefaults()
    {
        // 老 JSON 显式写 "Configuration": null 是可能的（setter 允许 null）
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.MSBuild,
            Configuration = null!,
            Target = "  ",
            Verbosity = null!,
            TimeoutSeconds = 0
        };

        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(node, Catalog()));

        var cfg = (MSBuildNodeConfig)node.Config!;
        Assert.AreEqual("Debug", cfg.Configuration);
        Assert.AreEqual("Build", cfg.Target);
        Assert.AreEqual("minimal", cfg.Verbosity);
        Assert.AreEqual(300, cfg.TimeoutSeconds);
    }

    // ── 未迁移 Kind：保持原样 ───────────────────────────────────────────────

    [TestMethod]
    public void NotMigratedKind_IsLeftUntouched()
    {
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.Git,
            RepoRoot = @"C:\repo"
        };

        Assert.IsFalse(LegacyNodeUpgrader.TryUpgrade(node, Catalog()),
            "Git 尚未迁移，不应被升级。");
        Assert.IsNull(node.Config);
    }

    [TestMethod]
    public void NodeWithoutRegisteredType_IsLeftUntouched()
    {
        // 插件未加载时不应把节点升级成一个「无类型可执行」的配置
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.Script,
            ScriptPath = @"C:\repo\tools\build.ps1"
        };

        Assert.IsFalse(LegacyNodeUpgrader.TryUpgrade(node, catalog: null));
        Assert.IsNull(node.Config);
    }

    [TestMethod]
    public void AlreadyConfiguredNode_IsNotTouched()
    {
        var existing = new ScriptNodeConfig
        {
            NodeTypeId = "Script",
            ScriptPath = @"C:\repo\keep-me.ps1"
        };
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.Script,
            Config = existing,
            ScriptPath = @"C:\repo\other.ps1"
        };

        Assert.IsFalse(LegacyNodeUpgrader.TryUpgrade(node, Catalog()));
        Assert.AreSame(existing, node.Config, "已有配置不应被覆盖。");
    }

    // ── 批量 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void UpgradeAll_ReturnsUpgradedCount()
    {
        var nodes = new List<PipelineNodeModel>
        {
            new() { Kind = PipelineNodeKind.MSBuild, ProjectName = @"C:\repo\A.csproj" },
            new() { Kind = PipelineNodeKind.Script, ScriptPath = @"C:\repo\a.bat" },
            new() { Kind = PipelineNodeKind.Git, RepoRoot = @"C:\repo" }   // 未迁移
        };

        Assert.AreEqual(2, LegacyNodeUpgrader.UpgradeAll(nodes, Catalog()));
        Assert.IsTrue(nodes[0].HasConfig);
        Assert.IsTrue(nodes[1].HasConfig);
        Assert.IsFalse(nodes[2].HasConfig);
    }
}
