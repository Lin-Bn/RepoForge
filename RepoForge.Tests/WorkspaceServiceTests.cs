using System.IO;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// 工作区：目录布局、首次运行迁移、增删改、上次使用记忆，以及运行期切换的隔离性。
/// 全部使用临时目录，不触碰真实的 %LocalAppData%\RepoForge。
/// </summary>
[TestClass]
public class WorkspaceServiceTests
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

    // ── 首次运行与迁移 ──────────────────────────────────────────────────────

    [TestMethod]
    public void ResolveStartupWorkspace_FirstRun_CreatesDefaultAndMigratesLegacyConfig()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        File.WriteAllText(Path.Combine(legacy, "projects.json"),
            """{"Projects":[{"Name":"App","FilePath":"C:\\repo\\App.csproj"}]}""");
        File.WriteAllText(Path.Combine(legacy, "settings.json"), """{"GlobalConfiguration":"Release"}""");
        File.WriteAllText(Path.Combine(root, "run-history.json"), "[]");

        var service = new WorkspaceService(root, legacy);
        var workspace = service.ResolveStartupWorkspace();

        Assert.AreEqual(WorkspaceService.DefaultWorkspaceId, workspace.Id);
        Assert.IsTrue(File.Exists(workspace.ConfigPath), "旧版 projects.json 应被迁移进默认工作区。");
        Assert.IsTrue(File.Exists(workspace.SettingsPath), "旧版 settings.json 应被迁移。");
        Assert.IsTrue(File.Exists(workspace.RunHistoryPath), "旧版运行历史应被迁移。");
        Assert.IsTrue(Directory.Exists(workspace.TemplatesDirectory), "新工作区应带模板目录。");
        Assert.AreEqual(workspace.Id, service.LastWorkspaceId);
        Assert.IsTrue(File.Exists(Path.Combine(legacy, "projects.json")), "旧文件应保留（复制而非移动）。");
    }

    [TestMethod]
    public void ResolveStartupWorkspace_SecondRun_ReusesExistingWorkspace()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var first = new WorkspaceService(root, legacy).ResolveStartupWorkspace();

        var second = new WorkspaceService(root, legacy).ResolveStartupWorkspace();

        Assert.AreEqual(first.Id, second.Id);
        Assert.AreEqual(1, new WorkspaceService(root, legacy).List().Count);
    }

    // ── 增删改 ──────────────────────────────────────────────────────────────

    [TestMethod]
    public void Create_GivesUniqueIdsAndTemplatesDirectory()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());

        var first = service.Create("发布");
        var second = service.Create("发布");

        Assert.AreEqual("发布", first.Id);
        Assert.AreEqual("发布-2", second.Id, "同名工作区必须得到不同目录名。");
        Assert.IsTrue(Directory.Exists(first.TemplatesDirectory));
        CollectionAssert.AreEquivalent(
            new[] { first.Id, second.Id },
            service.List().Select(w => w.Id).ToArray());
    }

    [TestMethod]
    public void Create_WithPreferredId_SanitizesPathSeparatorsAndTraversal()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var service = new WorkspaceService(root, legacy);

        var traversal = service.Create("Traversal", @"..\escaped");
        Assert.AreEqual("escaped", traversal.Id);
        Assert.IsFalse(traversal.Directory.Contains("..", StringComparison.Ordinal),
            "preferredId 不能逃出 workspaces 目录。");
        Assert.IsTrue(traversal.Directory.StartsWith(service.WorkspacesDirectory,
            StringComparison.OrdinalIgnoreCase));

        var colon = service.Create("Colon", "a:b");
        Assert.AreEqual("a-b", colon.Id);
        Assert.IsTrue(Directory.Exists(colon.Directory));

        var reserved = service.Create("Reserved", "CON");
        Assert.AreEqual("workspace", reserved.Id, "保留设备名必须回退到安全目录名。");
    }

    [TestMethod]
    public void Rename_ChangesDisplayNameButNotDirectory()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var service = new WorkspaceService(root, legacy);
        var workspace = service.Create("旧名");
        var directory = workspace.Directory;

        Assert.IsTrue(service.Rename(workspace.Id, "新名"));

        var reloaded = new WorkspaceService(root, legacy).Find(workspace.Id);
        Assert.IsNotNull(reloaded);
        Assert.AreEqual("新名", reloaded.Name, "显示名应持久化。");
        Assert.AreEqual(directory, reloaded.Directory, "重命名不得移动目录。");
    }

    [TestMethod]
    public void Delete_RefusesToRemoveLastWorkspace()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());
        var only = service.ResolveStartupWorkspace();

        Assert.IsFalse(service.Delete(only.Id), "最后一个工作区不能删除。");
    }

    [TestMethod]
    public void Delete_RemovesDirectoryAndKeepsTheRest()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());
        service.ResolveStartupWorkspace();
        var second = service.Create("第二");

        Assert.IsTrue(service.Delete(second.Id));

        Assert.IsFalse(Directory.Exists(second.Directory), "目录应被删除。");
        Assert.AreEqual(1, service.List().Count);
    }

    [TestMethod]
    public void LastWorkspaceId_IsPersistedAcrossInstances()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var service = new WorkspaceService(root, legacy);
        service.ResolveStartupWorkspace();
        var second = service.Create("第二");

        service.SetLastWorkspaceId(second.Id);
        var resolved = new WorkspaceService(root, legacy).ResolveStartupWorkspace();

        Assert.AreEqual(second.Id, resolved.Id, "应回到上次使用的工作区。");
    }

    // ── 容错 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void CorruptWorkspaceFile_FallsBackToDirectoryName()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());
        var workspace = service.Create("可恢复");
        File.WriteAllText(Path.Combine(workspace.Directory, "workspace.json"), "{ not json");

        var reloaded = service.Find(workspace.Id);

        Assert.IsNotNull(reloaded);
        Assert.AreEqual(workspace.Id, reloaded.Name, "描述文件损坏时退回目录名，工作区仍可用。");
    }

    [TestMethod]
    public void Workspaces_KeepSeparateDataFiles()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());
        var a = service.Create("A");
        var b = service.Create("B");

        Assert.AreNotEqual(a.ConfigPath, b.ConfigPath);
        Assert.AreNotEqual(a.SettingsPath, b.SettingsPath);
        Assert.AreNotEqual(a.RunHistoryPath, b.RunHistoryPath);
        Assert.AreNotEqual(a.TemplatesDirectory, b.TemplatesDirectory);
    }

    [TestMethod]
    public void List_SortsByDisplayName()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());
        service.Create("Bravo");
        service.Create("Alpha");
        service.Create("Charlie");

        CollectionAssert.AreEqual(
            new[] { "Alpha", "Bravo", "Charlie" },
            service.List().Select(w => w.Name).ToArray(),
            "下拉框顺序应按显示名，而不是内部目录名。");
    }

    // ── 运行期切换（MainViewModel） ─────────────────────────────────────────

    [TestMethod]
    public void MainViewModel_SwitchingWorkspace_ReloadsProjectsAndRemembersLast()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var service = new WorkspaceService(root, legacy);
        using var vm = new MainViewModel(service);

        Assert.AreEqual(1, vm.Workspaces.Count);
        Assert.AreEqual(WorkspaceService.DefaultWorkspaceId, vm.CurrentWorkspace!.Id);
        Assert.AreEqual(0, vm.Projects.Count);

        // 第二个工作区里放一个工程（FilePath 不存在 → 当作 Git-only，不解析 MSBuild 配置）
        var second = service.Create("第二");
        Assert.IsTrue(new ProjectConfigService(second.Directory).Save(new ProjectConfig
        {
            Projects = [new ProjectEntry { Name = "App", FilePath = @"C:\repo\App.csproj" }]
        }));

        vm.CurrentWorkspace = second;

        Assert.AreEqual(second.Id, vm.CurrentWorkspace.Id);
        Assert.AreEqual(1, vm.Projects.Count, "切换后应加载新工作区的工程列表。");
        Assert.AreEqual("App", vm.Projects[0].Name);
        Assert.AreEqual(second.Id, service.LastWorkspaceId, "切换应记住上次使用的工作区。");

        // 切回默认工作区：工程列表应回到空的（数据没有串）
        vm.CurrentWorkspace = vm.Workspaces.First(w => w.Id == WorkspaceService.DefaultWorkspaceId);
        Assert.AreEqual(0, vm.Projects.Count, "各工作区的工程列表必须互不影响。");
    }

    [TestMethod]
    public void MainViewModel_RefusesSwitchWhileRunning()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());
        using var vm = new MainViewModel(service);
        var second = service.Create("第二");
        vm.Workspaces.Add(second);

        vm.IsBuilding = true;
        Assert.IsFalse(vm.TrySwitchWorkspace(second), "运行中不允许切换工作区。");
        Assert.AreEqual(WorkspaceService.DefaultWorkspaceId, vm.CurrentWorkspace!.Id);

        vm.IsBuilding = false;
        Assert.IsTrue(vm.TrySwitchWorkspace(second));
        Assert.AreEqual(second.Id, vm.CurrentWorkspace!.Id);
    }

    [TestMethod]
    public void MainViewModel_DeleteWorkspace_SwitchesToRemaining()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());
        using var vm = new MainViewModel(service);
        var second = vm.AddWorkspace("第二");
        Assert.AreEqual(second.Id, vm.CurrentWorkspace!.Id);

        Assert.IsTrue(vm.DeleteWorkspace(second.Id));

        Assert.AreEqual(WorkspaceService.DefaultWorkspaceId, vm.CurrentWorkspace!.Id,
            "删除当前工作区后应自动切到剩下的那个。");
        Assert.AreEqual(1, vm.Workspaces.Count);
    }

    [TestMethod]
    public void MainViewModel_RefreshWorkspaceList_PicksUpExternallyCreatedWorkspace()
    {
        var root = NewTempDir();
        var service = new WorkspaceService(root, NewTempDir());
        using var vm = new MainViewModel(service);
        Assert.AreEqual(1, vm.Workspaces.Count);

        // 模拟另一个进程 / 手工拷贝：只通过服务创建，不经过 VM
        var external = service.Create("外部工作区");
        Assert.AreEqual(1, vm.Workspaces.Count);

        vm.RefreshWorkspaceList();

        Assert.AreEqual(2, vm.Workspaces.Count);
        Assert.IsTrue(vm.Workspaces.Any(w => w.Id == external.Id));
        Assert.AreEqual(WorkspaceService.DefaultWorkspaceId, vm.CurrentWorkspace!.Id,
            "刷新列表不应改变当前选中的工作区。");
    }
}
