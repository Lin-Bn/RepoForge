using System.IO;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>主窗口构建超时：默认 0（不超时）、可配置、按工作区持久化并传入 MSBuild 配置。</summary>
[TestClass]
public class BuildTimeoutSettingTests
{
    [TestMethod]
    public void BuildTimeout_DefaultsToZero_AndClampsPersists()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        try
        {
            using var vm = new MainViewModel(new WorkspaceService(root, legacy));
            Assert.AreEqual(0, vm.BuildTimeoutSeconds, "默认应为 0（不超时），避免长时间构建被 300s 误杀。");

            vm.BuildTimeoutSeconds = 600;
            Assert.AreEqual(600, vm.BuildTimeoutSeconds);
            Assert.AreEqual(600,
                new ProjectConfigService(vm.CurrentWorkspace!.Directory).LoadSettings().BuildTimeoutSeconds,
                "设置应持久化到当前工作区的 settings.json。");

            vm.BuildTimeoutSeconds = -5;
            Assert.AreEqual(0, vm.BuildTimeoutSeconds, "负数应夹紧到 0（不超时）。");

            vm.BuildTimeoutSeconds = 99_999;
            Assert.AreEqual(3600, vm.BuildTimeoutSeconds, "上限为 3600 秒。");
        }
        finally
        {
            TryDelete(root);
            TryDelete(legacy);
        }
    }

    [TestMethod]
    public void BuildTimeout_IsLoadedAndPassedToMsBuildConfig()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        try
        {
            var workspace = new WorkspaceService(root, legacy).ResolveStartupWorkspace();
            new ProjectConfigService(workspace.Directory).SaveSettings(
                new AppSettings { BuildTimeoutSeconds = 900 });

            using var vm = new MainViewModel(new WorkspaceService(root, legacy));
            Assert.AreEqual(900, vm.BuildTimeoutSeconds, "启动时应从当前工作区恢复构建超时。");

            var project = new ProjectItem
            {
                Name = "Demo",
                FilePath = Path.Combine(root, "Demo.csproj"),
                SelectedConfiguration = "Debug|Any CPU"
            };
            Assert.AreEqual(900, vm.BuildConfigFor(project).TimeoutSeconds,
                "主窗口构建应把超时设置传给 MSBuild 配置（0 = 不超时）。");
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
