using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// MSBuild 参数**接线**：面板/配置上的 Target、Verbosity、常用开关、额外参数、输出目录、超时
/// 必须真正进入命令行；且对当前 Target 无效的参数应被隐藏。
/// </summary>
[TestClass]
public class MSBuildParameterWiringTests
{
    private static MSBuildNodeType Type() => new(new BuildService());

    private static NodeCreationContext Context() => new() { OnOutput = _ => { } };

    private static ParameterDef Def(MSBuildNodeType type, string key)
        => type.ParameterGroups.SelectMany(g => g.Parameters).Single(p => p.Key == key);

    // ── 命令行拼装 ──────────────────────────────────────────────────────────

    [TestMethod]
    public void ToArguments_IncludesTargetConfigurationPlatformVerbosity()
    {
        var args = new MSBuildRequest
        {
            FilePath = @"C:\repo\App.csproj",
            Configuration = "Release",
            Platform = "x64",
            Target = "Rebuild",
            Verbosity = "detailed"
        }.ToArguments();

        StringAssert.Contains(args, "\"C:\\repo\\App.csproj\"");
        StringAssert.Contains(args, "/t:Rebuild");
        StringAssert.Contains(args, "/p:Configuration=\"Release\"");
        StringAssert.Contains(args, "/p:Platform=\"x64\"");
        StringAssert.Contains(args, "/verbosity:detailed");
        Assert.IsFalse(args.Contains("/p:OutputPath"), "未设置输出目录时不应出现 /p:OutputPath。");
    }

    [TestMethod]
    public void ToArguments_IncludesSwitchesExtraArgumentsAndOutputDirectory()
    {
        var args = new MSBuildRequest
        {
            FilePath = @"C:\repo\App.csproj",
            Switches = ["/m", "/bl"],
            ExtraArguments = "/p:WarningLevel=4",
            OutputDirectory = @"C:\out\bin"
        }.ToArguments();

        StringAssert.Contains(args, "/m");
        StringAssert.Contains(args, "/bl");
        StringAssert.Contains(args, "/p:WarningLevel=4");
        StringAssert.Contains(args, "/p:OutputPath=\"C:\\out\\bin\"");
    }

    [TestMethod]
    public void ToArguments_FallsBackForBlankValues()
    {
        var args = new MSBuildRequest
        {
            FilePath = @"C:\repo\App.csproj",
            Target = "  ",
            Verbosity = "",
            Switches = ["", "   "],
            ExtraArguments = "   "
        }.ToArguments();

        StringAssert.Contains(args, "/t:Build");
        StringAssert.Contains(args, "/verbosity:minimal");
        Assert.IsFalse(args.Contains("  /"), "空白项不应产生多余参数。");
    }

    // ── 配置 → 节点参数透传 ────────────────────────────────────────────────

    [TestMethod]
    public void CreateNode_PropagatesAllConfiguredParameters()
    {
        var type = Type();
        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
        cfg.ProjectPath = @"C:\repo\App.csproj";
        cfg.Configuration = "Release";
        cfg.Platform = "x64";
        cfg.Target = "Clean";
        cfg.Verbosity = "normal";
        cfg.Switches = ["/m", "/bl"];
        cfg.ExtraArguments = "/p:WarningLevel=4";
        cfg.OutputDirectory = @"C:\out";
        cfg.TimeoutSeconds = 42;

        var node = type.CreateNode(cfg, Context());

        var request = ((MSBuildNode)node).Request;
        Assert.AreEqual(@"C:\repo\App.csproj", request.FilePath);
        Assert.AreEqual("Release", request.Configuration);
        Assert.AreEqual("x64", request.Platform);
        Assert.AreEqual("Clean", request.Target);
        Assert.AreEqual("normal", request.Verbosity);
        CollectionAssert.AreEqual(new[] { "/m", "/bl" }, request.Switches.ToArray());
        Assert.AreEqual("/p:WarningLevel=4", request.ExtraArguments);
        Assert.AreEqual(@"C:\out", request.OutputDirectory);
        Assert.AreEqual(42, request.TimeoutSeconds);
    }

    [TestMethod]
    public void CreateNode_StepNameFollowsTarget()
    {
        var type = Type();
        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
        cfg.ProjectPath = @"C:\repo\App.csproj";

        cfg.Target = "Build";
        Assert.AreEqual("Compile",
            ((IStepNamesProvider)type.CreateNode(cfg, Context())).StepNames.Single());

        cfg.Target = "Clean";
        Assert.AreEqual("Clean",
            ((IStepNamesProvider)type.CreateNode(cfg, Context())).StepNames.Single());
    }

