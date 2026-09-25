using System.IO;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Git;
using RepoForge.Plugins.Script;
using RepoForge.Plugins.Version;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// 插件宿主：节点类型注册表，以及「已迁移（INodeType）」与
/// 「未迁移（IPipelineNodeFactory）」两种注册方式的共存（P3）。
/// </summary>
[TestClass]
public class PluginHostingTests
{
    private static PluginLoader BuildLoader()
    {
        var loader = new PluginLoader();
        loader.Register(new BuildPlugin(new BuildService()));
        return loader;
    }

    // ── 节点类型注册 ────────────────────────────────────────────────────────

    [TestMethod]
    public void RegisterBuildPlugin_RegistersMsBuildNodeType()
    {
        var loader = BuildLoader();

        var type = loader.GetNodeType("MSBuild");

        Assert.IsNotNull(type);
        Assert.AreEqual(PipelineNodeKind.MSBuild, type!.Kind);
        Assert.AreEqual(1, loader.NodeTypes.Count);
        Assert.AreEqual(1, loader.Plugins.Count);
        Assert.AreEqual("Build", loader.Plugins[0].DisplayName);
    }

    [TestMethod]
    public void GetNodeType_IsCaseInsensitive_AndNullSafe()
    {
        var loader = BuildLoader();

        Assert.IsNotNull(loader.GetNodeType("msbuild"));
        Assert.IsNotNull(loader.GetNodeType("MSBUILD"));
        Assert.IsNull(loader.GetNodeType("missing"));
        Assert.IsNull(loader.GetNodeType(string.Empty));
    }

    [TestMethod]
    public void RegisterNodeType_DuplicateId_KeepsFirst()
    {
        var loader = BuildLoader();
        var second = new MSBuildNodeType(new BuildService());

        loader.Register(new DuplicateMsBuildPlugin(second));

        Assert.AreEqual(1, loader.NodeTypes.Count);
        Assert.AreNotSame(second, loader.GetNodeType("MSBuild"),
            "重复注册的节点类型不应覆盖先注册者。");
    }

    [TestMethod]
    public void UnregisterNodeType_RemovesFromCatalog()
    {
        var loader = BuildLoader();

        loader.UnregisterNodeType("MSBuild");

        Assert.IsNull(loader.GetNodeType("MSBuild"));
        Assert.AreEqual(0, loader.NodeTypes.Count);
    }

    // ── 内置插件全部注册节点类型 ─────────────────────────────────────────────

    [TestMethod]
    public void BuiltInPlugins_RegisterOneNodeTypePerKind()
    {
        var loader = new PluginLoader();

        loader.Register(new BuildPlugin(new BuildService()));
        loader.Register(new ScriptPlugin());
        loader.Register(new GitPlugin());
        loader.Register(new VersionPlugin());

        CollectionAssert.AreEquivalent(
            new[]
            {
                "MSBuild", "Script", "Git", "GitCommit", "GitTag",
                "GitPush", "VersionSave", "VersionRead", "VersionBump"
            },
            loader.NodeTypes.Select(t => t.NodeTypeId).ToArray(),
            "9 个节点类型应全部经 INodeType 注册。");

        // Git 一个类型覆盖三个 Kind（别名）
        Assert.IsNotNull(loader.GetNodeType("Git"));
        Assert.AreEqual(PipelineNodeKind.Git, loader.GetNodeType("Git")!.Kind);
    }

    // ── 外部 DLL 扫描的健壮性 ────────────────────────────────────────────────

    [TestMethod]
    public void LoadFromDirectory_MissingDirectory_IsNoOp()
    {
        var loader = BuildLoader();

        loader.LoadFromDirectory(Path.Combine(
            Path.GetTempPath(), "repoforge-nonexistent-" + Guid.NewGuid().ToString("N")));

        Assert.AreEqual(1, loader.NodeTypes.Count);
    }

    /// <summary>注册一个与 MSBuild 同 Id 的节点类型，用于验证去重语义。</summary>
    private sealed class DuplicateMsBuildPlugin(INodeType type) : IPlugin
    {
        public string Id => "RepoForge.Tests.Duplicate";
        public string DisplayName => "Duplicate";
        public void Activate(IPluginRegistry registry) => registry.RegisterNodeType(type);
    }
}
