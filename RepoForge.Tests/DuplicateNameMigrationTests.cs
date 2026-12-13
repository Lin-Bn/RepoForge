using System.IO;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// P2-6 旧数据迁移：重名工程唯一化 + 依赖重映射。
/// 覆盖规则顺序（同目录 → 最长公共前缀 → 文件顺序）、幂等、备份、开关与 MainViewModel 集成。
/// </summary>
[TestClass]
public class DuplicateNameMigrationTests
{
    private readonly List<string> _tempDirs = [];

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
        _tempDirs.Clear();
    }

    private string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private static ProjectEntry Entry(string name, string path, params string[] dependencies) => new()
    {
        Name = name,
        FilePath = path,
        DependencyNames = [.. dependencies]
    };

    // ── 重命名 ──────────────────────────────────────────────────────────────

    [TestMethod]
    public void NoDuplicates_PlanReportsNoChange_AndDoesNotMutate()
    {
        var entries = new List<ProjectEntry>
        {
            Entry("A", @"C:\w\a\a.csproj"),
            Entry("B", @"C:\w\b\b.csproj")
        };

        var plan = DuplicateNameMigrator.Plan(entries);

        Assert.IsFalse(DuplicateNameMigrator.HasDuplicates(entries));
        Assert.IsFalse(plan.Changed, "没有重名时不应产生迁移计划。");
        Assert.AreEqual(0, plan.Renames.Count);
        Assert.AreEqual("A", entries[0].Name, "Plan 不能修改原始数据。");
    }

    [TestMethod]
    public void TwoDuplicates_SecondGetsSuffix()
    {
        var entries = new List<ProjectEntry>
        {
            Entry("Demo", @"C:\w\a\Demo.csproj"),
            Entry("Demo", @"C:\w\b\Demo.csproj")
        };

        var plan = DuplicateNameMigrator.Plan(entries);
        DuplicateNameMigrator.Apply(plan);

        Assert.AreEqual("Demo", entries[0].Name);
        Assert.AreEqual("Demo (2)", entries[1].Name);
        Assert.AreEqual(1, plan.Renames.Count);
    }

    [TestMethod]
    public void CaseInsensitiveDuplicates_AreRenamed()
    {
        var entries = new List<ProjectEntry>
        {
            Entry("Foo", @"C:\w\a\Foo.csproj"),
            Entry("foo", @"C:\w\b\foo.csproj")
        };

        var plan = DuplicateNameMigrator.Plan(entries);
        DuplicateNameMigrator.Apply(plan);

        Assert.AreEqual("Foo", entries[0].Name);
        Assert.AreEqual("foo (2)", entries[1].Name,
            "大小写不同的同名工程也视为重名，保留各自原有大小写。");
    }

    [TestMethod]
    public void SuffixCollision_UsesNextAvailableNumber()
    {
        var entries = new List<ProjectEntry>
        {
            Entry("Demo", @"C:\w\a\Demo.csproj"),
            Entry("Demo (2)", @"C:\w\b\Demo.csproj"),
            Entry("Demo", @"C:\w\c\Demo.csproj")
        };

        var plan = DuplicateNameMigrator.Plan(entries);
        DuplicateNameMigrator.Apply(plan);

        Assert.AreEqual("Demo", entries[0].Name);
        Assert.AreEqual("Demo (2)", entries[1].Name);
        Assert.AreEqual("Demo (3)", entries[2].Name,
            "生成名必须继续避开已存在的 Demo (2)。");
    }

    // ── 依赖重映射 ──────────────────────────────────────────────────────────

    [TestMethod]
    public void AmbiguousDependency_PrefersSameDirectory()
    {
        var root = NewTempDir();
        var dirA = Path.Combine(root, "a");
        var dirC = Path.Combine(root, "c");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirC);

        var entries = new List<ProjectEntry>
        {
            Entry("Demo", Path.Combine(dirA, "Demo.csproj")),
            Entry("Demo", Path.Combine(dirC, "Demo.csproj")),   // 会被改成 Demo (2)
            Entry("App", Path.Combine(dirC, "App.csproj"), "Demo")
        };

        var plan = DuplicateNameMigrator.Plan(entries);
        DuplicateNameMigrator.Apply(plan);

        Assert.AreEqual("Demo (2)", entries[1].Name);
        Assert.AreEqual("Demo (2)", entries[2].DependencyNames.Single(),
            "依赖应优先映射到与 App 同目录的那个 Demo。");
    }

    [TestMethod]
    public void AmbiguousDependency_FallsBackToLongestCommonPrefix()
    {
        var root = NewTempDir();
        var deep = Path.Combine(root, "aaa", "sub");
        var near = Path.Combine(root, "aaa");
        var far = Path.Combine(root, "aab");
        Directory.CreateDirectory(deep);
        Directory.CreateDirectory(near);
        Directory.CreateDirectory(far);

        var entries = new List<ProjectEntry>
        {
            Entry("Demo", Path.Combine(far, "Demo.csproj")),
            Entry("Demo", Path.Combine(near, "Demo.csproj")),   // 会被改成 Demo (2)
            Entry("App", Path.Combine(deep, "App.csproj"), "Demo")
        };

        var plan = DuplicateNameMigrator.Plan(entries);
        DuplicateNameMigrator.Apply(plan);

        Assert.AreEqual("Demo (2)", entries[2].DependencyNames.Single(),
            "不同目录时，应选择与 App 路径前缀更长的 Demo。");
    }

    [TestMethod]
    public void UnknownDependency_IsPreservedWithWarning()
    {
        var entries = new List<ProjectEntry>
        {
            Entry("App", @"C:\w\a\App.csproj", "Ghost")
        };

        var plan = DuplicateNameMigrator.Plan(entries);
        DuplicateNameMigrator.Apply(plan);

        CollectionAssert.Contains(entries[0].DependencyNames, "Ghost");
        Assert.IsTrue(plan.Warnings.Any(w => w.Contains("未知依赖")),
            "未知依赖应保留并告警，而不是静默删除。");
    }

    [TestMethod]
    public void SelfDependency_IsRemovedWithWarning()
    {
        var entries = new List<ProjectEntry>
        {
            Entry("Solo", @"C:\w\solo\Solo.csproj", "Solo")
        };

        var plan = DuplicateNameMigrator.Plan(entries);
        DuplicateNameMigrator.Apply(plan);

        Assert.AreEqual(0, entries[0].DependencyNames.Count, "自依赖应被移除，避免构造环。");
        Assert.IsTrue(plan.Warnings.Any(w => w.Contains("自依赖")));
    }

    [TestMethod]
    public void DuplicateDependencyNames_AreDeduplicated()
    {
        var entries = new List<ProjectEntry>
        {
            Entry("Demo", @"C:\w\a\Demo.csproj"),
            Entry("Demo", @"C:\w\b\Demo.csproj"),
            Entry("App", @"C:\w\a\App.csproj", "Demo", "Demo")
        };

        var plan = DuplicateNameMigrator.Plan(entries);
        DuplicateNameMigrator.Apply(plan);

        Assert.AreEqual(1, entries[2].DependencyNames.Count,
            "重映射后重复的依赖名应去重。");
    }

    [TestMethod]
    public void Migration_IsIdempotent()
    {
        var entries = new List<ProjectEntry>
        {
            Entry("Demo", @"C:\w\a\Demo.csproj"),
            Entry("Demo", @"C:\w\b\Demo.csproj")
        };

        DuplicateNameMigrator.Apply(DuplicateNameMigrator.Plan(entries));
        var second = DuplicateNameMigrator.Plan(entries);

        Assert.IsFalse(second.Changed, "第二次迁移不应再产生任何改动。");
    }

    // ── MainViewModel 集成：备份、写盘、开关 ────────────────────────────────

    private (string Root, string Legacy, WorkspaceInfo Workspace) NewWorkspaceWithDuplicates(
        bool autoMigrate = true)
    {
        var root = NewTempDir();
        var legacy = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacy);

        var workspace = new WorkspaceService(root, legacy).ResolveStartupWorkspace();
        var dirB = Path.Combine(root, "b");
        var dirC = Path.Combine(root, "c");
        Directory.CreateDirectory(dirB);
        Directory.CreateDirectory(dirC);

        new ProjectConfigService(workspace.Directory).Save(new ProjectConfig
        {
            Projects =
            [
                Entry("Demo", Path.Combine(dirB, "Demo.csproj")),
                Entry("Demo", Path.Combine(dirC, "Demo.csproj")),
                Entry("App", Path.Combine(dirC, "App.csproj"), "Demo")
            ]
        });

        new ProjectConfigService(workspace.Directory).SaveSettings(new AppSettings
        {
            AutoMigrateDuplicateProjectNames = autoMigrate
        });

        return (root, legacy, workspace);
    }

    [TestMethod]
    public void MainViewModel_MigratesDuplicates_PersistsAndBacksUp()
    {
        var (root, legacy, workspace) = NewWorkspaceWithDuplicates();
        var configPath = Path.Combine(workspace.Directory, "projects.json");
        var original = File.ReadAllText(configPath);

        using var vm = new MainViewModel(new WorkspaceService(root, legacy));

        Assert.AreEqual("Demo", vm.Projects[0].Name);
        Assert.AreEqual("Demo (2)", vm.Projects[1].Name);
        Assert.AreEqual("Demo (2)", vm.Projects[2].DependencyNames.Single(),
            "依赖应被重映射到同目录的 Demo (2)。");
        Assert.IsTrue(File.Exists(configPath + ".bak"), "迁移前必须留下 projects.json.bak。");
        Assert.AreEqual(original, File.ReadAllText(configPath + ".bak"),
            "备份必须与迁移前内容一致。");
        Assert.AreNotEqual(original, File.ReadAllText(configPath), "迁移结果必须写回 projects.json。");
        Assert.IsTrue(vm.OutputLines.Any(l => l.Text.Contains("[MIGRATE]")),
            "输出面板应说明发生了迁移。");

        // 再次启动应幂等：不再改名、不再写备份
        var before = File.ReadAllText(configPath);
        using var again = new MainViewModel(new WorkspaceService(root, legacy));
        Assert.AreEqual("Demo (2)", again.Projects[1].Name);
        Assert.AreEqual(before, File.ReadAllText(configPath), "幂等：第二次启动不应再改文件。");
    }

    [TestMethod]
    public void MainViewModel_WhenAutoMigrateDisabled_KeepsNamesAndDoesNotWrite()
    {
        var (root, legacy, workspace) = NewWorkspaceWithDuplicates(autoMigrate: false);
        var configPath = Path.Combine(workspace.Directory, "projects.json");
        var original = File.ReadAllText(configPath);

        using var vm = new MainViewModel(new WorkspaceService(root, legacy));

        Assert.AreEqual("Demo", vm.Projects[0].Name);
        Assert.AreEqual("Demo", vm.Projects[1].Name, "关闭迁移后应保留旧名字。");
        Assert.AreEqual(original, File.ReadAllText(configPath), "关闭迁移时不得写盘。");
        Assert.IsFalse(File.Exists(configPath + ".bak"), "关闭迁移时不应创建备份。");
        Assert.IsTrue(vm.OutputLines.Any(l => l.Text.Contains("自动迁移已关闭")),
            "应输出一次 WARN 说明开关状态。");
    }
}
