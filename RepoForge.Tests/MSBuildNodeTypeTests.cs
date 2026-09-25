using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// MSBuild 节点类型（<see cref="MSBuildNodeType"/>）的元数据、配置、参数面板与建节点行为。
/// 这是 L3「节点类型声明一次」机制的端到端契约测试。
/// </summary>
[TestClass]
public class MSBuildNodeTypeTests
{
    private static MSBuildNodeType Type() => new(new BuildService());

    private static NodeCreationContext EmptyContext()
        => new() { OnOutput = _ => { } };

    // ── 元数据 ──────────────────────────────────────────────────────────────

    [TestMethod]
    public void Metadata_IsConsistent()
    {
        var type = Type();

        Assert.AreEqual("MSBuild", type.NodeTypeId);
        Assert.AreEqual("MSBuild", type.DisplayName);
        Assert.AreEqual("Build", type.Category);
        Assert.AreEqual(PipelineNodeKind.MSBuild, type.Kind);
        Assert.IsFalse(string.IsNullOrWhiteSpace(type.Color));
    }

    // ── 默认配置 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void CreateDefaultConfig_IsUsableMsBuildConfig()
    {
        var cfg = Type().CreateDefaultConfig() as MSBuildNodeConfig;

        Assert.IsNotNull(cfg);
        Assert.AreEqual("MSBuild", cfg!.NodeTypeId);
        Assert.AreEqual("Debug", cfg.Configuration);
        Assert.AreEqual("Any CPU", cfg.Platform);
        Assert.AreEqual("Build", cfg.Target);
        Assert.AreEqual("minimal", cfg.Verbosity);
        Assert.AreEqual(300, cfg.TimeoutSeconds);
        Assert.AreEqual(string.Empty, cfg.ProjectPath);
        Assert.IsNull(cfg.Project, "默认配置不应携带运行时对象。");
    }

    // ── 参数面板（数据驱动的前提） ──────────────────────────────────────────

    [TestMethod]
    public void ParameterGroups_EveryKeyMapsToARealConfigProperty()
    {
        // 属性面板通过“Key == 配置属性名”反射读写，此测试防止拼写错误导致面板静默失效
        var type = Type();
        var propertyNames = typeof(MSBuildNodeConfig)
            .GetProperties()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);

        var defs = type.ParameterGroups.SelectMany(g => g.Parameters).ToList();
        Assert.IsTrue(defs.Count > 0, "MSBuild 节点应至少声明一个参数。");

