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

    // ── 共存：未迁移节点仍用工厂 ─────────────────────────────────────────────

    [TestMethod]
    public void LegacyFactories_RemainRegisteredForNonMigratedNodes()
    {
        var loader = new PluginLoader();

        loader.Register(new VersionPlugin());

        Assert.IsNotNull(loader.GetFactory<VersionReadNodeParams>("VersionRead"),
            "尚未迁移到 INodeType 的节点应仍可通过工厂注册。");
        Assert.AreEqual(0, loader.NodeTypes.Count, "Version 尚未迁移，不应产生节点类型。");
    }

    [TestMethod]
    public void MigratedAndLegacyRegistrations_Coexist()
    {
        var loader = new PluginLoader();

        loader.Register(new BuildPlugin(new BuildService()));   // 已迁移：INodeType
        loader.Register(new ScriptPlugin());                     // 已迁移：INodeType
        loader.Register(new GitPlugin());                        // 已迁移：INodeType
        loader.Register(new VersionPlugin());                    // 未迁移：Factory

        Assert.IsNotNull(loader.GetNodeType("MSBuild"));
        Assert.IsNotNull(loader.GetNodeType("Script"));
        Assert.IsNotNull(loader.GetNodeType("Git"));
        Assert.IsNotNull(loader.GetNodeType("GitPush"));
        Assert.IsNotNull(loader.GetFactory<VersionReadNodeParams>("VersionRead"));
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
