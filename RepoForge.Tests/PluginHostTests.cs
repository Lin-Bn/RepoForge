using System.IO;
using RepoForge.Plugins;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// D3：主窗口与画布编辑器共用应用级插件宿主，避免外部 DLL 被加载两次、内置插件注册两处。
/// </summary>
[TestClass]
public class PluginHostTests
{
    private static readonly string[] BuiltInTypeIds =
    [
        "MSBuild", "Git", "GitCommit", "GitTag", "GitPush",
        "Script", "VersionSave", "VersionRead", "VersionBump"
    ];

    [TestMethod]
    public void SharedHost_IsSingleton_AndExposesAllBuiltInTypes()
    {
        Assert.AreSame(PluginHost.Shared, PluginHost.Shared, "宿主必须是进程内单例。");

        foreach (var id in BuiltInTypeIds)
            Assert.IsNotNull(PluginHost.Shared.NodeTypes.Get(id), $"内置类型 {id} 应已注册。");

        Assert.AreEqual(
            PluginHost.Shared.Loader.NodeTypes.Count,
            PluginHost.Shared.NodeTypes.All.Count,
            "类型目录应来自同一个加载器的注册快照。");
    }

    [TestMethod]
    public void MainAndEditor_UseTheSameSharedCatalog()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        try
        {
            using var main = new MainViewModel(new WorkspaceService(root, legacy));
            var editor = new PipelineWindowViewModel(addDemoNodes: false);

            Assert.AreSame(PluginHost.Shared.NodeTypes, main.NodeTypes,
                "主窗口应使用共享目录，而不是再建一份。");
            Assert.AreSame(PluginHost.Shared.NodeTypes, editor.NodeTypes,
                "编辑器应使用共享目录，而不是再建一份。");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响结论 */ }
            try { Directory.Delete(legacy, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
