using RepoForge.Models;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

[TestClass]
public class BuildWavesTests
{
    private static ProjectItem MakeProject(string name, params string[] deps)
    {
        var p = new ProjectItem { Name = name, FilePath = $"{name}.csproj" };
        foreach (var d in deps) p.DependencyNames.Add(d);
        return p;
    }

    [TestMethod]
    public void BuildWaves_EmptyInput_ReturnsEmptyList()
    {
        var result = MainViewModel.BuildWaves(
            new List<ProjectItem>(),
            new Dictionary<string, ProjectItem>(StringComparer.OrdinalIgnoreCase));

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void BuildWaves_SingleProject_ReturnsOneWave()
    {
        var a = MakeProject("A");
        var map = new Dictionary<string, ProjectItem>(StringComparer.OrdinalIgnoreCase) { ["A"] = a };

        var result = MainViewModel.BuildWaves(new List<ProjectItem> { a }, map);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("A", result[0][0].Name);
    }

    [TestMethod]
    public void BuildWaves_ChainDependency_CreatesSeparateWaves()
    {
        var a = MakeProject("A");
        var b = MakeProject("B", "A");
        var c = MakeProject("C", "B");
        var map = new Dictionary<string, ProjectItem>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = a, ["B"] = b, ["C"] = c
        };
        var ordered = new List<ProjectItem> { a, b, c };

        var result = MainViewModel.BuildWaves(ordered, map);

        Assert.AreEqual(3, result.Count);
        Assert.AreEqual("A", result[0][0].Name);
        Assert.AreEqual("B", result[1][0].Name);
        Assert.AreEqual("C", result[2][0].Name);
    }

    [TestMethod]
    public void BuildWaves_IndependentProjects_SameWave()
    {
        var a = MakeProject("A");
        var b = MakeProject("B");
        var c = MakeProject("C");
        var map = new Dictionary<string, ProjectItem>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = a, ["B"] = b, ["C"] = c
        };
        var ordered = new List<ProjectItem> { a, b, c };

        var result = MainViewModel.BuildWaves(ordered, map);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(3, result[0].Count);
    }

    [TestMethod]
    public void BuildWaves_DiamondDependency_WavesCorrectly()
    {
        var a = MakeProject("A");
        var b = MakeProject("B", "A");
        var c = MakeProject("C", "A");
        var d = MakeProject("D", "B", "C");
        var map = new Dictionary<string, ProjectItem>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = a, ["B"] = b, ["C"] = c, ["D"] = d
        };
        var ordered = new List<ProjectItem> { a, b, c, d };

        var result = MainViewModel.BuildWaves(ordered, map);

        Assert.AreEqual(3, result.Count);
        Assert.AreEqual("A", result[0][0].Name);
        Assert.AreEqual(2, result[1].Count);
        Assert.IsTrue(result[1].Any(p => p.Name == "B"));
        Assert.IsTrue(result[1].Any(p => p.Name == "C"));
        Assert.AreEqual("D", result[2][0].Name);
    }

    [TestMethod]
    public void BuildWaves_MixedIndependentAndDependent_WavesCorrectly()
    {
        var a = MakeProject("A");
        var b = MakeProject("B", "A");
        var c = MakeProject("C");
        var d = MakeProject("D", "C");
        var map = new Dictionary<string, ProjectItem>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = a, ["B"] = b, ["C"] = c, ["D"] = d
        };
        var ordered = new List<ProjectItem> { a, c, b, d };

        var result = MainViewModel.BuildWaves(ordered, map);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(2, result[0].Count);
        Assert.IsTrue(result[0].Any(p => p.Name == "A"));
        Assert.IsTrue(result[0].Any(p => p.Name == "C"));
        Assert.AreEqual(2, result[1].Count);
        Assert.IsTrue(result[1].Any(p => p.Name == "B"));
        Assert.IsTrue(result[1].Any(p => p.Name == "D"));
    }
}
