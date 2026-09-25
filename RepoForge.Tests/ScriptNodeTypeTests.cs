using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Script;

namespace RepoForge.Tests;

/// <summary>
/// Script 节点类型（<see cref="ScriptNodeType"/>）的元数据、配置、参数面板，
/// 以及「编辑器路径（合成脚本项）」与「程序化路径（按项目路径解析）」两条建节点分支。
/// </summary>
[TestClass]
public class ScriptNodeTypeTests
{
    private static ScriptNodeType Type() => new();

    private static NodeCreationContext EmptyContext() => new() { OnOutput = _ => { } };

    // ── 元数据 ──────────────────────────────────────────────────────────────

    [TestMethod]
    public void Metadata_IsConsistent()
    {
        var type = Type();

        Assert.AreEqual("Script", type.NodeTypeId);
        Assert.AreEqual("Script", type.DisplayName);
        Assert.AreEqual(PipelineNodeKind.Script, type.Kind);
        Assert.IsFalse(string.IsNullOrWhiteSpace(type.Category));
        Assert.IsFalse(string.IsNullOrWhiteSpace(type.Color));
    }

    [TestMethod]
    public void CreateDefaultConfig_IsUsableScriptConfig()
    {
        var cfg = Type().CreateDefaultConfig() as ScriptNodeConfig;

        Assert.IsNotNull(cfg);
        Assert.AreEqual("Script", cfg!.NodeTypeId);
        Assert.AreEqual(string.Empty, cfg.ScriptPath);
        Assert.IsNull(cfg.Arguments);
        Assert.AreEqual(0, cfg.ProjectPaths.Count, "默认配置不应携带程序化项目路径。");
    }

    // ── 参数面板 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void ParameterGroups_EveryKeyMapsToARealConfigProperty()
    {
        // 面板通过「Key == 配置属性名」反射读写，此测试防止拼写错误导致面板静默失效
        var propertyNames = typeof(ScriptNodeConfig)
            .GetProperties().Select(p => p.Name).ToHashSet();

        var keys = Type().ParameterGroups
            .SelectMany(g => g.Parameters).Select(p => p.Key).ToList();

        Assert.IsTrue(keys.Count > 0, "Script 节点类型应声明参数。");
        foreach (var key in keys)
            Assert.IsTrue(propertyNames.Contains(key),
                $"参数 Key '{key}' 在 ScriptNodeConfig 上不存在 —— 面板会静默失效。");

        CollectionAssert.AllItemsAreUnique(keys);
    }

    [TestMethod]
    public void ParameterGroups_DoNotExposeCollectionValuedProperties()
    {
        // 面板只能编辑 string/int/double/bool；暴露集合会导致写回异常
        var unsupported = typeof(ScriptNodeConfig).GetProperties()
            .Where(p => p.PropertyType != typeof(string) && p.PropertyType != typeof(int)
                        && p.PropertyType != typeof(double) && p.PropertyType != typeof(bool))
            .Select(p => p.Name).ToHashSet();

        var exposed = Type().ParameterGroups.SelectMany(g => g.Parameters)
            .Where(p => unsupported.Contains(p.Key))
            .Select(p => p.Key).ToList();

        Assert.AreEqual(0, exposed.Count,
            $"这些参数的类型无法由参数面板编辑：{string.Join(", ", exposed)}");
    }

