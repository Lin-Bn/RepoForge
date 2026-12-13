using System.IO;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// P2-5：程序化 Git Pull / Fetch 的超时可配置。
/// <list type="bullet">
///   <item>默认 0（不超时），保持历史行为；</item>
///   <item>设置范围被夹紧到 0..3600；</item>
///   <item>设置按工作区持久化，重启后恢复。</item>
/// </list>
/// </summary>
[TestClass]
public class GitTimeoutSettingTests
{
    [TestMethod]
    public void GitTimeout_ClampsAndPersists()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        try
        {
            using var vm = new MainViewModel(new WorkspaceService(root, legacy));
            Assert.AreEqual(0, vm.GitTimeoutSeconds, "默认应为 0（不超时），保持既有行为。");

            vm.GitTimeoutSeconds = 120;
            Assert.AreEqual(120, vm.GitTimeoutSeconds);
            Assert.AreEqual(120,
                new ProjectConfigService(vm.CurrentWorkspace!.Directory).LoadSettings().GitTimeoutSeconds,
                "设置应持久化到当前工作区的 settings.json。");

            vm.GitTimeoutSeconds = -5;
            Assert.AreEqual(0, vm.GitTimeoutSeconds, "负数应夹紧到 0（不超时）。");

            vm.GitTimeoutSeconds = 99_999;
            Assert.AreEqual(3600, vm.GitTimeoutSeconds, "上限为 3600 秒。");
        }
        finally
        {
            TryDelete(root);
            TryDelete(legacy);
        }
    }

    [TestMethod]
    public void GitTimeout_IsLoadedFromWorkspaceSettings()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        try
        {
            var workspace = new WorkspaceService(root, legacy).ResolveStartupWorkspace();
            new ProjectConfigService(workspace.Directory).SaveSettings(
                new RepoForge.Models.AppSettings { GitTimeoutSeconds = 240 });

            using var vm = new MainViewModel(new WorkspaceService(root, legacy));

            Assert.AreEqual(240, vm.GitTimeoutSeconds, "启动时应从当前工作区恢复超时设置。");
        }
        finally
        {
            TryDelete(root);
            TryDelete(legacy);
        }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
    }
}
