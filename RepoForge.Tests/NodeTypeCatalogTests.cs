using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.Tests;

/// <summary>节点类型目录（<see cref="NodeTypeCatalog"/>）的聚合与查找行为。</summary>
[TestClass]
public class NodeTypeCatalogTests
{
    /// <summary>最小可用的 INodeType 桩：仅用于验证目录逻辑，不参与执行。</summary>
    private sealed class StubNodeType(string id, PipelineNodeKind kind = PipelineNodeKind.Script) : INodeType
    {
        public string NodeTypeId { get; } = id;
        public string DisplayName => NodeTypeId;
        public string Category => "Test";
        public string Color => "#123456";
        public PipelineNodeKind Kind { get; } = kind;

        public NodeConfig CreateDefaultConfig() => new MSBuildNodeConfig { NodeTypeId = NodeTypeId };
        public IReadOnlyList<ParameterGroup> ParameterGroups => [];
        public ValidationResult Validate(NodeConfig config) => ValidationResult.Ok();
        public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
            => throw new NotSupportedException();
    }

    [TestMethod]
    public void Ctor_Empty_IsEmpty()
    {
        var catalog = new NodeTypeCatalog(Array.Empty<INodeType>());

        Assert.AreEqual(0, catalog.All.Count);
        Assert.IsTrue(catalog.IsEmpty);
    }

    [TestMethod]
    public void Ctor_PreservesRegistrationOrder()
    {
        var catalog = new NodeTypeCatalog(new INodeType[]
        {
            new StubNodeType("B"),
            new StubNodeType("A")
        });

        CollectionAssert.AreEqual(
            new[] { "B", "A" },
            catalog.All.Select(t => t.NodeTypeId).ToArray());
    }

    [TestMethod]
    public void Get_IsCaseInsensitive()
    {
        var catalog = new NodeTypeCatalog(new INodeType[] { new StubNodeType("MSBuild") });

        Assert.IsNotNull(catalog.Get("msbuild"));
        Assert.IsNotNull(catalog.Get("MSBUILD"));
        Assert.IsNotNull(catalog.Get("MsBuild"));
    }

    [TestMethod]
    public void Get_MissingOrBlank_ReturnsNull()
    {
        var catalog = new NodeTypeCatalog(new INodeType[] { new StubNodeType("MSBuild") });

        Assert.IsNull(catalog.Get("Nope"));
        Assert.IsNull(catalog.Get(string.Empty));
        Assert.IsNull(catalog.Get("   "));
        Assert.IsNull(catalog.Get(null));
    }

    [TestMethod]
    public void Ctor_DuplicateIds_KeepsFirst()
    {
        var first = new StubNodeType("Dup");
        var second = new StubNodeType("Dup");

        var catalog = new NodeTypeCatalog(new INodeType[] { first, second });

        Assert.AreEqual(1, catalog.All.Count);
        Assert.AreSame(first, catalog.Get("Dup"));
    }

    [TestMethod]
    public void GetByKind_ReturnsMatchingType()
    {
        var script = new StubNodeType("Script", PipelineNodeKind.Script);
        var msbuild = new StubNodeType("MSBuild", PipelineNodeKind.MSBuild);
        var catalog = new NodeTypeCatalog(new INodeType[] { script, msbuild });

        Assert.AreSame(msbuild, catalog.GetByKind(PipelineNodeKind.MSBuild));
        Assert.AreSame(script, catalog.GetByKind(PipelineNodeKind.Script));
        Assert.IsNull(catalog.GetByKind(PipelineNodeKind.GitTag));
    }
}
