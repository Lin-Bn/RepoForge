using System.IO;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// 发布向导的核心约束：
/// 预览不写盘、不碰 git；Start 只做 Save/Commit/Tag；
/// Push 必须等用户确认后才执行，且跳过 Push 不修改远端。
/// </summary>
[TestClass]
public class ReleaseWizardViewModelTests
{
    private readonly List<string> _tempDirs = [];

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
        _tempDirs.Clear();
    }

    private (RepoVersionInfo Info, string FilePath) NewRepo(bool isGit = true)
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        var file = Path.Combine(dir, "version.h");
        File.WriteAllText(file, "inline QString version() { return \"1.0.0\"; }");
        return (new RepoVersionInfo
        {
            RepoRoot = dir,
            IsGitRepo = isGit,
            TemplatePath = file,
            VersionFilePath = file,
            Major = 2,
            Minor = 3,
            Patch = 4
        }, file);
    }

    private sealed class FakeGit : IGitService
    {
        public List<string> Calls { get; } = [];
        public bool CommitResult = true;
        public bool TagResult = true;
        public bool PushCommitsResult = true;
        public bool PushTagResult = true;

        public Task<GitCommitResult> CommitAsync(string repoRoot, string filePath, string message,
            Action<string> onOutput, CancellationToken cancellationToken = default, int timeoutSeconds = 300)
        {
            Calls.Add("Commit");
            return Task.FromResult(CommitResult ? GitCommitResult.Committed : GitCommitResult.Failed);
        }

        public Task<bool> CreateTagAsync(string repoRoot, string tagName, string? message,
            Action<string> onOutput, CancellationToken cancellationToken = default, int timeoutSeconds = 300)
        {
            Calls.Add("Tag");
            return Task.FromResult(TagResult);
        }

        public Task<bool> PushCommitsAsync(string repoRoot, Action<string> onOutput,
            CancellationToken cancellationToken = default, int timeoutSeconds = 300)
        {
            Calls.Add("PushCommits");
            return Task.FromResult(PushCommitsResult);
        }

        public Task<bool> PushTagAsync(string repoRoot, string? tagName, Action<string> onOutput,
            CancellationToken cancellationToken = default, int timeoutSeconds = 300)
        {
            Calls.Add("PushTag");
            return Task.FromResult(PushTagResult);
        }
    }

    private static ReleaseOptions AllOps => new(Save: true, Commit: true, Tag: true, Push: true);

    [TestMethod]
    public void Preview_DoesNotWriteOrCallGit()
    {
        var (info, file) = NewRepo();
        var git = new FakeGit();
        var vm = new ReleaseWizardViewModel([info], AllOps, git);

        Assert.AreEqual(ReleaseStep.Preview, vm.Step);
        Assert.AreEqual("inline QString version() { return \"1.0.0\"; }", File.ReadAllText(file));
        Assert.AreEqual(0, git.Calls.Count);
        StringAssert.Contains(vm.PreviewSummary, "保存版本文件");
        StringAssert.Contains(vm.PreviewSummary, "推送（最后确认）");
    }

    [TestMethod]
    public async Task Start_DoesNotPush_ThenConfirmationPushes()
    {
        var (info, file) = NewRepo();
        var git = new FakeGit();
        var vm = new ReleaseWizardViewModel([info], AllOps, git);

        await vm.StartAsync();

        Assert.AreEqual(ReleaseStep.PushConfirm, vm.Step);
        CollectionAssert.AreEqual(new[] { "Commit", "Tag" }, git.Calls);
        StringAssert.Contains(File.ReadAllText(file), "2.3.4");
        Assert.IsFalse(vm.CanConfirmPush, "未勾选确认时不得推送。");

        vm.PushConfirmed = true;
        Assert.IsTrue(vm.CanConfirmPush);
        await vm.ConfirmPushAsync();

        Assert.AreEqual(ReleaseStep.Done, vm.Step);
        CollectionAssert.AreEqual(new[] { "Commit", "Tag", "PushCommits", "PushTag" }, git.Calls);
        Assert.IsTrue(vm.HasPushResults);
        StringAssert.Contains(vm.DoneSummary, "已执行推送");
    }

    [TestMethod]
    public async Task SkipPush_LeavesRemoteUntouched()
    {
        var (info, _) = NewRepo();
        var git = new FakeGit();
        var vm = new ReleaseWizardViewModel([info], AllOps, git);

        await vm.StartAsync();
        vm.SkipPush();

        Assert.AreEqual(ReleaseStep.Done, vm.Step);
        CollectionAssert.AreEqual(new[] { "Commit", "Tag" }, git.Calls);
        StringAssert.Contains(vm.DoneSummary, "已跳过推送");
    }

    [TestMethod]
    public async Task PushDisabled_GoesStraightToDone()
    {
        var (info, _) = NewRepo();
        var git = new FakeGit();
        var vm = new ReleaseWizardViewModel([info], new ReleaseOptions(true, true, true, false), git);

        await vm.StartAsync();

        Assert.AreEqual(ReleaseStep.Done, vm.Step);
        CollectionAssert.DoesNotContain(git.Calls, "PushCommits");
        CollectionAssert.DoesNotContain(git.Calls, "PushTag");
    }

    [TestMethod]
    public async Task NonGitRepo_SavesButSkipsCommitTagPush()
    {
        var (info, file) = NewRepo(isGit: false);
        var git = new FakeGit();
        var vm = new ReleaseWizardViewModel([info], AllOps, git);

        await vm.StartAsync();

        Assert.AreEqual(ReleaseStep.Done, vm.Step);
        StringAssert.Contains(File.ReadAllText(file), "2.3.4");
        Assert.AreEqual(0, git.Calls.Count);
        Assert.AreEqual(ReleaseItemState.Skipped, vm.Items[0].State);
    }

    [TestMethod]
    public async Task SaveFailure_MarksFailed_AndNeverTags()
    {
        var (info, file) = NewRepo();
        File.WriteAllText(file, "no version marker");
        var git = new FakeGit();
        var vm = new ReleaseWizardViewModel([info], AllOps, git);

        await vm.StartAsync();

        Assert.AreEqual(ReleaseItemState.Failed, vm.Items[0].State);
        Assert.AreEqual(0, git.Calls.Count, "保存失败后不能继续提交/打 Tag。");
    }
}