    // ── 按 Target 隐藏无效参数 ──────────────────────────────────────────────

    [TestMethod]
    public void IsParameterVisible_ForRestore_HidesBuildOnlyParameters()
    {
        var type = Type();
        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();

        cfg.Target = "Restore";

        Assert.IsTrue(type.IsParameterVisible(cfg, Def(type, nameof(MSBuildNodeConfig.ProjectPath))));
        Assert.IsTrue(type.IsParameterVisible(cfg, Def(type, nameof(MSBuildNodeConfig.Target))));
        Assert.IsTrue(type.IsParameterVisible(cfg, Def(type, nameof(MSBuildNodeConfig.TimeoutSeconds))));
        Assert.IsFalse(type.IsParameterVisible(cfg, Def(type, nameof(MSBuildNodeConfig.Configuration))));
        Assert.IsFalse(type.IsParameterVisible(cfg, Def(type, nameof(MSBuildNodeConfig.Platform))));
        Assert.IsFalse(type.IsParameterVisible(cfg, Def(type, nameof(MSBuildNodeConfig.Switches))));

        cfg.Target = "Build";

        Assert.IsTrue(type.IsParameterVisible(cfg, Def(type, nameof(MSBuildNodeConfig.Configuration))),
            "Build 目标应显示全部参数。");
    }

    [TestMethod]
    public void Canvas_SwitchingTarget_HidesParametersAcrossGroups()
    {
        // Target 在 "Build Options" 组，却决定 "Project" 组参数的可见性 → 需要面板级联动
        var canvas = new PipelineCanvasViewModel();
        canvas.SetNodeTypes(new NodeTypeCatalog(new INodeType[] { Type() }));
        var node = canvas.AddNode(PipelineNodeKind.MSBuild, 0, 0);

        var items = canvas.SelectedParameterGroups.SelectMany(g => g.Parameters).ToList();
        var configuration = items.Single(p => p.Key == nameof(MSBuildNodeConfig.Configuration));
        var switches = items.Single(p => p.Key == nameof(MSBuildNodeConfig.Switches));

        Assert.IsTrue(configuration.IsVisible);
        Assert.IsTrue(switches.IsVisible);

        items.Single(p => p.Key == nameof(MSBuildNodeConfig.Target)).Value = "Restore";

        Assert.IsFalse(configuration.IsVisible, "跨组可见性联动应生效（Configuration）。");
        Assert.IsFalse(switches.IsVisible, "跨组可见性联动应生效（Common Switches）。");
        Assert.IsNotNull(node.Config);
    }

    // ── 面板：多选开关写回配置 ──────────────────────────────────────────────

    [TestMethod]
    public void Panel_CheckingSwitch_WritesIntoConfig()
    {
        var type = Type();
        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
        var group = new ParameterGroupViewModel(type.ParameterGroups[1], cfg,
            def => type.GetOptions(cfg, def),
            def => type.IsParameterVisible(cfg, def));

        var switches = group.Parameters.Single(p => p.Key == nameof(MSBuildNodeConfig.Switches));

        Assert.IsTrue(switches.IsCheckList);
        Assert.IsTrue(switches.CheckItems.Count > 0);
        Assert.IsFalse(switches.CheckItems.Any(i => i.IsChecked), "默认不应勾选任何开关。");

        var parallel = switches.CheckItems.Single(i => i.Value == "/m");
        parallel.IsChecked = true;
        CollectionAssert.Contains(cfg.Switches, "/m");

        parallel.IsChecked = false;
        Assert.AreEqual(0, cfg.Switches.Count);
    }

    // ── 克隆语义 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void Clone_DeepCopiesSwitches()
    {
        var cfg = new MSBuildNodeConfig { NodeTypeId = "MSBuild", Switches = ["/m", "/bl"] };

        var clone = (MSBuildNodeConfig)cfg.Clone();

        CollectionAssert.AreEqual(new[] { "/m", "/bl" }, clone.Switches.ToArray());
        clone.Switches.Add("/restore");
        Assert.AreEqual(2, cfg.Switches.Count, "克隆应深拷贝开关列表。");
    }
}
