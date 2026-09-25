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

    // ── 内置插件已全部迁移；工厂通道仅剩外置插件 ─────────────────────────────

    [TestMethod]
    public void BuiltInPlugins_RegisterOnlyNodeTypes()
    {
        var loader = new PluginLoader();

        loader.Register(new BuildPlugin(new BuildService()));
        loader.Register(new ScriptPlugin());
        loader.Register(new GitPlugin());
        loader.Register(new VersionPlugin());

        Assert.AreEqual(9, loader.NodeTypes.Count,
            "MSBuild / Script / Git / GitCommit / GitTag / GitPush / VersionSave / VersionRead / VersionBump。");

        // 内置插件不再使用工厂通道
        Assert.IsNull(loader.GetFactory<VersionReadNodeParams>("VersionRead"));
        Assert.IsNull(loader.GetFactory<VersionBumpNodeParams>("VersionBump"));
    }

    [TestMethod]
    public void FactoryRegistry_ServesOutOfTreePlugins()
    {
        // [过渡期] 外置 DLL 插件仍可用工厂注册；该通道会在批次 4 的收尾清理中随
        // IPluginNodeFactory / RegisterFactory 一起移除。
        var loader = new PluginLoader();

        loader.Register(new ExternalFactoryPlugin());

        Assert.IsNotNull(loader.GetFactory<VersionBumpNodeParams>("ExternalDummy"));
        Assert.AreEqual(0, loader.NodeTypes.Count);

        loader.UnregisterFactory("ExternalDummy");
        Assert.IsNull(loader.GetFactory<VersionBumpNodeParams>("ExternalDummy"));
    }

    private sealed class DummyNode : IPipelineNode
    {
        public string Name => "external-dummy";

        public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
            => Task.FromResult(NodeResult.Ok());
    }

    private sealed class DummyFactory : IPipelineNodeFactory<VersionBumpNodeParams>
    {
        public string NodeTypeId => "ExternalDummy";

        public IPipelineNode Create(VersionBumpNodeParams parameters) => new DummyNode();
    }

    private sealed class ExternalFactoryPlugin : IPlugin
    {
        public string Id => "test.external";
        public string DisplayName => "External test plugin";

        public void Activate(IPluginRegistry registry)
            => registry.RegisterFactory(new DummyFactory());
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
