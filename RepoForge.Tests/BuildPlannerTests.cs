using System.IO;
using RepoForge.Models;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// <see cref="BuildPlanner"/> 纯规划层的行为锁定：勾选过滤、脚本集合、拓扑顺序与波次、环检测。
/// </summary>
[TestClass]
public class BuildPlannerTests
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

    /// <summary>创建真实存在的工程文件，使 <see cref="ProjectItem.GitOnly"/> 为 false。</summary>
    private ProjectItem BuildProject(string name, params string[] dependencies)
    {
        var path = Path.Combine(NewTempDir(), $"{name}.csproj");
        File.WriteAllText(path, "<Project />");
        var project = new ProjectItem { Name = name, FilePath = path, DoBuild = true };
        foreach (var dependency in dependencies)
            project.DependencyNames.Add(dependency);
        return project;
    }

    private ProjectItem ScriptOnlyProject(string name)
    {
        var path = Path.Combine(NewTempDir(), $"{name}.csproj");
        File.WriteAllText(path, "<Project />");
        var project = new ProjectItem { Name = name, FilePath = path, DoBuild = false, DoRebuild = false };
        project.Scripts.Add(PostBuildScript());
        return project;
    }

    private ProjectItem GitOnlyProject(string name)
    {
        // 目录（或任何不存在的路径）→ GitOnly = true
        return new ProjectItem { Name = name, FilePath = NewTempDir(), DoBuild = true };
    }

    private static ScriptEntry PostBuildScript() => new()
    {
        Name = "after",
        ScriptPath = @"C:\repo\tools\after.bat",
        RunAfterBuild = true
    };

    [TestMethod]
    public void Create_GitOnlyProjects_AreExcludedFromBuildAndScripts()
    {
        var gitOnly = GitOnlyProject("GitOnly");
        gitOnly.Scripts.Add(PostBuildScript());
        var built = BuildProject("Built");
        var scriptsOnly = ScriptOnlyProject("ScriptsOnly");
        var all = new List<ProjectItem> { gitOnly, built, scriptsOnly };

        var plan = BuildPlanner.Create(all, all);

        Assert.AreEqual(1, plan.ToBuild.Count, "GitOnly 项目不能参与构建。");
        Assert.AreEqual("Built", plan.ToBuild[0].Name);
        CollectionAssert.AreEqual(new[] { "Built" }, plan.Ordered.Select(p => p.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "ScriptsOnly" }, plan.ScriptsOnly.Select(p => p.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "ScriptsOnly" }, plan.ScriptProjects.Select(p => p.Name).ToArray(),
            "GitOnly 项目即使配了 RunAfterBuild 脚本也不能执行脚本。");
    }

    [TestMethod]
    public void Create_ScriptsOnlyProject_IsNotBuiltButRunsScripts()
    {
        var scriptsOnly = ScriptOnlyProject("OnlyScripts");
        var all = new List<ProjectItem> { scriptsOnly };

        var plan = BuildPlanner.Create(all, all);

        Assert.AreEqual(0, plan.ToBuild.Count, "DoBuild/DoRebuild 都为 false 时不应构建。");
        Assert.AreEqual(0, plan.Ordered.Count);
        Assert.AreEqual(0, plan.Waves.Count);
        Assert.AreEqual(1, plan.ScriptsOnly.Count);
        Assert.AreEqual(1, plan.ScriptProjects.Count);
    }

    [TestMethod]
    public void Create_BuildAndScriptProject_AppearsInOrderedAndScriptProjects()
    {
        var project = BuildProject("Both");
        project.Scripts.Add(PostBuildScript());
        var all = new List<ProjectItem> { project };

        var plan = BuildPlanner.Create(all, all);

        Assert.AreEqual(1, plan.ToBuild.Count);
        Assert.AreEqual(1, plan.Ordered.Count);
        Assert.AreEqual(0, plan.ScriptsOnly.Count, "既构建又配脚本的项目不是「仅脚本」项目。");
        CollectionAssert.AreEqual(new[] { "Both" }, plan.ScriptProjects.Select(p => p.Name).ToArray(),
            "既构建又配脚本的项目必须同时出现在执行脚本的集合里。");
    }

    [TestMethod]
    public void Create_DependencyChain_OrdersProjectsAndComputesWaves()
    {
        var a = BuildProject("A");
        var b = BuildProject("B", "A");
        var c = BuildProject("C", "B");
        var independent = BuildProject("D");
        var all = new List<ProjectItem> { a, b, c, independent };

        var plan = BuildPlanner.Create(all, all);

        Assert.AreEqual(4, plan.Ordered.Count);
        var names = plan.Ordered.Select(p => p.Name).ToList();
        Assert.IsTrue(names.IndexOf("A") < names.IndexOf("B"), "A 必须排在 B 之前。");
        Assert.IsTrue(names.IndexOf("B") < names.IndexOf("C"), "B 必须排在 C 之前。");

        Assert.AreEqual(3, plan.Waves.Count);
        CollectionAssert.AreEquivalent(new[] { "A", "D" }, plan.Waves[0].Select(p => p.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "B" }, plan.Waves[1].Select(p => p.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "C" }, plan.Waves[2].Select(p => p.Name).ToArray());
    }

    [TestMethod]
    public void Create_DependencyNames_MatchIgnoringCase()
    {
        var lib = BuildProject("Lib");
        var app = BuildProject("App", "lib");
        var all = new List<ProjectItem> { app, lib };

        var plan = BuildPlanner.Create(all, all);

        Assert.AreEqual(2, plan.Ordered.Count);
        var names = plan.Ordered.Select(p => p.Name).ToList();
        Assert.IsTrue(names.IndexOf("Lib") < names.IndexOf("App"),
            "依赖名匹配应忽略大小写：App 依赖 lib 时必须先构建 Lib。");
    }

    [TestMethod]
    public void Create_CircularDependency_ThrowsInvalidOperationException()
    {
        var a = BuildProject("A", "B");
        var b = BuildProject("B", "A");
        var all = new List<ProjectItem> { a, b };

        var ex = Assert.ThrowsException<InvalidOperationException>(
            () => BuildPlanner.Create(all, all));
        StringAssert.Contains(ex.Message, "Circular dependency");
    }

    [TestMethod]
    public void OrderForBuild_CircularDependency_ThrowsInvalidOperationException()
    {
        var a = BuildProject("A", "B");
        var b = BuildProject("B", "A");

        Assert.ThrowsException<InvalidOperationException>(
            () => BuildPlanner.OrderForBuild([a, b], [a, b]));
    }

    [TestMethod]
    public void Create_EmptySelection_ReturnsEmptyPlan()
    {
        var plan = BuildPlanner.Create([], []);

        Assert.AreEqual(0, plan.ToBuild.Count);
        Assert.AreEqual(0, plan.Ordered.Count);
        Assert.AreEqual(0, plan.ScriptsOnly.Count);
        Assert.AreEqual(0, plan.ScriptProjects.Count);
        Assert.AreEqual(0, plan.Waves.Count);
    }
}
