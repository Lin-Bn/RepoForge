using System.Threading;
using RepoForge.ViewModels;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 覆盖 <see cref="AsyncRelayCommand"/> 的重入保护与 CanExecute 语义，
/// 并锁定「PipelineWindow 的 ExecuteCommand 必须走 AsyncRelayCommand」这一约定。
/// </summary>
[TestClass]
public class AsyncRelayCommandTests
{
    // ── 重入保护 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void Execute_WhilePreviousRunInFlight_RunsOnlyOnce()
    {
        var gate = new TaskCompletionSource();
        int runs = 0;
        var cmd = new AsyncRelayCommand(async () =>
        {
            runs++;
            await gate.Task;
        });

        // 连点三次：async 委托在第一个 await 之前同步执行，因此 runs 必须立刻变为 1
        cmd.Execute(null);
        Assert.AreEqual(1, runs, "首次执行未同步进入委托体。");

        cmd.Execute(null);
        cmd.Execute(null);
        Assert.AreEqual(1, runs, "命令在执行期间被重入——连点会并发跑同一条流水线。");

        gate.SetResult();
    }

    [TestMethod]
    public void CanExecute_FalseWhileRunning_TrueAfterCompletion()
    {
        var gate = new TaskCompletionSource();
        var cmd = new AsyncRelayCommand(() => gate.Task);

        Assert.IsTrue(cmd.CanExecute(null), "初始应可点击。");

        cmd.Execute(null);
        Assert.IsFalse(cmd.CanExecute(null), "执行期间按钮应不可点击。");

        gate.SetResult();
        Assert.IsTrue(SpinWait.SpinUntil(() => cmd.CanExecute(null), TimeSpan.FromSeconds(5)),
            "执行完成后应恢复可点击（否则按钮会永久灰掉）。");
    }

    [TestMethod]
    public void Execute_AfterCompletion_CanRunAgain()
    {
        int runs = 0;
        var cmd = new AsyncRelayCommand(() => { runs++; return Task.CompletedTask; });

        cmd.Execute(null);
        Assert.IsTrue(SpinWait.SpinUntil(() => cmd.CanExecute(null), TimeSpan.FromSeconds(5)),
            "同步完成的命令应立刻恢复可点击。");

        cmd.Execute(null);
        Assert.AreEqual(2, runs, "第二次点击未执行——命令只允许跑一次。");
    }

    // ── 外部 CanExecute 谓词 ────────────────────────────────────────────────

    [TestMethod]
    public void CanExecute_HonorsExternalPredicate()
    {
        bool allowed = false;
        var cmd = new AsyncRelayCommand(() => Task.CompletedTask, () => allowed);

        Assert.IsFalse(cmd.CanExecute(null));
        allowed = true;
        Assert.IsTrue(cmd.CanExecute(null));
    }

    [TestMethod]
    public void Execute_WhenExternalPredicateBlocks_DoesNotRun()
    {
        int runs = 0;
        var cmd = new AsyncRelayCommand(
            () => { runs++; return Task.CompletedTask; },
            () => false);

        cmd.Execute(null);
        Assert.AreEqual(0, runs, "CanExecute 为 false 时仍执行了委托。");
    }

    // ── 约定：PipelineWindow 使用 AsyncRelayCommand ─────────────────────────

    [TestMethod]
    public void PipelineViewModel_ExecuteCommand_IsAsyncRelayCommand()
    {
        var vm = new PipelineWindowViewModel();

        Assert.IsTrue(vm.ExecuteCommand is AsyncRelayCommand,
            "ExecuteCommand 必须是 AsyncRelayCommand（重入保护 + 正确 await），" +
            "不能再用 RelayCommand(async () => await …) 这种 async void 包装。");
    }
}
