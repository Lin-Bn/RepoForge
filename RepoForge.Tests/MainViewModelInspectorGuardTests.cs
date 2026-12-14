using System.IO;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>Inspector 脏保护：切工作区/关窗口前拒绝或确认放弃。</summary>
[TestClass]
public class MainViewModelInspectorGuardTests
{
    [TestMethod]
    public void DirtyInspector_BlocksWorkspaceSwitchAndClose_UntilDiscarded()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        try
        {
            var service = new WorkspaceService(root, legacy);
            var vm = new MainViewModel(service);
            var project = new ProjectItem
            {
                Name = "Demo",
                FilePath = Path.Combine(root, "Demo.csproj")
            };
            vm.Projects.Add(project);
            vm.SelectedProject = project;
            vm.IsProjectInspectorOpen = true;

            Assert.IsNotNull(vm.InspectorEditor);
            vm.InspectorEditor!.SelectedConfiguration = "Release|Any CPU";
            Assert.IsTrue(vm.InspectorEditor.IsDirty, "修改配置后编辑器应处于脏状态。");

            vm.ConfirmInspectorDiscard = () => false;
            var other = service.Create("Other");
            Assert.IsFalse(vm.TrySwitchWorkspace(other),
                "拒绝放弃时不应切换工作区。");
            Assert.IsFalse(vm.TryCloseProjectInspector(),
                "拒绝放弃时不应关闭 Inspector。");
            Assert.IsNotNull(vm.InspectorEditor, "未确认放弃时编辑会话必须保留。");

            vm.ConfirmInspectorDiscard = () => true;
            Assert.IsTrue(vm.TryCloseProjectInspector());
            Assert.IsFalse(vm.IsProjectInspectorOpen);
        }
        finally
        {
            Cleanup(root, legacy);
        }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(params string[] dirs)
    {
        foreach (var dir in dirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
