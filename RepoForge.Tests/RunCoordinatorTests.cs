using System.IO;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// <see cref="RunCoordinator"/> 的生命周期契约：成功 / 失败 / 取消 / 异常都保证清理，
/// 一次只允许一个运行，重复 Cancel 与 Dispose 安全，连续运行不泄漏旧 CTS。
/// 末尾附一条 <see cref="MainViewModel"/> 取消回归，锁住三条路径接入协调器后的现有行为。
/// </summary>
[TestClass]
public class RunCoordinatorTests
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

    // ── 基础生命周期 ────────────────────────────────────────────────────────

    [TestMethod]
    public async Task RunAsync_Success_ExposesRunningStateThenCleansUp()
    {
        using var coordinator = new RunCoordinator();
        var events = new List<string>();
        coordinator.Started = kind => events.Add($"started:{kind}");
        coordinator.Finished = kind => events.Add($"finished:{kind}");

        Assert.IsFalse(coordinator.IsRunning);
        Assert.IsFalse(coordinator.HasStatus);

        var result = await coordinator.RunAsync(RunKind.Build, "正在构建", _ =>
        {
            events.Add("execute");
            Assert.IsTrue(coordinator.IsRunning, "执行期间应处于运行态。");
            Assert.IsTrue(coordinator.HasStatus, "执行期间应显示状态条。");
            StringAssert.Contains(coordinator.StatusText, "正在构建");
            return Task.FromResult(true);
        });

        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(result.Failed);
        Assert.IsFalse(result.Cancelled);
        CollectionAssert.AreEqual(
            new[] { "started:Build", "execute", "finished:Build" }, events,
            "开始 → 执行 → 结束的回调顺序不应改变。");

        Assert.IsFalse(coordinator.IsRunning, "结束后运行标志应复位。");
        Assert.IsFalse(coordinator.HasStatus, "结束后状态条应清空。");
        Assert.AreEqual(string.Empty, coordinator.StatusText);
        Assert.IsNull(coordinator.CurrentSource, "结束后 CTS 应释放并置空。");
    }

    [TestMethod]
    public async Task RunAsync_ExecutorReturnsFalse_ReportsFailedButCleansUp()
    {
        using var coordinator = new RunCoordinator();
        var finished = 0;
        coordinator.Finished = _ => finished++;

        var result = await coordinator.RunAsync(RunKind.Git, "正在同步 Git Pull", _ => Task.FromResult(false));

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.Failed);
        Assert.IsFalse(result.Cancelled);
        Assert.AreEqual(1, finished);
        Assert.IsFalse(coordinator.IsRunning);
        Assert.IsNull(coordinator.CurrentSource);
    }

    [TestMethod]
    public async Task RunAsync_ExecutorThrows_CleansUpThenPropagates()
    {
        using var coordinator = new RunCoordinator();
        var finished = 0;
        coordinator.Finished = _ => finished++;

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            coordinator.RunAsync(RunKind.Build, "正在构建",
                _ => throw new InvalidOperationException("boom")));

        Assert.IsFalse(coordinator.IsRunning, "异常后运行标志必须复位。");
        Assert.IsFalse(coordinator.HasStatus, "异常后状态条必须清空。");
        Assert.IsNull(coordinator.CurrentSource, "异常后 CTS 必须释放并置空。");
        Assert.AreEqual(1, finished, "异常也必须触发结束回调（宿主据此复位 UI）。");

        coordinator.Cancel();   // 已结束：安全地什么都不做
    }

    // ── 取消 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Cancel_DuringRun_ReturnsCancelledAndRepeatedCancelIsSafe()
    {
        using var coordinator = new RunCoordinator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;

        var run = coordinator.RunAsync(RunKind.Build, "正在构建", async ct =>
        {
            token = ct;
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return true;
        });

        await started.Task;
        Assert.IsTrue(coordinator.IsRunning);

        coordinator.Cancel();
        coordinator.Cancel();   // 重复取消不应抛异常

        var result = await run;
        Assert.IsTrue(result.Cancelled);
        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(token.IsCancellationRequested);
        Assert.IsFalse(coordinator.IsRunning);
        Assert.IsNull(coordinator.CurrentSource);

        coordinator.Cancel();   // 已结束：仍然安全
    }

    [TestMethod]
    public async Task RunAsync_ExecutorThrowsCancellation_IsReportedAsCancelled()
    {
        using var coordinator = new RunCoordinator();

        var result = await coordinator.RunAsync(RunKind.Template, "正在运行模板", ct =>
        {
            coordinator.Cancel();
            throw new OperationCanceledException(ct);
        });

        Assert.IsTrue(result.Cancelled);
        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(coordinator.IsRunning);
        Assert.IsFalse(coordinator.HasStatus);
    }

    // ── Dispose ─────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Dispose_DuringRun_CancelsTokenAndCleansUp()
    {
        var coordinator = new RunCoordinator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;

        var run = coordinator.RunAsync(RunKind.Git, "正在同步 Git Fetch", async ct =>
        {
            token = ct;
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return true;
        });

        await started.Task;
        Assert.IsTrue(coordinator.IsRunning);

        coordinator.Dispose();
        Assert.IsFalse(coordinator.IsRunning, "Dispose 后应立即退出运行态。");
        Assert.IsFalse(coordinator.HasStatus);
        Assert.AreEqual(string.Empty, coordinator.StatusText);

        var result = await run;
        Assert.IsTrue(result.Cancelled);
        Assert.IsTrue(token.IsCancellationRequested, "Dispose 必须取消在途令牌。");
        Assert.IsNull(coordinator.CurrentSource);

        coordinator.Dispose();   // 幂等
        coordinator.Cancel();    // 已释放：安全
    }

    [TestMethod]
    public async Task RunAsync_AfterDispose_ThrowsObjectDisposed()
    {
        var coordinator = new RunCoordinator();
        coordinator.Dispose();

        await Assert.ThrowsExceptionAsync<ObjectDisposedException>(() =>
            coordinator.RunAsync(RunKind.Build, "正在构建", _ => Task.FromResult(true)));
    }

    // ── 连续运行 / 单运行约束 ───────────────────────────────────────────────

    [TestMethod]
    public async Task RunAsync_ConsecutiveRuns_DisposePreviousTokenSource()
    {
        using var coordinator = new RunCoordinator();
        var sources = new List<CancellationTokenSource?>();

        for (var i = 0; i < 2; i++)
        {
            var result = await coordinator.RunAsync(RunKind.Build, "正在构建", _ =>
            {
                sources.Add(coordinator.CurrentSource);
                return Task.FromResult(true);
            });
            Assert.IsTrue(result.Succeeded);
        }

        Assert.AreEqual(2, sources.Count);
        Assert.IsNotNull(sources[0]);
        Assert.IsNotNull(sources[1]);
        Assert.AreNotSame(sources[0], sources[1], "第二次运行必须使用新的 CTS。");
        Assert.IsTrue(sources[0]!.IsCancellationRequested, "旧 CTS 在结束时必须已取消。");
        Assert.IsTrue(sources[1]!.IsCancellationRequested);
        // 访问已释放 CTS 的 Token 会抛 ObjectDisposedException：证明旧 token 被释放而非泄漏
        Assert.ThrowsException<ObjectDisposedException>(() => _ = sources[0]!.Token);
        Assert.ThrowsException<ObjectDisposedException>(() => _ = sources[1]!.Token);
    }

    [TestMethod]
    public async Task RunAsync_WhileAlreadyRunning_Throws()
    {
        using var coordinator = new RunCoordinator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = coordinator.RunAsync(RunKind.Build, "正在构建", async ct =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return true;
        });

        await started.Task;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            coordinator.RunAsync(RunKind.Git, "正在同步 Git Pull", _ => Task.FromResult(true)));

        coordinator.Cancel();
        var result = await run;
        Assert.IsTrue(result.Cancelled);
    }

    // ── MainViewModel 接入回归 ──────────────────────────────────────────────

    [TestMethod]
    public async Task MainViewModel_CancelBuild_ClearsRunStatusAndRecordsCancelledHistory()
    {
        var root = NewTempDir();
        var projectFile = Path.Combine(root, "Demo.csproj");
        File.WriteAllText(projectFile, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        // 用长 ping 制造一个可稳定取消的脚本
        var scriptFile = Path.Combine(root, "slow.cmd");
        File.WriteAllText(scriptFile,
            "@echo off\r\nping -n 60 127.0.0.1 >nul\r\nexit /b 0\r\n");

        var workspace = new WorkspaceService(root, Path.Combine(root, "legacy")).ResolveStartupWorkspace();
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
                        new ScriptEntry { Name = "slow", ScriptPath = scriptFile, RunAfterBuild = true }
                    ]
                }
            ]
        });

        using var vm = new MainViewModel(new WorkspaceService(root, Path.Combine(root, "legacy")));
        vm.BuildCommand.Execute(null);

        await WaitUntilAsync(() => vm.IsBuilding, "运行应在 15s 内开始。");
        Assert.IsTrue(vm.IsRunStatusVisible, "运行中应显示状态条。");
        StringAssert.Contains(vm.RunStatusText, "正在构建");

        await WaitUntilAsync(
            () => vm.OutputLines.Any(l => l.Text.Contains("Running 'slow'")),
            "慢脚本应已在运行。");

        vm.CancelBuildCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsBuilding, "取消后运行应在 15s 内结束。");

        Assert.IsFalse(vm.IsRunStatusVisible, "结束后状态条应隐藏。");
        Assert.AreEqual(string.Empty, vm.RunStatusText);
        Assert.IsTrue(vm.OutputLines.Any(l => l.Text.Contains("cancelled")),
            "取消的运行必须在输出里明确标记 cancelled。");
        StringAssert.Contains(vm.ToastMessage ?? string.Empty, "取消",
            "取消后 Toast 应提示已取消。");

        var historyPath = vm.CurrentWorkspace!.RunHistoryPath;
        vm.Dispose();

        Assert.IsTrue(File.Exists(historyPath), "运行历史应写入当前工作区目录。");
        StringAssert.Contains(File.ReadAllText(historyPath), "Cancelled",
            "取消的运行历史必须标记为 Cancelled。");
    }
}
