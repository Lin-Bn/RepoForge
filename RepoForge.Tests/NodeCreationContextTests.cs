using System.IO;
using RepoForge.Models;
using RepoForge.Pipeline;

namespace RepoForge.Tests;

/// <summary>运行时上下文 <see cref="NodeCreationContext"/> 的对象解析行为。</summary>
[TestClass]
public class NodeCreationContextTests
{
    private static NodeCreationContext Context(
        IEnumerable<ProjectItem>? projects = null,
        IEnumerable<RepoVersionInfo>? repos = null)
        => new()
        {
            OnOutput = _ => { },
            Projects = projects?.ToList() ?? [],
            Repos = repos?.ToList() ?? []
        };

    // ── ResolveProject ──────────────────────────────────────────────────────

    [TestMethod]
    public void ResolveProject_BlankInputs_ReturnsNull()
    {
        var context = Context(new[] { new ProjectItem { Name = "A", FilePath = @"C:\a.csproj" } });

        Assert.IsNull(context.ResolveProject(null));
        Assert.IsNull(context.ResolveProject(string.Empty));
        Assert.IsNull(context.ResolveProject("   "));
    }

    [TestMethod]
    public void ResolveProject_IsCaseInsensitive()
    {
        var project = new ProjectItem { Name = "A", FilePath = @"C:\repo\App.csproj" };
        var context = Context(new[] { project });

        Assert.AreSame(project, context.ResolveProject(@"c:\REPO\app.CSPROJ"));
    }

    [TestMethod]
    public void ResolveProject_Missing_ReturnsNull()
    {
        var context = Context(new[] { new ProjectItem { Name = "A", FilePath = @"C:\a.csproj" } });

        Assert.IsNull(context.ResolveProject(@"C:\other.csproj"));
    }

    [TestMethod]
    public void ResolveProject_EmptyCollection_ReturnsNull()
    {
        Assert.IsNull(Context().ResolveProject(@"C:\a.csproj"));
    }

    // ── ResolveRepo ─────────────────────────────────────────────────────────

    [TestMethod]
    public void ResolveRepo_MatchesByRootCaseInsensitively()
    {
        var repo = new RepoVersionInfo { RepoRoot = @"C:\repo\Alpha", IsGitRepo = true };
        var context = Context(repos: new[] { repo });

        Assert.AreSame(repo, context.ResolveRepo(@"c:\REPO\alpha"));
        Assert.IsNull(context.ResolveRepo(@"C:\repo\Beta"));
        Assert.IsNull(context.ResolveRepo(null));
    }

    // ── ProjectsInRepo ──────────────────────────────────────────────────────

    [TestMethod]
    public void ProjectsInRepo_BlankRoot_ReturnsEmpty()
    {
        var context = Context(new[] { new ProjectItem { Name = "A", FilePath = @"C:\a.csproj" } });

        Assert.AreEqual(0, context.ProjectsInRepo(null).Count);
        Assert.AreEqual(0, context.ProjectsInRepo("  ").Count);
    }

    [TestMethod]
    public void ProjectsInRepo_GroupsProjectsByNearestGitRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "repoforge-tests-" + Guid.NewGuid().ToString("N"));
        var repoA = Path.Combine(root, "repoA");
        var nested = Path.Combine(repoA, "src", "proj");
        Directory.CreateDirectory(Path.Combine(repoA, ".git"));
        Directory.CreateDirectory(nested);

        try
        {
            var inside = new ProjectItem { Name = "Inside", FilePath = nested };
            var outside = new ProjectItem { Name = "Outside", FilePath = Path.Combine(root, "loose.txt") };
            var context = Context(new[] { inside, outside });

            var result = context.ProjectsInRepo(repoA);

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("Inside", result[0].Name);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }
}
