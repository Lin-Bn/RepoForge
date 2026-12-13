using System.IO;
using System.Text.Json;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins;
using RepoForge.Plugins.Version;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 模板级能力：执行设置随模板保存/载入，以及主窗口「运行模板」的端到端执行。
/// </summary>
[TestClass]
public class PipelineTemplateRunTests
{
    private readonly List<string> _tempDirs = [];

    private string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
        _tempDirs.Clear();
    }

    private static NodeTypeCatalog Catalog() => new([new VersionSaveNodeType()]);

    // ── 模板级执行设置 ──────────────────────────────────────────────────────

    [TestMethod]
    public void RunSettings_RoundTripThroughTemplateJson()
    {
        var canvas = new PipelineCanvasViewModel();
        canvas.SetNodeTypes(Catalog());
        canvas.ExecutionMode = StageExecutionMode.ParallelBounded;
        canvas.MaxParallelism = 3;
        canvas.ContinueOnFailure = true;

        var json = canvas.SerializeToJson();

        var reloaded = new PipelineCanvasViewModel();
        reloaded.SetNodeTypes(Catalog());
        reloaded.DeserializeFromJson(json);

        Assert.AreEqual(StageExecutionMode.ParallelBounded, reloaded.ExecutionMode);
        Assert.AreEqual(3, reloaded.MaxParallelism);
        Assert.IsTrue(reloaded.ContinueOnFailure);
    }

    [TestMethod]
    public void RunSettings_MissingInOldTemplate_FallBackToSequential()
    {
        var canvas = new PipelineCanvasViewModel();
        canvas.SetNodeTypes(Catalog());

        // 旧模板没有这三个字段
        canvas.DeserializeFromJson("""{ "Nodes": [], "Edges": [] }""");

        Assert.AreEqual(StageExecutionMode.Sequential, canvas.ExecutionMode, "旧模板应保持历史行为（串行）。");
        Assert.AreEqual(4, canvas.MaxParallelism);
        Assert.IsFalse(canvas.ContinueOnFailure);
    }

    // ── 主窗口「运行模板」 ──────────────────────────────────────────────────

    private static string WriteVersionTemplate(string templatePath, string versionFile)
    {
        var canvas = new PipelineCanvasViewModel();
        canvas.SetNodeTypes(Catalog());
        var node = canvas.AddNode(PipelineNodeKind.VersionSave, 0, 0);
        var config = (VersionSaveNodeConfig)node.Config!;
        config.VersionFilePath = versionFile;
        config.Major = 1;
        config.Minor = 2;
        config.Patch = 3;

        File.WriteAllText(templatePath, canvas.SerializeToJson());
        return templatePath;
    }

    [TestMethod]
    public async Task RunTemplateFile_ExecutesVersionSaveNode()
    {
        var root = NewTempDir();
        var versionFile = Path.Combine(root, "version.h");
        File.WriteAllText(versionFile, "{{ '0.0.0' }}");
        var template = WriteVersionTemplate(Path.Combine(root, "save.pipeline.json"), versionFile);

        using var vm = new MainViewModel(new WorkspaceService(root, NewTempDir()));

        var ok = await vm.RunTemplateFileAsync(template);

        Assert.IsTrue(ok, string.Join(" | ", vm.OutputLines.Select(l => l.Text)));
        Assert.AreEqual("1.2.3", File.ReadAllText(versionFile).Trim(),
            "模板运行应把版本写入目标文件。");
    }

    [TestMethod]
    public async Task RunTemplateFile_CyclicTemplate_IsRejectedWithoutExecuting()
    {
        var root = NewTempDir();
        var versionFile = Path.Combine(root, "version.h");
        File.WriteAllText(versionFile, "{{ '0.0.0' }}");

        var canvas = new PipelineCanvasViewModel();
        canvas.SetNodeTypes(Catalog());
        var a = canvas.AddNode(PipelineNodeKind.VersionSave, 0, 0);
        var b = canvas.AddNode(PipelineNodeKind.VersionSave, 200, 0);

        // Connect 会拒绝成环，这里直接构造两条边的模型来模拟"损坏的模板"
        var model = canvas.ToModel();
        model.Edges.Add(new PipelineEdgeModel { SourceNodeId = a.Id, TargetNodeId = b.Id });
        model.Edges.Add(new PipelineEdgeModel { SourceNodeId = b.Id, TargetNodeId = a.Id });
        var template = Path.Combine(root, "cycle.pipeline.json");
        File.WriteAllText(template, JsonSerializer.Serialize(model));

        using var vm = new MainViewModel(new WorkspaceService(root, NewTempDir()));

        var ok = await vm.RunTemplateFileAsync(template);

        Assert.IsFalse(ok);
        Assert.IsTrue(vm.OutputLines.Any(l => l.Text.Contains("循环依赖")),
            "应明确拒绝成环模板，而不是按错误顺序执行。");
    }

    [TestMethod]
    public async Task RunTemplateFile_NodeWithoutConfig_IsSkippedWithWarning()
    {
        var root = NewTempDir();
        var template = Path.Combine(root, "empty.pipeline.json");
        File.WriteAllText(template, """
            {
              "Nodes": [
                {
                  "Id": "aaaa", "Kind": 8, "DisplayName": "Save", "X": 0, "Y": 0,
                  "Config": {
                    "$type": "VersionSave",
                    "NodeTypeId": "NotRegistered",
                    "VersionFilePath": "C:\\repo\\version.h"
                  }
                }
              ],
              "Edges": []
            }
            """);

        using var vm = new MainViewModel(new WorkspaceService(root, NewTempDir()));

        var ok = await vm.RunTemplateFileAsync(template);

        Assert.IsFalse(ok, "没有可执行节点时不应报成功。");
        Assert.IsTrue(vm.OutputLines.Any(l => l.Text.Contains("类型未注册")),
            "应明确提示节点类型未注册，而不是静默什么都不做。");
    }

    // ── 编辑器取消 ──────────────────────────────────────────────────────────

    private sealed class SlowNodeConfig : NodeConfig
    {
        public override ValidationResult Validate() => ValidationResult.Ok();
        public override NodeConfig Clone() => new SlowNodeConfig { NodeTypeId = NodeTypeId };
    }

    private sealed class SlowNodeType : INodeType
    {
        public const string Id = "Slow";
        public string NodeTypeId => Id;
        public string DisplayName => "Slow";
        public string Category => "Test";
        public string Color => "#888888";
        public PipelineNodeKind Kind => PipelineNodeKind.Script;
        public NodeConfig CreateDefaultConfig() => new SlowNodeConfig { NodeTypeId = Id };
        public IReadOnlyList<ParameterGroup> ParameterGroups => [];
        public ValidationResult Validate(NodeConfig config) => ValidationResult.Ok();
        public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context) => new SlowNode();
    }

    /// <summary>一直等待直到取消，用来验证「Stop 真的能打断运行」。</summary>
    private sealed class SlowNode : IPipelineNode
    {
        public string Name => "Slow";

        public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, context.CancellationToken);
                return NodeResult.Ok();
            }
            catch (OperationCanceledException)
            {
                return NodeResult.Cancelled();
            }
        }
    }

    private sealed class SlowPlugin : IPlugin
    {
        public string Id => "RepoForge.Tests.Slow";
        public string DisplayName => "Slow";
        public void Activate(IPluginRegistry registry) => registry.RegisterNodeType(new SlowNodeType());
    }

    [TestMethod]
    public async Task EditorStop_CancelsRunningPipelineAndReportsCancelled()
    {
        var loader = new PluginLoader();
        loader.Register(new SlowPlugin());
        var vm = new PipelineWindowViewModel(null, loader, addDemoNodes: false);
        vm.Canvas.AddNode(PipelineNodeKind.Script, 0, 0);

        var run = vm.ExecuteAsync();
        Assert.IsTrue(vm.IsExecuting, "运行应已开始。");

        vm.StopCommand.Execute(null);

        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.AreSame(run, finished, "取消后运行应在 10 秒内结束。");
        await run;

        Assert.IsFalse(vm.IsExecuting);
        StringAssert.Contains(vm.StatusText, "Cancelled", $"状态应显示已取消，实际：{vm.StatusText}");
    }

    // ── 部分运行（只跑选中节点及其下游） ────────────────────────────────────

    [TestMethod]
    public void TopologicalStagesFor_SelectedNode_KeepsItAndDownstreamOnly()
    {
        var canvas = new PipelineCanvasViewModel();
        canvas.SetNodeTypes(Catalog());
        var a = canvas.AddNode(PipelineNodeKind.VersionSave, 0, 0);
        var b = canvas.AddNode(PipelineNodeKind.VersionSave, 200, 0);
        var c = canvas.AddNode(PipelineNodeKind.VersionSave, 400, 0);
        Assert.IsNotNull(canvas.Connect(a.Id, b.Id), "A → B 连线应建立。");

        var stages = canvas.TopologicalStagesFor(a.Id, out var unordered);

        Assert.AreEqual(0, unordered.Count);
        CollectionAssert.AreEquivalent(
            new[] { a.Id, b.Id },
            stages.SelectMany(s => s).Select(n => n.Id).ToArray());
        Assert.IsFalse(stages.SelectMany(s => s).Any(n => n.Id == c.Id),
            "与选中节点无关的节点不应参与运行。");
    }

    [TestMethod]
    public async Task RunSelected_ExecutesOnlySelectedChain()
    {
        var root = NewTempDir();
        var selectedFile = Path.Combine(root, "selected.h");
        var untouchedFile = Path.Combine(root, "untouched.h");
        File.WriteAllText(selectedFile, "{{ '0.0.0' }}");
        File.WriteAllText(untouchedFile, "{{ '0.0.0' }}");

        var vm = new PipelineWindowViewModel(null, null, addDemoNodes: false);

        var selected = vm.Canvas.AddNode(PipelineNodeKind.VersionSave, 0, 0);
        var save = (VersionSaveNodeConfig)selected.Config!;
        save.VersionFilePath = selectedFile;
        save.Major = 4;
        save.Minor = 5;
        save.Patch = 6;

        var other = vm.Canvas.AddNode(PipelineNodeKind.VersionSave, 300, 0);
        var untouched = (VersionSaveNodeConfig)other.Config!;
        untouched.VersionFilePath = untouchedFile;

        vm.Canvas.SelectedNode = selected;
        await vm.ExecuteAsync(selectedOnly: true);

        Assert.AreEqual("4.5.6", File.ReadAllText(selectedFile).Trim(),
            "被选中的节点应执行并写入版本。");
        Assert.AreEqual("{{ '0.0.0' }}", File.ReadAllText(untouchedFile).Trim(),
            "未选中的无关节点不应被执行。");
    }

    [TestMethod]
    public async Task RunSelected_WithoutSelection_WarnsAndDoesNothing()
    {
        var vm = new PipelineWindowViewModel(null, null, addDemoNodes: false);
        vm.Canvas.AddNode(PipelineNodeKind.VersionSave, 0, 0);
        vm.Canvas.SelectedNode = null;

        await vm.ExecuteAsync(selectedOnly: true);

        Assert.IsTrue(vm.OutputLines.Any(l => l.Text.Contains("先在画布上选中")),
            "没有选中节点时应给出明确提示，而不是静默什么都不做。");
        Assert.IsFalse(vm.IsExecuting);
    }
}