    // ── 校验 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void Validate_WithoutScriptPath_Fails()
    {
        var result = Type().Validate(Type().CreateDefaultConfig());

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("Script path")));
    }

    [TestMethod]
    public void Validate_WithScriptPath_Passes()
    {
        var cfg = (ScriptNodeConfig)Type().CreateDefaultConfig();
        cfg.ScriptPath = @"C:\repo\tools\build.ps1";

        Assert.IsTrue(Type().Validate(cfg).IsValid);
    }

    [TestMethod]
    public void Validate_WithProjectPathsOnly_Passes()
    {
        var cfg = (ScriptNodeConfig)Type().CreateDefaultConfig();
        cfg.ProjectPaths.Add(@"C:\repo\App.csproj");

        Assert.IsTrue(Type().Validate(cfg).IsValid,
            "程序化路径下脚本来自项目自身，无需 ScriptPath。");
    }

    [TestMethod]
    public void Validate_WrongConfigType_Fails()
    {
        Assert.IsFalse(Type().Validate(new MSBuildNodeConfig()).IsValid);
    }

    // ── 画布标题 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void GetNodeTitle_FollowsScriptFileName()
    {
        var cfg = (ScriptNodeConfig)Type().CreateDefaultConfig();
        cfg.ScriptPath = @"C:\repo\tools\build-all.ps1";

        Assert.AreEqual("build-all", Type().GetNodeTitle(cfg));
    }

    [TestMethod]
    public void GetNodeTitle_WithoutScriptPath_ReturnsNull()
    {
        Assert.IsNull(Type().GetNodeTitle(Type().CreateDefaultConfig()),
            "未选脚本时不应推导标题（宿主保持原标题不变）。");
    }

    [TestMethod]
    public void GetNodeTitle_WrongConfigType_ReturnsNull()
    {
        Assert.IsNull(Type().GetNodeTitle(new MSBuildNodeConfig()));
    }

    // ── 建节点：编辑器路径（合成一个项目 + 一个脚本项） ─────────────────────

    [TestMethod]
    public void CreateNode_EditorPath_ProducesParametrizedScriptNode()
    {
        var cfg = (ScriptNodeConfig)Type().CreateDefaultConfig();
        cfg.ScriptPath = @"C:\repo\tools\build.ps1";

        var node = Type().CreateNode(cfg, EmptyContext());

        Assert.IsTrue(node is ScriptNode, "编辑器路径应产出 ScriptNode。");
        Assert.AreEqual("Scripts", node.Name);
        Assert.AreEqual("Script", ((IOperationTypeProvider)node).OperationType);
        CollectionAssert.AreEqual(
            new[] { "Script: build" },
            ((IStepNamesProvider)node).StepNames.ToArray());
    }

    [TestMethod]
    public void Synthesize_MapsArgumentsOntoTheCurrentConfigurationKey()
    {
        // ScriptService 按 ProjectItem.SelectedConfiguration 作为键去 ScriptEntry.Arguments 取参数
        var cfg = new ScriptNodeConfig
        {
            ScriptPath = @"C:\repo\tools\build.ps1",
            Arguments = "--fast --verbose"
        };

        var (project, scripts) = ScriptNodeType.Synthesize(cfg).Single();

        Assert.AreEqual("build", project.Name);
        Assert.AreEqual(1, scripts.Count);

        var script = scripts[0];
        Assert.AreEqual(@"C:\repo\tools\build.ps1", script.ScriptPath);
        Assert.IsTrue(script.RunAfterBuild, "编辑器合成的脚本应参加执行。");
        Assert.AreEqual("--fast --verbose", script.Arguments[project.SelectedConfiguration]);
    }

    [TestMethod]
    public void Synthesize_WithoutArguments_LeavesArgumentMapEmpty()
    {
        var cfg = new ScriptNodeConfig { ScriptPath = @"C:\repo\tools\build.ps1" };

        var (_, scripts) = ScriptNodeType.Synthesize(cfg).Single();

        Assert.AreEqual(0, scripts[0].Arguments.Count);
    }

    [TestMethod]
    public void Synthesize_BlankScriptPath_FallsBackToGenericName()
    {
        var cfg = new ScriptNodeConfig { ScriptPath = "   " };

        var (project, _) = ScriptNodeType.Synthesize(cfg).Single();

        Assert.AreEqual("Script", project.Name);
    }

    // ── 建节点：程序化路径（按项目路径解析运行时项目） ──────────────────────

    private static (ProjectItem Project, NodeCreationContext Context) ProjectWithScripts()
    {
        var project = new ProjectItem { Name = "App", FilePath = @"C:\repo\App\App.csproj" };
        project.Scripts.Add(new ScriptEntry
        {
            Name = "after-build", ScriptPath = @"C:\repo\tools\after.bat", RunAfterBuild = true
        });
        project.Scripts.Add(new ScriptEntry
        {
            Name = "manual-only", ScriptPath = @"C:\repo\tools\manual.bat", RunAfterBuild = false
        });
        project.Scripts.Add(new ScriptEntry
        {
            Name = "no-path", ScriptPath = "  ", RunAfterBuild = true
        });

        var context = new NodeCreationContext
        {
            OnOutput = _ => { },
            Projects = [project]
        };
        return (project, context);
    }

    [TestMethod]
    public void ResolveFromContext_KeepsOnlyRunnableScripts()
    {
        var (project, context) = ProjectWithScripts();
        var cfg = new ScriptNodeConfig { ProjectPaths = [project.FilePath] };

        var (resolved, scripts) = ScriptNodeType.ResolveFromContext(cfg, context).Single();

        Assert.AreSame(project, resolved);
        Assert.AreEqual(1, scripts.Count, "应只保留 RunAfterBuild 且路径非空的脚本。");
        Assert.AreEqual("after-build", scripts[0].Name);
    }

    [TestMethod]
    public void ResolveFromContext_UnknownPath_IsSkipped()
    {
        var (_, context) = ProjectWithScripts();
        var cfg = new ScriptNodeConfig { ProjectPaths = [@"C:\repo\Nope\Nope.csproj"] };

        Assert.AreEqual(0, ScriptNodeType.ResolveFromContext(cfg, context).Count);
    }

    [TestMethod]
    public void CreateNode_ContextPath_TakesScriptsFromProjectNotFromConfig()
    {
        var (project, context) = ProjectWithScripts();
        var cfg = (ScriptNodeConfig)Type().CreateDefaultConfig();
        cfg.ScriptPath = @"C:\ignored\should-not-be-used.ps1";
        cfg.ProjectPaths.Add(project.FilePath);

        var node = Type().CreateNode(cfg, context);

        CollectionAssert.AreEqual(
            new[] { "Script: after-build" },
            ((IStepNamesProvider)node).StepNames.ToArray(),
            "有 ProjectPaths 时应使用项目自身的脚本，忽略 ScriptPath。");
    }

    [TestMethod]
    public void CreateNode_WrongConfigType_Throws()
    {
        Assert.ThrowsException<ArgumentException>(
            () => Type().CreateNode(new MSBuildNodeConfig(), EmptyContext()));
    }
}
