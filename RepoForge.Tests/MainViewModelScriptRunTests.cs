using System.IO;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// MainViewModel 编排层的端到端用例：此前它只有几个静态方法被测，
/// 这里用「临时工作区 + 只跑脚本的项目」验证：
/// <list type="bullet">
///   <item>确认回调能拿到待执行脚本（A1 修复的承诺）；</item>
///   <item>脚本真正被执行、结果回写到 <c>ProjectItem.BuildStatus</c>；</item>
///   <item>运行历史按工作区落盘（Append → Dispose Flush）。</item>
/// </list>
/// 不启动 MSBuild、不访问网络、不碰真实 %LocalAppData%。
/// </summary>
[TestClass]
public class MainViewModelScriptRunTests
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

    /// <summary>写一个只跑脚本的项目到默认工作区；返回（根目录、项目文件、标记文件）。</summary>
    private (string Root, string ProjectFile, string MarkerFile, string ScriptFile) PrepareScriptOnlyProject(
        string root, string scriptBody)
    {
        var projectFile = Path.Combine(root, "Demo.csproj");
        File.WriteAllText(projectFile, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var scriptFile = Path.Combine(root, "after.cmd");
        File.WriteAllText(scriptFile, scriptBody);

        var workspace = new WorkspaceService(root, Path.Combine(root, "legacy"))
            .ResolveStartupWorkspace();
        new ProjectConfigService(workspace.Directory).Save(new ProjectConfig
        {
            Projects =
            [
                new ProjectEntry
                {
                    Name = "Demo",
                    FilePath = projectFile,
                    IsSelected = true,
                    DoBuild = false,
                    DoRebuild = false,
                    SelectedConfiguration = "Debug|Any CPU",
                    Scripts =
                    [
                        new ScriptEntry
                        {
                            Name = "after",
                            ScriptPath = scriptFile,
                            RunAfterBuild = true
                        }
                    ]
                }
            ]
        });

        return (root, projectFile, Path.Combine(root, "marker.txt"), scriptFile);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 15_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
                Assert.Fail(message);
            await Task.Delay(25).ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task BuildCommand_ScriptOnlyProject_RunsScriptAndPersistsHistory()
    {
        var root = NewTempDir();
        var (_, _, marker, _) = PrepareScriptOnlyProject(root,
            "@echo off\r\necho script-ran> marker.txt\r\nexit /b 0\r\n");

        using var vm = new MainViewModel(new WorkspaceService(root, Path.Combine(root, "legacy")));
        var confirmed = false;
        vm.ConfirmBeforeRun = true;
        vm.ConfirmOperation = args =>
        {
            confirmed = true;
            // A1：确认框必须把待执行脚本列出来（此前列了却从不执行）
            Assert.IsTrue(args.Rows.Any(r => r.Column3 != "—"),
                "确认框应显示该项目要执行的脚本。");
            return true;
        };

        Assert.AreEqual(1, vm.Projects.Count);
        vm.BuildCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsBuilding, "BuildCommand 未在 15s 内结束。");

        Assert.IsTrue(confirmed, "构建前应弹出确认（由 ConfirmOperation 提供）。");
        Assert.IsTrue(File.Exists(marker), "只跑脚本的项目：脚本必须真正执行（A1 的核心承诺）。");
        Assert.AreEqual(BuildStatus.Success, vm.Projects[0].BuildStatus,
            "脚本成功应通过 OnProjectStatus 回写为 Success。");
        Assert.IsTrue(vm.IsToastVisible, "运行结束后应给出完成提示。");
        StringAssert.Contains(vm.ToastMessage ?? string.Empty, "完成", "提示应包含运行完成信息。");
        Assert.AreEqual(NextActionState.Success, vm.NextAction,
            "成功运行后「下一步」卡片应进入完成态。");

        // Dispose 会 Flush 防抖中的运行历史；随后从磁盘确认记录按工作区落盘
        var historyPath = vm.CurrentWorkspace!.RunHistoryPath;
        vm.Dispose();

        Assert.IsTrue(File.Exists(historyPath), "运行历史应写入当前工作区目录。");
        var json = File.ReadAllText(historyPath);
        StringAssert.Contains(json, "Script Run", "历史应记录本次为 Script Run。");
        StringAssert.Contains(json, "Success", "历史状态应为 Success。");
    }

    [TestMethod]
    public async Task BuildCommand_FailingScript_MarksProjectFailed()
    {
        var root = NewTempDir();
        PrepareScriptOnlyProject(root, "@echo off\r\nexit /b 1\r\n");

        using var vm = new MainViewModel(new WorkspaceService(root, Path.Combine(root, "legacy")));
        vm.ConfirmOperation = _ => true;
        Assert.IsFalse(vm.ConfirmBeforeRun, "默认不应每次运行都弹确认。");

        vm.BuildCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsBuilding, "BuildCommand 未在 15s 内结束。");

        Assert.AreEqual(BuildStatus.Failed, vm.Projects[0].BuildStatus,
            "脚本非零退出码应回写为 Failed。");
        Assert.AreEqual(NextActionState.Failed, vm.NextAction,
            "失败运行后「下一步」卡片应进入失败态。");
        Assert.IsTrue(vm.IsBottomPanelExpanded, "失败后应自动展开问题/日志面板。");
        Assert.AreEqual("查看问题", vm.NextActionPrimaryText);
        Assert.IsTrue(vm.Problems.Count > 0, "失败输出应进入「问题」列表。");
        vm.ClearProblemsCommand.Execute(null);
        Assert.AreEqual(0, vm.Problems.Count, "清空问题后列表应复位。");
    }

    [TestMethod]
    public async Task BuildCommand_DuplicateProjectNames_RunsBothWithoutCrashing()
    {
        var root = NewTempDir();
        var aDir = Path.Combine(root, "a");
        var bDir = Path.Combine(root, "b");
        Directory.CreateDirectory(aDir);
        Directory.CreateDirectory(bDir);

        var appA = Path.Combine(aDir, "App.csproj");
        var appB = Path.Combine(bDir, "App.csproj");
        File.WriteAllText(appA, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(appB, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var scriptA = Path.Combine(aDir, "a.cmd");
        var scriptB = Path.Combine(bDir, "b.cmd");
        File.WriteAllText(scriptA, "@echo off\r\necho a> marker-a.txt\r\nexit /b 0\r\n");
        File.WriteAllText(scriptB, "@echo off\r\necho b> marker-b.txt\r\nexit /b 0\r\n");

        var workspace = new WorkspaceService(root, Path.Combine(root, "legacy")).ResolveStartupWorkspace();
        new ProjectConfigService(workspace.Directory).Save(new ProjectConfig
        {
            Projects =
            [
                new ProjectEntry
                {
                    Name = "Demo", FilePath = appA, IsSelected = true,
                    DoBuild = false, DoRebuild = false,
                    Scripts = [new ScriptEntry { Name = "a", ScriptPath = scriptA, RunAfterBuild = true }]
                },
                new ProjectEntry
                {
                    Name = "Demo", FilePath = appB, IsSelected = true,
                    DoBuild = false, DoRebuild = false,
                    Scripts = [new ScriptEntry { Name = "b", ScriptPath = scriptB, RunAfterBuild = true }]
                }
            ]
        });

        using var vm = new MainViewModel(new WorkspaceService(root, Path.Combine(root, "legacy")));
        vm.ConfirmOperation = _ => true;

        Assert.AreEqual(2, vm.Projects.Count);
        vm.BuildCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsBuilding, "同名工程场景下 BuildCommand 未在 15s 内结束。");

        Assert.IsTrue(File.Exists(Path.Combine(aDir, "marker-a.txt")), "第一个同名工程的脚本应执行。");
        Assert.IsTrue(File.Exists(Path.Combine(bDir, "marker-b.txt")), "第二个同名工程的脚本也应执行。");
        Assert.IsTrue(vm.Projects.All(p => p.BuildStatus == BuildStatus.Success),
            "两个同名工程都应回写 Success，而不是抛“已添加相同键”的异常。");
    }
}
