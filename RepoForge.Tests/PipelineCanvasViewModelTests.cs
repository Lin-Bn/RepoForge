using System.Text.Json;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Git;
using RepoForge.Plugins.Script;
using RepoForge.Plugins.Version;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 画布 ViewModel 的节点类型集成：工具箱由目录驱动、AddNode 自动挂默认配置、
/// 选中节点驱动数据化参数面板。
/// </summary>
[TestClass]
public class PipelineCanvasViewModelTests
{
    private static PipelineCanvasViewModel CanvasWithMsBuild()
    {
        var vm = new PipelineCanvasViewModel();
        vm.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
        {
            new MSBuildNodeType(new BuildService())
        }));
        return vm;
    }

    private static PipelineCanvasViewModel CanvasWithMsBuildAndScript()
    {
        var vm = new PipelineCanvasViewModel();
        vm.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
        {
            new MSBuildNodeType(new BuildService()),
            new ScriptNodeType()
        }));
        return vm;
    }

    // ── 工具箱 ──────────────────────────────────────────────────────────────

    [TestMethod]
    public void Toolbox_AndNodes_UseTypeColorMetadata()
    {
        var vm = new PipelineCanvasViewModel();
        var gitPush = new GitPushNodeType();
        var versionRead = new VersionReadNodeType();
        vm.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
        {
            new MSBuildNodeType(new BuildService()),
            gitPush,
            versionRead
        }));

        var toolboxItem = vm.ToolboxItems.Single(t => t.Kind == PipelineNodeKind.GitPush);
        Assert.AreEqual(gitPush.Color, toolboxItem.Color,
            "工具箱颜色应直接来自节点类型元数据（新增类型不再需要改 XAML 触发器）。");
        Assert.AreNotEqual("#EEEEEE", toolboxItem.Background,
            "工具箱背景应由类型颜色向白色混合得到，而不是固定灰。");

        var pushNode = vm.AddNode(PipelineNodeKind.GitPush, 0, 0);
        Assert.AreEqual(gitPush.Color, pushNode.Color, "画布节点颜色应来自节点类型元数据。");

        var readNode = vm.AddNode(PipelineNodeKind.VersionRead, 0, 0);
        Assert.AreEqual(versionRead.Color, readNode.Color, "版本读取节点应有自己的颜色。");
    }

    [TestMethod]
    public void Toolbox_ComesOnlyFromTheCatalog()
    {
        var vm = CanvasWithMsBuild();

        Assert.AreEqual(1, vm.ToolboxItems.Count,
            "工具箱完全由节点目录驱动：目录里只有 MSBuild 时不应再冒出内置回退条目。");
        Assert.AreEqual(PipelineNodeKind.MSBuild, vm.ToolboxItems[0].Kind);
        Assert.IsFalse(vm.ToolboxItems.Any(t => t.Kind == PipelineNodeKind.Git),
            "Git 不再有内置回退条目。");
    }

    [TestMethod]
    public void Toolbox_HasNoDuplicateKinds()
    {
        var vm = CanvasWithMsBuild();

        CollectionAssert.AllItemsAreUnique(
            vm.ToolboxItems.Select(t => t.Kind).ToList(),
            "同一 Kind 不应同时来自目录与内置条目。");
    }

    [TestMethod]
    public void Toolbox_LabelComesFromNodeType()
    {
        var vm = CanvasWithMsBuild();

        var item = vm.ToolboxItems.First(t => t.Kind == PipelineNodeKind.MSBuild);

        Assert.AreEqual("MSBuild", item.Label);
        Assert.IsFalse(string.IsNullOrWhiteSpace(item.Color));
    }

    [TestMethod]
    public void Toolbox_WithoutAnyType_IsEmpty()
    {
        var vm = new PipelineCanvasViewModel();

        vm.SetNodeTypes(new NodeTypeCatalog(Array.Empty<INodeType>()));

        Assert.AreEqual(0, vm.ToolboxItems.Count,
            "没有任何节点类型时工具箱为空（不再有硬编码的内置条目）。");
    }

    // ── AddNode：默认配置挂载 ───────────────────────────────────────────────

    [TestMethod]
    public void AddNode_MigratedKind_AttachesDefaultConfig()
    {
        var vm = CanvasWithMsBuild();

        var node = vm.AddNode(PipelineNodeKind.MSBuild, 10, 20);

        Assert.IsTrue(node.HasConfig);
        Assert.IsNotNull(node.Config as MSBuildNodeConfig);
        Assert.AreEqual("MSBuild", node.DisplayName);
    }

    [TestMethod]
    public void AddNode_LegacyKind_HasNoConfig()
    {
        var vm = CanvasWithMsBuild();

        var node = vm.AddNode(PipelineNodeKind.Script, 0, 0);

        Assert.IsFalse(node.HasConfig);
        Assert.IsNull(node.Config);
    }

    [TestMethod]
    public void AddNode_WithoutCatalog_MigratedKindFallsBackToLegacy()
    {
        var vm = new PipelineCanvasViewModel();
        vm.SetNodeTypes(new NodeTypeCatalog(Array.Empty<INodeType>()));

        var node = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);

        Assert.IsFalse(node.HasConfig, "无节点类型注册时应退化为旧路径而非抛异常。");
    }

    // ── 参数面板联动 ────────────────────────────────────────────────────────

    [TestMethod]
    public void SelectingMigratedNode_BuildsParameterGroups()
    {
        var vm = CanvasWithMsBuild();

        var node = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);   // AddNode 会选中该节点

        Assert.AreSame(node, vm.SelectedNode);
        Assert.IsTrue(vm.HasDataDrivenParams);
        Assert.AreEqual(2, vm.SelectedParameterGroups.Count, "MSBuild 应有两组参数（Project / Build Options）。");
        Assert.IsTrue(vm.SelectedParameterGroups
            .SelectMany(g => g.Parameters)
            .Any(p => p.Key == nameof(MSBuildNodeConfig.ProjectPath)));
    }

    [TestMethod]
    public void SelectingLegacyNode_ClearsParameterGroups()
    {
        var vm = CanvasWithMsBuild();
        vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);

        vm.SelectedNode = vm.AddNode(PipelineNodeKind.Script, 0, 0);

        Assert.IsFalse(vm.HasDataDrivenParams);
        Assert.AreEqual(0, vm.SelectedParameterGroups.Count);
    }

    [TestMethod]
    public void ParameterEdit_WritesThroughToNodeConfig()
    {
        var vm = CanvasWithMsBuild();
        var node = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);

        var projectPath = vm.SelectedParameterGroups
            .SelectMany(g => g.Parameters)
            .Single(p => p.Key == nameof(MSBuildNodeConfig.ProjectPath));

        projectPath.Value = @"C:\repo\App.csproj";

        var cfg = (MSBuildNodeConfig)node.Config!;
        Assert.AreEqual(@"C:\repo\App.csproj", cfg.ProjectPath,
            "面板编辑应直接写入节点的配置对象。");
        Assert.IsNull(node.Validate(), "填写后校验应通过。");
    }

    // ── 画布节点标题跟随节点类型推导 ────────────────────────────────────────

    [TestMethod]
    public void ParameterEdit_SettingProjectPath_RenamesNodeToProjectFileName()
    {
        var vm = CanvasWithMsBuild();
        var node = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        Assert.AreEqual("MSBuild", node.DisplayName, "初始标题应为节点类型名。");

        // 与旧版“浏览并载入工程”行为对齐：改标题不依赖对话框，走参数写入链路
        ProjectPathParameter(vm).Value = @"C:\repo\My.App\My.App.csproj";

        Assert.AreEqual("My.App", node.DisplayName,
            "选定工程后画布节点标题应变为工程文件名。");
    }

    [TestMethod]
    public void ParameterEdit_ClearingProjectPath_KeepsExistingTitle()
    {
        var vm = CanvasWithMsBuild();
        var node = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        var projectPath = ProjectPathParameter(vm);

        projectPath.Value = @"C:\repo\My.App\My.App.csproj";
        Assert.AreEqual("My.App", node.DisplayName);

        projectPath.Value = string.Empty;

        Assert.AreEqual("My.App", node.DisplayName,
            "清空工程路径时推导结果为 null，应保持原标题而不覆盖。");
    }

    [TestMethod]
    public void ParameterEdit_UnrelatedParameter_DoesNotRenameNode()
    {
        var vm = CanvasWithMsBuild();
        var node = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);

        var timeout = vm.SelectedParameterGroups
            .SelectMany(g => g.Parameters)
            .Single(p => p.Key == nameof(MSBuildNodeConfig.TimeoutSeconds));
        timeout.Value = "120";

        Assert.AreEqual("MSBuild", node.DisplayName,
            "未选工程时改写其他参数不应影响节点标题。");
    }

    private static ParameterItemViewModel ProjectPathParameter(PipelineCanvasViewModel vm)
        => vm.SelectedParameterGroups
            .SelectMany(g => g.Parameters)
            .Single(p => p.Key == nameof(MSBuildNodeConfig.ProjectPath));

    // ── Script 迁移后的画布集成 ──────────────────────────────────────────────

    [TestMethod]
    public void Toolbox_IncludesScriptFromCatalog()
    {
        var vm = CanvasWithMsBuildAndScript();

        var item = vm.ToolboxItems.First(t => t.Kind == PipelineNodeKind.Script);
        Assert.AreEqual("Script", item.Label, "Script 条目应来自节点目录而非内置回退。");
    }

    [TestMethod]
    public void AddNode_ScriptKind_AttachesScriptConfig()
    {
        var vm = CanvasWithMsBuildAndScript();

        var node = vm.AddNode(PipelineNodeKind.Script, 0, 0);

        Assert.IsTrue(node.HasConfig);
        Assert.IsNotNull(node.Config as ScriptNodeConfig);
        Assert.IsTrue(vm.HasDataDrivenParams, "Script 应改为数据驱动参数面板。");
        Assert.AreEqual(0, vm.SelectedParameterGroups
            .SelectMany(g => g.Parameters)
            .Count(p => p.Key == nameof(ScriptNodeConfig.ProjectPaths)),
            "程序化专用的 ProjectPaths 不应出现在面板上。");
    }

    [TestMethod]
    public void AddNode_ScriptKind_EditingScriptPath_RenamesNode()
    {
        var vm = CanvasWithMsBuildAndScript();
        var node = vm.AddNode(PipelineNodeKind.Script, 0, 0);

        var scriptPath = vm.SelectedParameterGroups
            .SelectMany(g => g.Parameters)
            .Single(p => p.Key == nameof(ScriptNodeConfig.ScriptPath));
        scriptPath.Value = @"C:\repo\tools\build-all.ps1";

        Assert.AreEqual("build-all", node.DisplayName,
            "选定脚本后画布节点标题应跟随脚本文件名。");
    }

    // ── 旧模板载入：自动升级为 Config 驱动 ──────────────────────────────────

    [TestMethod]
    public void LoadLegacyTemplate_UpgradesFlatFieldNodesToConfig()
    {
        var vm = CanvasWithMsBuildAndScript();

        // 模拟 Step 1 之前的模板：只有扁平字段，没有 Config
        var legacy = new PipelineCanvasModel
        {
            Nodes =
            [
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.MSBuild,
                    DisplayName = "MSBuild",
                    ProjectName = @"C:\repo\App\App.csproj"
                },
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.Script,
                    DisplayName = "Run Script",
                    ScriptPath = @"C:\repo\tools\build.ps1",
                    ScriptArgs = "--fast"
                },
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.Git,
                    DisplayName = "Git",
                    RepoRoot = @"C:\repo"
                }
            ]
        };

        vm.DeserializeFromJson(JsonSerializer.Serialize(legacy));

        Assert.IsTrue(vm.Nodes[0].HasConfig, "旧 MSBuild 节点应被升级。");
        Assert.IsTrue(vm.Nodes[1].HasConfig, "旧 Script 节点应被升级。");
        Assert.AreEqual("--fast", ((ScriptNodeConfig)vm.Nodes[1].Config!).Arguments);
        Assert.IsFalse(vm.Nodes[2].HasConfig, "尚未迁移的 Git 节点应保持原样。");

        // 升级后参数面板应立即可用
        vm.SelectedNode = vm.Nodes[1];
        Assert.IsTrue(vm.HasDataDrivenParams);
        Assert.IsTrue(vm.SelectedParameterGroups.Count > 0);
    }

    // ── Git 系列迁移后的画布集成 ────────────────────────────────────────────

    private static PipelineCanvasViewModel CanvasWithAllMigratedTypes()
    {
        var vm = new PipelineCanvasViewModel();
        vm.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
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
        }));
        return vm;
    }

    [TestMethod]
    public void Toolbox_GitEntriesComeFromCatalogAndStayUnique()
    {
        var vm = CanvasWithAllMigratedTypes();

        foreach (var kind in new[]
                 {
                     PipelineNodeKind.Git, PipelineNodeKind.GitCommit,
                     PipelineNodeKind.GitTag, PipelineNodeKind.GitPush
                 })
        {
            Assert.IsTrue(vm.ToolboxItems.Any(t => t.Kind == kind), $"{kind} 应出现在工具箱。");
        }

        CollectionAssert.AllItemsAreUnique(
            vm.ToolboxItems.Select(t => t.Kind).ToList(),
            "同一 Kind 不应同时来自目录与内置条目。");

        // GitPull / GitFetch 已由 Git 覆盖（别名），不应再作为独立工具箱条目
        Assert.IsFalse(vm.ToolboxItems.Any(t => t.Kind == PipelineNodeKind.GitPull));
        Assert.IsFalse(vm.ToolboxItems.Any(t => t.Kind == PipelineNodeKind.GitFetch));
    }

    [TestMethod]
    public void AddNode_GitKinds_AttachTheirOwnConfig()
    {
        var vm = CanvasWithAllMigratedTypes();

        Assert.IsNotNull(vm.AddNode(PipelineNodeKind.Git, 0, 0).Config as GitNodeConfig);
        Assert.IsNotNull(vm.AddNode(PipelineNodeKind.GitCommit, 0, 0).Config as GitCommitNodeConfig);
        Assert.IsNotNull(vm.AddNode(PipelineNodeKind.GitTag, 0, 0).Config as GitTagNodeConfig);
        Assert.IsNotNull(vm.AddNode(PipelineNodeKind.GitPush, 0, 0).Config as GitPushNodeConfig);
    }

    [TestMethod]
    public void AddNode_GitKind_EditingRepoRoot_RenamesNode()
    {
        var vm = CanvasWithAllMigratedTypes();
        var node = vm.AddNode(PipelineNodeKind.Git, 0, 0);

        var repoRoot = vm.SelectedParameterGroups
            .SelectMany(g => g.Parameters)
            .Single(p => p.Key == nameof(GitNodeConfig.RepoRoot));
        repoRoot.Value = @"C:\repo\MyRepo";

        Assert.AreEqual("MyRepo", node.DisplayName, "选定仓库后节点标题应跟随仓库目录名。");
    }

    [TestMethod]
    public void LoadLegacyTemplate_UpgradesGitPullToFetchOperation()
    {
        var vm = CanvasWithAllMigratedTypes();

        var legacy = new PipelineCanvasModel
        {
            Nodes =
            [
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.GitFetch,
                    DisplayName = "Git Fetch",
                    RepoRoot = @"C:\repo"
                }
            ]
        };

        vm.DeserializeFromJson(JsonSerializer.Serialize(legacy));

        var cfg = vm.Nodes[0].Config as GitNodeConfig;
        Assert.IsNotNull(cfg, "旧 GitFetch 节点应升级为 GitNodeConfig。");
        Assert.AreEqual("fetch", cfg!.Operation, "Operation 必须由原 Kind 推导，否则会静默变成 pull。");
    }

    // ── Version 系列迁移后的画布集成 ──────────────────────────────────────

    [TestMethod]
    public void Toolbox_WithFullCatalog_MatchesTheCatalog()
    {
        var vm = CanvasWithAllMigratedTypes();

        CollectionAssert.AreEquivalent(
            new[]
            {
                PipelineNodeKind.MSBuild, PipelineNodeKind.Script,
                PipelineNodeKind.Git, PipelineNodeKind.GitCommit,
                PipelineNodeKind.GitTag, PipelineNodeKind.GitPush,
                PipelineNodeKind.VersionSave, PipelineNodeKind.VersionRead,
                PipelineNodeKind.VersionBump
            },
            vm.ToolboxItems.Select(t => t.Kind).ToArray(),
            "9 个 Kind 全部由目录提供，不应再有内置回退条目参与。");
    }

    [TestMethod]
    public void AddNode_VersionKinds_AttachTheirOwnConfig()
    {
        var vm = CanvasWithAllMigratedTypes();

        Assert.IsNotNull(vm.AddNode(PipelineNodeKind.VersionSave, 0, 0).Config as VersionSaveNodeConfig);
        Assert.IsNotNull(vm.AddNode(PipelineNodeKind.VersionRead, 0, 0).Config as VersionReadNodeConfig);
        Assert.IsNotNull(vm.AddNode(PipelineNodeKind.VersionBump, 0, 0).Config as VersionBumpNodeConfig);
    }

    [TestMethod]
    public void AddNode_VersionSaveKind_EditingVersionFilePath_RenamesNode()
    {
        var vm = CanvasWithAllMigratedTypes();
        var node = vm.AddNode(PipelineNodeKind.VersionSave, 0, 0);

        var repoRoot = vm.SelectedParameterGroups
            .SelectMany(g => g.Parameters)
            .Single(p => p.Key == nameof(VersionSaveNodeConfig.RepoRoot));
        repoRoot.Value = @"C:\repo\MyRepo";

        Assert.AreEqual("MyRepo", node.DisplayName, "指定仓库后节点标题应跟随仓库目录名。");
    }

    [TestMethod]
    public void LoadLegacyTemplate_UpgradesVersionNodes()
    {
        var vm = CanvasWithAllMigratedTypes();

        var legacy = new PipelineCanvasModel
        {
            Nodes =
            [
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.VersionSave,
                    DisplayName = "Version Save",
                    RepoRoot = @"C:\repo",
                    VersionFilePath = @"C:\repo\version.h"
                },
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.VersionRead,
                    DisplayName = "Version Read",
                    VersionFilePath = @"C:\repo\version.h"
                },
                new PipelineNodeModel
                {
                    Kind = PipelineNodeKind.VersionBump,
                    DisplayName = "Version Bump"
                }
            ]
        };

        vm.DeserializeFromJson(JsonSerializer.Serialize(legacy));

        Assert.IsNotNull(vm.Nodes[0].Config as VersionSaveNodeConfig);
        Assert.IsNotNull(vm.Nodes[1].Config as VersionReadNodeConfig);
        Assert.IsNotNull(vm.Nodes[2].Config as VersionBumpNodeConfig);

        // 升级后参数面板应立即可用
        vm.SelectedNode = vm.Nodes[1];
        Assert.IsTrue(vm.HasDataDrivenParams);
        Assert.IsTrue(vm.SelectedParameterGroups.Count > 0);
    }
}
