using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Version;

namespace RepoForge.Tests;

/// <summary>
/// Version 系列节点类型（VersionSave / VersionRead / VersionBump）的契约与建节点路径。
/// 覆盖 D4-6（版本号改可空三件套：null = 沿用仓库当前值）与 D4-7（删除 TagPrefix）。
/// </summary>
[TestClass]
public class VersionNodeTypeTests
{
    private static NodeCreationContext EmptyContext() => new() { OnOutput = _ => { } };

    private static List<INodeType> AllTypes() =>
        [new VersionSaveNodeType(), new VersionReadNodeType(), new VersionBumpNodeType()];

    // ── 契约通用检查 ────────────────────────────────────────────────────────

    [TestMethod]
    public void AllTypes_HaveConsistentMetadata()
    {
        foreach (var type in AllTypes())
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(type.NodeTypeId));
            Assert.IsFalse(string.IsNullOrWhiteSpace(type.DisplayName));
            Assert.AreEqual("Version", type.Category, $"{type.NodeTypeId} 应归入 Version 分类。");
            Assert.IsTrue(type.Color.StartsWith('#'));
            Assert.IsTrue(type.ParameterGroups.Count > 0);
        }
    }

    [TestMethod]
    public void AllTypes_ParameterKeysMapToRealConfigProperties()
    {
        foreach (var type in AllTypes())
        {
            var config = type.CreateDefaultConfig();
            var propertyNames = config.GetType().GetProperties().Select(p => p.Name).ToHashSet();
            var keys = type.ParameterGroups.SelectMany(g => g.Parameters).Select(p => p.Key).ToList();

            foreach (var key in keys)
                Assert.IsTrue(propertyNames.Contains(key),
                    $"{type.NodeTypeId} 的参数 Key '{key}' 在 {config.GetType().Name} 上不存在。");

            CollectionAssert.AllItemsAreUnique(keys);
        }
    }

    /// <summary>与 ParameterItemViewModel 的类型支持保持一致（先剥掉 Nullable）。</summary>
    private static bool IsPanelEditableType(Type type)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        return target == typeof(string) || target == typeof(int)
            || target == typeof(double) || target == typeof(bool);
    }

    [TestMethod]
    public void AllTypes_DoNotExposeCollectionValuedProperties()
    {
        foreach (var type in AllTypes())
        {
            var config = type.CreateDefaultConfig();
            var unsupported = config.GetType().GetProperties()
                .Where(p => !IsPanelEditableType(p.PropertyType))
                .Select(p => p.Name).ToHashSet();

            var exposed = type.ParameterGroups.SelectMany(g => g.Parameters)
                .Where(p => unsupported.Contains(p.Key)).Select(p => p.Key).ToList();

            Assert.AreEqual(0, exposed.Count,
                $"{type.NodeTypeId} 暴露了无法由面板编辑的参数：{string.Join(", ", exposed)}");
        }
    }

    [TestMethod]
    public void VersionSave_NullableVersionField_RoundTripsThroughThePanel()
    {
        // int? 参数必须能被面板正常读写（否则编辑版本号会抛异常）
        var cfg = new VersionSaveNodeConfig { VersionFilePath = @"C:\repo\version.h" };
        var def = new VersionSaveNodeType().ParameterGroups
            .SelectMany(g => g.Parameters).Single(p => p.Key == nameof(VersionSaveNodeConfig.Patch));

        var item = new RepoForge.ViewModels.Pipeline.ParameterItemViewModel(def, cfg);
        item.Value = "42";

        Assert.AreEqual(42, cfg.Patch);
    }

    [TestMethod]
    public void AllTypes_WrongConfigType_FailsValidationAndThrows()
    {
        foreach (var type in AllTypes())
        {
            Assert.IsFalse(type.Validate(new MSBuildNodeConfig()).IsValid);
            Assert.ThrowsException<ArgumentException>(
                () => type.CreateNode(new MSBuildNodeConfig(), EmptyContext()));
        }
    }

    // ── VersionSave ─────────────────────────────────────────────────────────

    [TestMethod]
    public void VersionSave_DefaultConfig_HasUsableVersionTriple()
    {
        var cfg = (VersionSaveNodeConfig)new VersionSaveNodeType().CreateDefaultConfig();

        Assert.AreEqual("VersionSave", cfg.NodeTypeId);
        Assert.AreEqual(0, cfg.Major);
        Assert.AreEqual(0, cfg.Minor);
        Assert.AreEqual(1, cfg.Patch);
        Assert.AreEqual(string.Empty, cfg.VersionFilePath);
    }

    [TestMethod]
    public void VersionSave_TagPrefixIsGone()
    {
        // D4-7：TagPrefix 从未生效（RepoVersionInfo.TagName 硬编码 "V"），已删除
        Assert.IsNull(typeof(VersionSaveNodeConfig).GetProperty("TagPrefix"));
        Assert.IsFalse(new VersionSaveNodeType().ParameterGroups
            .SelectMany(g => g.Parameters).Any(p => p.Key == "TagPrefix"));
    }

    [TestMethod]
    public void VersionSave_VersionTripleIsNullable()
    {
        // D4-6：可空才区分得开「未指定」与「指定 0」
        var cfg = new VersionSaveNodeConfig { VersionFilePath = @"C:\repo\version.h" };

        Assert.IsNull(cfg.Major);
        Assert.IsNull(cfg.Minor);
        Assert.IsNull(cfg.Patch);
    }

    [TestMethod]
    public void VersionSave_Validate_RequiresVersionFilePath()
    {
        var type = new VersionSaveNodeType();
        var cfg = (VersionSaveNodeConfig)type.CreateDefaultConfig();

        Assert.IsFalse(type.Validate(cfg).IsValid);

        cfg.VersionFilePath = @"C:\repo\version.h";
        Assert.IsTrue(type.Validate(cfg).IsValid);
    }

    [TestMethod]
    public void VersionSave_GetNodeTitle_FollowsRepoFolderName()
    {
        var type = new VersionSaveNodeType();
        var cfg = (VersionSaveNodeConfig)type.CreateDefaultConfig();

        Assert.IsNull(type.GetNodeTitle(cfg), "未指定仓库时应保持类型名。");

        cfg.RepoRoot = @"C:\repo\MyRepo\";
        Assert.AreEqual("MyRepo", type.GetNodeTitle(cfg));
    }

    [TestMethod]
    public void VersionSave_MigrateLegacy_MapsRepoRootAndVersionFile()
    {
        var cfg = (VersionSaveNodeConfig)new VersionSaveNodeType().MigrateLegacy(new PipelineNodeModel
        {
            Kind = PipelineNodeKind.VersionSave,
            RepoRoot = @"C:\repo",
            VersionFilePath = @"C:\repo\version.h",
            VersionTagName = "v9.9.9"   // 旧面板显示过、但旧代码从未读取 → 不应迁移
        })!;

        Assert.AreEqual(@"C:\repo", cfg.RepoRoot);
        Assert.AreEqual(@"C:\repo\version.h", cfg.VersionFilePath);
        Assert.IsNull(cfg.Major, "扁平模型里没有版本号三件套。");
        Assert.IsNull(cfg.Patch);
    }

    [TestMethod]
    public void VersionSave_CreateNode_EditorPath_SynthesizesRepoFromConfig()
    {
        var type = new VersionSaveNodeType();
        var cfg = (VersionSaveNodeConfig)type.CreateDefaultConfig();
        cfg.RepoRoot = @"C:\repo\MyRepo";
        cfg.VersionFilePath = @"C:\repo\MyRepo\version.h";

        var node = type.CreateNode(cfg, EmptyContext());

        Assert.IsTrue(node is VersionNode);
        Assert.AreEqual("Version: MyRepo", node.Name, "应由配置合成出仓库信息。");
        CollectionAssert.AreEqual(
            new[] { "Save MyRepo" },
            ((IStepNamesProvider)node).StepNames.ToArray());
        Assert.AreEqual("Version", ((IOperationTypeProvider)node).OperationType);
    }

    [TestMethod]
    public void VersionSave_CreateNode_ContextPath_PrefersRuntimeRepo()
    {
        var runtime = new RepoVersionInfo
        {
            RepoRoot = @"C:\repo\Runtime",
            TemplatePath = @"C:\repo\Runtime\version.h",
            VersionFilePath = @"C:\repo\Runtime\version.h"
        };
        var context = new NodeCreationContext { OnOutput = _ => { }, Repos = [runtime] };

        var type = new VersionSaveNodeType();
        var cfg = (VersionSaveNodeConfig)type.CreateDefaultConfig();
        cfg.RepoRoot = @"C:\repo\Runtime";
        cfg.VersionFilePath = @"C:\ignored\other.h";

        var node = type.CreateNode(cfg, context);

        Assert.AreEqual("Version: Runtime", node.Name, "应复用运行时仓库对象而非另建一个。");
    }

    [TestMethod]
    public void VersionSave_CreateNode_VersionTripleOverridesResolvedRepo()
    {
        var runtime = new RepoVersionInfo { RepoRoot = @"C:\repo", Major = 5, Minor = 6, Patch = 7 };
        var context = new NodeCreationContext { OnOutput = _ => { }, Repos = [runtime] };

        var type = new VersionSaveNodeType();
        var cfg = new VersionSaveNodeConfig
        {
            NodeTypeId = "VersionSave",
            RepoRoot = @"C:\repo",
            VersionFilePath = @"C:\repo\version.h",
            Major = 1,
            Minor = 2,
            Patch = 3
        };

        var node = (VersionNode)type.CreateNode(cfg, context);

        var written = node.Repos.Single();
        Assert.AreEqual(1, written.Major, "节点写盘应使用配置里的版本号。");
        Assert.AreEqual(2, written.Minor);
        Assert.AreEqual(3, written.Patch);
        Assert.AreEqual(5, runtime.Major, "不得改写版本页正在使用的共享实例。");
        Assert.AreEqual(6, runtime.Minor);
        Assert.AreEqual(7, runtime.Patch);
    }

    [TestMethod]
    public void VersionSave_CreateNode_NullVersionFields_KeepRepoValues()
    {
        // 「未指定」与「指定 0」必须区分得开，否则程序化路径会被静默清零
        var runtime = new RepoVersionInfo { RepoRoot = @"C:\repo", Major = 7, Minor = 8, Patch = 9 };
        var context = new NodeCreationContext { OnOutput = _ => { }, Repos = [runtime] };

        var type = new VersionSaveNodeType();
        var cfg = new VersionSaveNodeConfig
        {
            NodeTypeId = "VersionSave",
            RepoRoot = @"C:\repo",
            VersionFilePath = @"C:\repo\version.h"
        };

        type.CreateNode(cfg, context);

        Assert.AreEqual(7, runtime.Major);
        Assert.AreEqual(8, runtime.Minor);
        Assert.AreEqual(9, runtime.Patch);
    }

    [TestMethod]
    public void VersionSave_CreateNode_ExplicitZero_DoesOverride()
    {
        var runtime = new RepoVersionInfo { RepoRoot = @"C:\repo", Major = 7, Minor = 8, Patch = 9 };
        var context = new NodeCreationContext { OnOutput = _ => { }, Repos = [runtime] };

        var type = new VersionSaveNodeType();
        var cfg = new VersionSaveNodeConfig
        {
            NodeTypeId = "VersionSave",
            RepoRoot = @"C:\repo",
            VersionFilePath = @"C:\repo\version.h",
            Major = 0,
            Minor = 0,
            Patch = 0
        };

        var node = (VersionNode)type.CreateNode(cfg, context);

        var written = node.Repos.Single();
        Assert.AreEqual(0, written.Major, "显式 0 必须生效 —— 这正是 int? 的意义。");
        Assert.AreEqual(0, written.Patch);
        Assert.AreEqual(7, runtime.Major, "不得改写版本页正在使用的共享实例。");
    }

    // ── VersionRead ─────────────────────────────────────────────────────────

    [TestMethod]
    public void VersionRead_Validate_RequiresFilePath()
    {
        var type = new VersionReadNodeType();
        var cfg = (VersionReadNodeConfig)type.CreateDefaultConfig();

        Assert.IsFalse(type.Validate(cfg).IsValid);
        cfg.FilePath = @"C:\repo\version.h";
        Assert.IsTrue(type.Validate(cfg).IsValid);
    }

    [TestMethod]
    public void VersionRead_MigrateLegacy_UsesVersionFilePath()
    {
        var cfg = (VersionReadNodeConfig)new VersionReadNodeType().MigrateLegacy(new PipelineNodeModel
        {
            Kind = PipelineNodeKind.VersionRead,
            VersionFilePath = @"C:\repo\version.h"
        })!;

        Assert.AreEqual(@"C:\repo\version.h", cfg.FilePath);
        Assert.AreEqual("CurrentVersion", cfg.OutputKey);
    }

    [TestMethod]
    public void VersionRead_OutputKeyIsEditableNotHardcoded()
    {
        // 旧面板把 Output Key 做成只读文本；现在可编辑（Version Bump 的 InputKey 要与它对应）
        var def = new VersionReadNodeType().ParameterGroups
            .SelectMany(g => g.Parameters).Single(p => p.Key == nameof(VersionReadNodeConfig.OutputKey));

        Assert.AreEqual(PropertyValueType.TextBox, def.ValueType);
    }

    [TestMethod]
    public void VersionRead_CreateNode_KeepsFilePathAndOutputKey()
    {
        var type = new VersionReadNodeType();
        var cfg = (VersionReadNodeConfig)type.CreateDefaultConfig();
        cfg.FilePath = @"C:\repo\version.h";
        cfg.OutputKey = "MyKey";

        var node = type.CreateNode(cfg, EmptyContext());

        Assert.AreEqual("version.h", node.Name);
        Assert.AreEqual("VersionRead", ((IOperationTypeProvider)node).OperationType);
        CollectionAssert.AreEqual(new[] { "read" }, ((IStepNamesProvider)node).StepNames.ToArray());
    }

    [TestMethod]
    public void VersionRead_GetNodeTitle_FollowsFileName()
    {
        var type = new VersionReadNodeType();
        var cfg = (VersionReadNodeConfig)type.CreateDefaultConfig();

        Assert.IsNull(type.GetNodeTitle(cfg));
        cfg.FilePath = @"C:\repo\version.h";
        Assert.AreEqual("version.h", type.GetNodeTitle(cfg));
    }

    // ── VersionBump ─────────────────────────────────────────────────────────

    [TestMethod]
    public void VersionBump_MigrateLegacy_UsesDefaults()
    {
        // 旧面板对 VersionBump 是三行只读文本，没有任何可配置项
        var cfg = (VersionBumpNodeConfig)new VersionBumpNodeType().MigrateLegacy(new PipelineNodeModel
        {
            Kind = PipelineNodeKind.VersionBump
        })!;

        Assert.AreEqual("CurrentVersion", cfg.InputKey);
        Assert.AreEqual("patch", cfg.Strategy);
        Assert.AreEqual("BumpedVersion", cfg.OutputKey);
    }

    [TestMethod]
    public void VersionBump_StrategyIsConstrainedToKnownValues()
    {
        var def = new VersionBumpNodeType().ParameterGroups
            .SelectMany(g => g.Parameters).Single(p => p.Key == nameof(VersionBumpNodeConfig.Strategy));

        Assert.AreEqual(PropertyValueType.ComboBox, def.ValueType);
        CollectionAssert.AreEquivalent(
            new[] { "major", "minor", "patch" },
            def.Options!.Select(o => o.Value).ToArray());
    }

    [TestMethod]
    public void VersionBump_CreateNode_KeepsKeys()
    {
        var type = new VersionBumpNodeType();
        var cfg = (VersionBumpNodeConfig)type.CreateDefaultConfig();
        cfg.InputKey = "A";
        cfg.Strategy = "minor";
        cfg.OutputKey = "B";

        var node = type.CreateNode(cfg, EmptyContext());

        Assert.AreEqual("Bump:minor", node.Name);
        Assert.AreEqual("VersionBump", ((IOperationTypeProvider)node).OperationType);
        CollectionAssert.AreEqual(new[] { "bump" }, ((IStepNamesProvider)node).StepNames.ToArray());
    }

    [TestMethod]
    public void VersionBump_GetNodeTitle_UsesDefaultHook()
    {
        // VersionBump 不重写标题钩子 → 使用接口默认实现（返回 null = 保持类型名）
        INodeType type = new VersionBumpNodeType();

        Assert.IsNull(type.GetNodeTitle(new VersionBumpNodeConfig()));
    }
}
