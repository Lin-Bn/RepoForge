using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Plugins;
using RepoForge.Pipeline;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 编辑器未保存保护：新建（显式 addDemoNodes=true 时含示例节点）不算脏；
/// 改画布/执行设置算脏；载入模板后回到干净状态。
/// 关闭确认是 UI 行为，这里只锁 ViewModel 的脏状态来源，避免无头测试弹 MessageBox。
/// <para>
/// 注意：示例节点是测试脚手架（addDemoNodes 默认 false，生产打开是空画布），
/// 因此需要示例节点的用例必须显式传 <c>addDemoNodes: true</c>。
/// </para>
/// </summary>
[TestClass]
public class PipelineEditorDirtyTests
{
    private static PipelineWindowViewModel NewEditor(bool addDemoNodes)
        => new(null, new PluginLoader(), addDemoNodes);

    [TestMethod]
    public void NewEditor_WithDemoNodes_IsClean()
    {
        var vm = NewEditor(addDemoNodes: true);

        Assert.AreEqual(3, vm.Canvas.Nodes.Count, "显式 addDemoNodes=true 时应有 3 个示例节点。");
        Assert.IsFalse(vm.IsDirty, "刚打开编辑器不应标记为未保存，否则每次关闭都会弹确认。");
    }

    [TestMethod]
    public void CanvasEdits_MarkDirty()
    {
        var vm = NewEditor(addDemoNodes: false);
        Assert.IsFalse(vm.IsDirty);

        vm.Canvas.AddNode(PipelineNodeKind.Script, 10, 10);
        Assert.IsTrue(vm.IsDirty, "新增节点应标记未保存。");

        vm.LoadFromJson("""{ "Nodes": [], "Edges": [] }""");
        Assert.IsFalse(vm.IsDirty, "载入模板后应回到干净状态。");

        vm.Canvas.ExecutionMode = StageExecutionMode.Parallel;
        Assert.IsTrue(vm.IsDirty, "修改执行设置也应标记未保存。");
    }

    [TestMethod]
    public void LoadFromJson_ResetsDirtyState()
    {
        var vm = NewEditor(addDemoNodes: false);
        vm.Canvas.AddNode(PipelineNodeKind.MSBuild, 5, 5);
        Assert.IsTrue(vm.IsDirty);

        vm.LoadFromJson("""{ "Nodes": [], "Edges": [] }""");

        Assert.IsFalse(vm.IsDirty);
        Assert.AreEqual(0, vm.Canvas.Nodes.Count);
    }
}
