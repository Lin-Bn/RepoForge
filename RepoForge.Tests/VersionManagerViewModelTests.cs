using System.IO;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// 审计发现的零覆盖区域：版本页批量 Apply 的 Save→Commit→Tag→Push 顺序、
/// 非 git 仓库、取消后不再打 tag、异常不逃出 async void、确认框取消。
/// 通过 <see cref="IGitService"/> 注入记录调用顺序的假实现，不碰真实 git。
/// </summary>
[TestClass]
public class VersionManagerViewModelTests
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

    private (RepoVersionInfo Info, string FilePath) NewRepo(bool isGit = true)
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);

        var file = Path.Combine(dir, "version.h");
        File.WriteAllText(file, "inline { return \"1.2.3\"; }");

        return (new RepoVersionInfo
        {
            RepoRoot = dir,
            IsGitRepo = isGit,
            TemplatePath = file,
            VersionFilePath = file,
            Major = 2, Minor = 2, Patch = 3
        }, file);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) Assert.Fail(message);
            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    private sealed class FakeGitService : IGitService
    {
        public List<string> Calls { get; } = [];
        public GitCommitResult CommitResult = GitCommitResult.Committed;
        public bool TagResult = true;
        public bool PushCommitsResult = true;
        public bool PushTagResult = true;
        public Action? DuringCommit;
        public Exception? CommitException;

        public Task<GitCommitResult> CommitAsync(string repoRoot, string filePath, string message,
            Action<string> onOutput, CancellationToken cancellationToken = default,
            int timeoutSeconds = GitService.DefaultWriteTimeoutSeconds)
        {
            Calls.Add("Commit");
            DuringCommit?.Invoke();
            if (CommitException != null) throw CommitException;
            return Task.FromResult(CommitResult);
        }

        public Task<bool> CreateTagAsync(string repoRoot, string tagName, string? message,
            Action<string> onOutput, CancellationToken cancellationToken = default,
            int timeoutSeconds = GitService.DefaultWriteTimeoutSeconds)
        {
            Calls.Add("CreateTag");
            return Task.FromResult(TagResult);
        }

        public Task<bool> PushCommitsAsync(string repoRoot, Action<string> onOutput,
            CancellationToken cancellationToken = default,
            int timeoutSeconds = GitService.DefaultWriteTimeoutSeconds)
        {
            Calls.Add("PushCommits");
            return Task.FromResult(PushCommitsResult);
        }

        public Task<bool> PushTagAsync(string repoRoot, string? tagName, Action<string> onOutput,
            CancellationToken cancellationToken = default,
            int timeoutSeconds = GitService.DefaultWriteTimeoutSeconds)
        {
            Calls.Add("PushTag");
            return Task.FromResult(PushTagResult);
        }
    }

    [TestMethod]
    public async Task Apply_DefaultOrder_IsSaveThenCommitTagPush()
    {
        var (info, file) = NewRepo();
        var git = new FakeGitService();
        var vm = new VersionManagerViewModel([info], git) { ConfirmApply = (_, _) => true };

        vm.ApplySelectedCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsRunning, "Apply 未在 5s 内结束。");

        CollectionAssert.AreEqual(
            new[] { "Commit", "CreateTag", "PushCommits", "PushTag" },
            git.Calls,
            "默认勾选下顺序必须是 Commit → CreateTag → PushCommits → PushTag。");
        StringAssert.Contains(File.ReadAllText(file), "2.2.3",
            "Apply 必须先写版本文件再提交（否则提交的是旧版本号）。");
    }

    [TestMethod]
    public async Task Apply_DoSaveFalse_LeavesVersionFileUntouched()
    {
        var (info, file) = NewRepo();
        var git = new FakeGitService();
        var vm = new VersionManagerViewModel([info], git)
        {
            ConfirmApply = (_, _) => true,
            DoSave = false
        };

        vm.ApplySelectedCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsRunning, "Apply 未在 5s 内结束。");

        StringAssert.Contains(File.ReadAllText(file), "1.2.3",
            "取消 Save 后不应改写版本文件。");
        CollectionAssert.AreEqual(new[] { "Commit", "CreateTag", "PushCommits", "PushTag" }, git.Calls);
    }

    [TestMethod]
    public async Task Apply_NonGitRepo_SkipsAllGitCalls()
    {
        var (info, _) = NewRepo(isGit: false);
        var git = new FakeGitService();
        var vm = new VersionManagerViewModel([info], git) { ConfirmApply = (_, _) => true };

        vm.ApplySelectedCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsRunning, "Apply 未在 5s 内结束。");

        Assert.AreEqual(0, git.Calls.Count, "非 git 仓库不应调用任何 git 命令。");
        Assert.IsTrue(vm.OutputLines.Any(l => l.Contains("Not a git repository")),
            "输出应说明 git 操作被跳过。");
    }

    [TestMethod]
    public async Task Apply_CancelledDuringCommit_DoesNotCreateTag()
    {
        var (info, _) = NewRepo();
        var git = new FakeGitService();
        VersionManagerViewModel? vm = null;
        // 提交过程中取消：Commit 之后、CreateTag 之前必须停下
        git.DuringCommit = () => vm!.CancelCommand.Execute(null);
        vm = new VersionManagerViewModel([info], git) { ConfirmApply = (_, _) => true };

        vm.ApplySelectedCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsRunning, "取消后 Apply 未在 5s 内结束。");

        CollectionAssert.AreEqual(new[] { "Commit" }, git.Calls,
            "取消后不应继续创建 tag 或 push。");
        Assert.IsTrue(vm.OutputLines.Any(l => l.Contains("Cancelled")),
            "取消后应输出 Cancelled，而不是 Done。");
    }

    [TestMethod]
    public async Task Apply_GitThrows_DoesNotEscapeAndResetsIsRunning()
    {
        var (info, _) = NewRepo();
        var git = new FakeGitService { CommitException = new InvalidOperationException("boom") };
        var vm = new VersionManagerViewModel([info], git) { ConfirmApply = (_, _) => true };

        vm.ApplySelectedCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsRunning, "异常后 Apply 未在 5s 内结束。");

        Assert.IsFalse(vm.IsRunning, "异常后必须复位 IsRunning（否则所有按钮永久禁用）。");
        Assert.IsTrue(vm.OutputLines.Any(l => l.Contains("Operation failed: boom")),
            "异常应写入输出面板，而不是从 async void 命令里逃出去。");
    }

    [TestMethod]
    public async Task Apply_NothingToCommit_DoesNotClaimCommitted()
    {
        var (info, _) = NewRepo();
        var git = new FakeGitService { CommitResult = GitCommitResult.NothingToCommit };
        var vm = new VersionManagerViewModel([info], git) { ConfirmApply = (_, _) => true };

        vm.ApplySelectedCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsRunning, "Apply 未在 5s 内结束。");

        Assert.IsTrue(vm.OutputLines.Any(l => l.Contains("Nothing to commit")),
            "没有可提交内容时应明确说 Nothing to commit。");
        Assert.IsFalse(vm.OutputLines.Any(l => l.Contains("✔ Committed")),
            "没有产生提交时不能再显示 “✔ Committed.”（P2-7）。");
    }

    [TestMethod]
    public async Task Apply_ConfirmReturnsFalse_DoesNothing()
    {
        var (info, _) = NewRepo();
        var git = new FakeGitService();
        var vm = new VersionManagerViewModel([info], git) { ConfirmApply = (_, _) => false };

        vm.ApplySelectedCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsRunning, "确认取消后 Apply 不应进入运行态。");

        Assert.AreEqual(0, git.Calls.Count, "确认框返回 false 时不应执行任何 git 操作。");
    }
}
