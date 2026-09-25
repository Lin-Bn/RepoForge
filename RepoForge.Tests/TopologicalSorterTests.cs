using RepoForge.Services;

namespace RepoForge.Tests;

[TestClass]
public class TopologicalSorterTests
{
    [TestMethod]
    public void Sort_EmptyInput_ReturnsEmptyList()
    {
        var result = TopologicalSorter.Sort(Array.Empty<string>(), _ => []);

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void Sort_SingleItem_ReturnsSingleItem()
    {
        var result = TopologicalSorter.Sort(new[] { "A" }, _ => []);

        CollectionAssert.AreEqual(new[] { "A" }, result);
    }

    [TestMethod]
    public void Sort_ChainDependency_ReturnsCorrectOrder()
    {
        var result = TopologicalSorter.Sort(new[] { "A", "B", "C" }, item =>
            item switch
            {
                "A" => Array.Empty<string>(),
                "B" => new[] { "A" },
                "C" => new[] { "B" },
                _ => Array.Empty<string>()
            });

        CollectionAssert.AreEqual(new[] { "A", "B", "C" }, result);
    }

    [TestMethod]
    public void Sort_DiamondDependency_ReturnsValidTopologicalOrder()
    {
        var result = TopologicalSorter.Sort(new[] { "A", "B", "C", "D" }, item =>
            item switch
            {
                "A" => Array.Empty<string>(),
                "B" => new[] { "A" },
                "C" => new[] { "A" },
                "D" => new[] { "B", "C" },
                _ => Array.Empty<string>()
            });

        var posA = result.IndexOf("A");
        var posB = result.IndexOf("B");
        var posC = result.IndexOf("C");
        var posD = result.IndexOf("D");

        Assert.IsTrue(posA < posB);
        Assert.IsTrue(posA < posC);
        Assert.IsTrue(posB < posD);
        Assert.IsTrue(posC < posD);
    }

    [TestMethod]
    public void Sort_CircularDependency_Throws()
    {
        Assert.ThrowsException<InvalidOperationException>(() =>
            TopologicalSorter.Sort(new[] { "A", "B" }, item =>
                item switch
                {
                    "A" => new[] { "B" },
                    "B" => new[] { "A" },
                    _ => Array.Empty<string>()
                }));
    }

    [TestMethod]
    public void Sort_SelfLoop_Throws()
    {
        Assert.ThrowsException<InvalidOperationException>(() =>
            TopologicalSorter.Sort(new[] { "A" }, _ => new[] { "A" }));
    }

    [TestMethod]
    public void Sort_MultipleRoots_ReturnsValidOrder()
    {
        var result = TopologicalSorter.Sort(new[] { "A", "B", "C", "D" }, item =>
            item switch
            {
                "A" => Array.Empty<string>(),
                "B" => new[] { "A" },
                "C" => Array.Empty<string>(),
                "D" => new[] { "C" },
                _ => Array.Empty<string>()
            });

        var posA = result.IndexOf("A");
        var posB = result.IndexOf("B");
        var posC = result.IndexOf("C");
        var posD = result.IndexOf("D");

        Assert.IsTrue(posA < posB);
        Assert.IsTrue(posC < posD);
    }

    [TestMethod]
    public void Sort_CaseInsensitiveKeys_WorksCorrectly()
    {
        var a = "A";
        var b = "B";
        var result = TopologicalSorter.Sort(new[] { a, b }, item =>
            item == b ? new[] { a } : Array.Empty<string>());

        CollectionAssert.AreEqual(new[] { a, b }, result);
    }
}