        foreach (var def in defs)
            Assert.IsTrue(propertyNames.Contains(def.Key),
                $"MSBuildNodeConfig 上找不到参数 Key 对应的属性：'{def.Key}'");
    }

    [TestMethod]
    public void ParameterGroups_KeysAreUniqueAndGroupsWellFormed()
    {
        var groups = Type().ParameterGroups;

        Assert.IsTrue(groups.Count > 0);
        CollectionAssert.AllItemsAreUnique(
            groups.SelectMany(g => g.Parameters).Select(p => p.Key).ToList());
        Assert.IsTrue(groups.All(g => !string.IsNullOrWhiteSpace(g.GroupName)));
        Assert.IsTrue(groups.All(g => g.Parameters.Count > 0));
    }

    // ── 校验 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void Validate_EmptyProjectPath_Fails()
    {
        var type = Type();

        var result = type.Validate(type.CreateDefaultConfig());

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("Project path")));
    }

    [TestMethod]
    public void Validate_WithProjectPath_Passes()
    {
        var type = Type();
        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
        cfg.ProjectPath = @"C:\repo\App.csproj";

        Assert.IsTrue(type.Validate(cfg).IsValid);
    }

    [TestMethod]
    public void Validate_TimeoutOutOfRange_Fails()
    {
        var type = Type();
        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
        cfg.ProjectPath = @"C:\repo\App.csproj";
        cfg.TimeoutSeconds = 5;   // 下限为 10

        var result = type.Validate(cfg);

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("Timeout")));
    }

    [TestMethod]
    public void Validate_WrongConfigType_Fails()
    {
        var result = Type().Validate(new ScriptNodeConfig());

        Assert.IsFalse(result.IsValid);
    }

    // ── 建节点（P1-b：配置内可带运行时活对象） ─────────────────────────────

    [TestMethod]
    public void CreateNode_UsesRuntimeProjectCarriedByConfig()
    {
        var type = Type();
        var live = new ProjectItem { Name = "Live", FilePath = @"C:\repo\Live.csproj", DoRebuild = true };

        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
        cfg.ProjectPath = live.FilePath;
        cfg.Project = live;
        cfg.Target = "Rebuild";   // 目标现以配置为权威来源

        var node = type.CreateNode(cfg, EmptyContext());

        Assert.AreEqual("Live", node.Name);
        Assert.AreEqual("MSBuild", ((IOperationTypeProvider)node).OperationType);
        CollectionAssert.AreEqual(
            new[] { "Rebuild" },
            ((IStepNamesProvider)node).StepNames.ToArray());
    }

    [TestMethod]
    public void CreateNode_ResolvesProjectFromContextWhenConfigHasNoRuntimeRef()
    {
        var type = Type();
        var ctxProject = new ProjectItem { Name = "FromCtx", FilePath = @"C:\repo\FromCtx.csproj" };
        var context = new NodeCreationContext
        {
            OnOutput = _ => { },
            Projects = new[] { ctxProject }
        };

        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
        cfg.ProjectPath = @"C:\repo\fromctx.csproj";   // 大小写不同，应仍能解析

        var node = type.CreateNode(cfg, context);

        Assert.AreEqual("FromCtx", node.Name);
    }

    [TestMethod]
    public void CreateNode_WithoutRuntimeObjectOrContextMatch_BuildsProjectFromPath()
    {
        var type = Type();
        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
        cfg.ProjectPath = @"C:\repo\Standalone.csproj";
        cfg.Target = "Rebuild";

        var node = type.CreateNode(cfg, EmptyContext());

        Assert.AreEqual("Standalone", node.Name);
        CollectionAssert.AreEqual(
            new[] { "Rebuild" },
            ((IStepNamesProvider)node).StepNames.ToArray());
    }

    [TestMethod]
    public void CreateNode_WrongConfigType_Throws()
    {
        Assert.ThrowsException<ArgumentException>(
            () => Type().CreateNode(new ScriptNodeConfig(), EmptyContext()));
    }

    // ── 画布节点标题（跟随所选工程） ─────────────────────────────────────────

    [TestMethod]
    public void GetNodeTitle_WithProjectFile_ReturnsFileNameWithoutExtension()
    {
        var cfg = Type().CreateDefaultConfig();
        ((MSBuildNodeConfig)cfg).ProjectPath = @"C:\repo\My.App\My.App.csproj";

        Assert.AreEqual("My.App", Type().GetNodeTitle(cfg));
    }

    [TestMethod]
    public void GetNodeTitle_WithSolutionFile_ReturnsSolutionName()
    {
        var cfg = Type().CreateDefaultConfig();
        ((MSBuildNodeConfig)cfg).ProjectPath = @"C:\repo\RepoForge.slnx";

        Assert.AreEqual("RepoForge", Type().GetNodeTitle(cfg));
    }

    [TestMethod]
    public void GetNodeTitle_WithoutProjectPath_ReturnsNull()
    {
        var type = Type();

        Assert.IsNull(type.GetNodeTitle(type.CreateDefaultConfig()),
            "未选工程时不应推导标题（宿主保持原标题不变）。");

        var blank = (MSBuildNodeConfig)type.CreateDefaultConfig();
        blank.ProjectPath = "   ";
        Assert.IsNull(type.GetNodeTitle(blank), "空白路径视为未选择。");
    }

    [TestMethod]
    public void GetNodeTitle_WrongConfigType_ReturnsNull()
    {
        Assert.IsNull(Type().GetNodeTitle(new ScriptNodeConfig()));
    }
}
