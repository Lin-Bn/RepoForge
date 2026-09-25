using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Git;
using RepoForge.Plugins.Script;
using RepoForge.Plugins.Version;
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
        new ScriptNodeType(),
        new GitNodeType(),
        new GitCommitNodeType(),
        new GitTagNodeType(),
        new GitPushNodeType(),
        new VersionSaveNodeType(),
        new VersionReadNodeType(),
        new VersionBumpNodeType()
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
    public void KindWithoutRegisteredType_IsLeftUntouched()
    {
        // 9 个 Kind 已全部迁移：只有「对应插件未加载」时才会保留旧节点
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.VersionRead,
            VersionFilePath = @"C:\repo\version.h"
        };

        Assert.IsFalse(LegacyNodeUpgrader.TryUpgrade(node, new NodeTypeCatalog([])));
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
            new() { Kind = PipelineNodeKind.GitPush, RepoRoot = @"C:\repo" },
            new() { Kind = PipelineNodeKind.VersionRead, VersionFilePath = @"C:\repo\v.h" }
        };

        Assert.AreEqual(4, LegacyNodeUpgrader.UpgradeAll(nodes, Catalog()));
        Assert.IsTrue(nodes.All(n => n.HasConfig), "9 个 Kind 都已迁移，应全部被升级。");
    }

    // ── Version 系列 ──────────────────────────────────────────────────────

    [TestMethod]
    public void VersionSeries_MigrateFlatFields()
    {
        var save = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.VersionSave,
            RepoRoot = @"C:\repo",
            VersionFilePath = @"C:\repo\version.h",
            VersionTagName = "v9.9.9"   // 旧面板显示过但从未被读取
        };
        var read = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.VersionRead,
            VersionFilePath = @"C:\repo\version.h"
        };
        var bump = new PipelineNodeModel { Kind = PipelineNodeKind.VersionBump };

        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(save, Catalog()));
        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(read, Catalog()));
        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(bump, Catalog()));

        var saveCfg = (VersionSaveNodeConfig)save.Config!;
        Assert.AreEqual(@"C:\repo", saveCfg.RepoRoot);
        Assert.AreEqual(@"C:\repo\version.h", saveCfg.VersionFilePath);
        Assert.IsNull(saveCfg.Major, "扁平模型没有版本号三件套 → 保持「未指定」而非静默写 0。");

        var readCfg = (VersionReadNodeConfig)read.Config!;
        Assert.AreEqual(@"C:\repo\version.h", readCfg.FilePath);

        var bumpCfg = (VersionBumpNodeConfig)bump.Config!;
        Assert.AreEqual("patch", bumpCfg.Strategy);
    }

    [TestMethod]
    public void VersionAliasKind_MigratesToVersionSave()
    {
        // PipelineNodeKind.Version 是 VersionSave 的别名（旧模板里可能存的是它）
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.Version,
            VersionFilePath = @"C:\repo\version.h"
        };

        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(node, Catalog()));

        var cfg = node.Config as VersionSaveNodeConfig;
        Assert.IsNotNull(cfg);
        Assert.AreEqual("VersionSave", cfg!.NodeTypeId);
    }

    // ── Git 系列（含 Kind → Operation 的推导） ──────────────────────────────

    [TestMethod]
    public void GitPullAndGitFetch_MigrateToGitConfigWithMatchingOperation()
    {
        var pull = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitPull,
            RepoRoot = @"C:\repo",
            Prune = true
        };
        var fetch = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitFetch,
            RepoRoot = @"C:\repo",
            Prune = false
        };

        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(pull, Catalog()));
        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(fetch, Catalog()));

        var pullCfg = (GitNodeConfig)pull.Config!;
        Assert.AreEqual("Git", pullCfg.NodeTypeId, "GitPull 应交由 GitNodeType 处理（AliasKinds）。");
        Assert.AreEqual("pull", pullCfg.Operation);
        Assert.IsTrue(pullCfg.Prune);

        var fetchCfg = (GitNodeConfig)fetch.Config!;
        Assert.AreEqual("fetch", fetchCfg.Operation, "原 Kind 为 GitFetch 时应迁移为 fetch。");
        Assert.IsFalse(fetchCfg.Prune);
    }

    [TestMethod]
    public void GitCommitAndGitTagAndGitPush_MigrateFlatFields()
    {
        var commit = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitCommit,
            RepoRoot = @"C:\repo",
            VersionFilePath = @"C:\repo\version.h",
            Message = "Release"
        };
        var tag = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitTag,
            RepoRoot = @"C:\repo",
            VersionTagName = "v1.0.0",
            Message = "Release 1.0"
        };
        var push = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitPush,
            RepoRoot = @"C:\repo",
            VersionTagName = "v1.0.0"
        };

        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(commit, Catalog()));
        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(tag, Catalog()));
        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(push, Catalog()));

        var commitCfg = (GitCommitNodeConfig)commit.Config!;
        Assert.AreEqual(@"C:\repo\version.h", commitCfg.FilePath);
        Assert.AreEqual("Release", commitCfg.Message);

        var tagCfg = (GitTagNodeConfig)tag.Config!;
        Assert.AreEqual("v1.0.0", tagCfg.TagName);
        Assert.AreEqual("Release 1.0", tagCfg.Message);

        var pushCfg = (GitPushNodeConfig)push.Config!;
        Assert.AreEqual("v1.0.0", pushCfg.TagName, "旧 VersionTagName 应迁移为 TagName（此前会丢失）。");
        Assert.IsTrue(pushCfg.PushTags);
    }
}
