using System.IO;
using RepoForge.Models.Pipeline;
using RepoForge.Plugins.Git;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// Git 节点的 Branch 参数：由「手输」升级为「从仓库解析的下拉（本地 + 远端跟踪）」。
/// 覆盖解析、降级回退、空值语义（跟随当前分支）与按 Operation 隐藏无效参数。
/// </summary>
[TestClass]
public class GitBranchOptionsTests
{
    private static ParameterDef BranchDef() => new GitNodeType().ParameterGroups
        .SelectMany(g => g.Parameters)
        .Single(p => p.Key == nameof(GitNodeConfig.Branch));

    // ── 解析（不依赖 git） ──────────────────────────────────────────────────

    [TestMethod]
    public void ParseBranches_ReadsCurrentMarkerAndDropsSymbolicRefs()
    {
        var branches = GitService.ParseBranches(
        [
            "*main",
            "  feature/x  ",
            "origin/HEAD",          // 符号引用 → 过滤
            "origin/main",
            "",                     // 空行 → 忽略
            "   "
        ]);

        CollectionAssert.AreEqual(
            new[] { "main", "feature/x", "origin/main" },
            branches.Select(b => b.Name).ToArray());
        Assert.IsTrue(branches[0].IsCurrent, "* 前缀应标记为当前分支。");
        Assert.IsFalse(branches[1].IsCurrent);
        Assert.IsFalse(branches[2].IsCurrent);
    }

    [TestMethod]
    public void ParseBranches_DeduplicatesCaseInsensitively()
    {
        var branches = GitService.ParseBranches(["main", "MAIN", "dev"]);

        CollectionAssert.AreEqual(new[] { "main", "dev" }, branches.Select(b => b.Name).ToArray());
    }

    [TestMethod]
    public void ParseBranches_EmptyInput_YieldsNothing()
    {
        Assert.AreEqual(0, GitService.ParseBranches([]).Count);
    }

    // ── 降级：解析不到仓库时返回 null → 面板退回文本框 ──────────────────────

    [TestMethod]
    public void GetOptions_BlankRepoRoot_ReturnsNull()
    {
        var type = new GitNodeType();
        var cfg = (GitNodeConfig)type.CreateDefaultConfig();

        Assert.IsNull(type.GetOptions(cfg, BranchDef()), "未选仓库时应返回 null 以便退回手输。");

        cfg.RepoRoot = "   ";
        Assert.IsNull(type.GetOptions(cfg, BranchDef()));
    }

    [TestMethod]
    public void GetOptions_NonExistentRepoRoot_ReturnsNullWithoutRunningGit()
    {
        var type = new GitNodeType();
        var cfg = (GitNodeConfig)type.CreateDefaultConfig();
        cfg.RepoRoot = Path.Combine(Path.GetTempPath(), "repoforge-nope-" + Guid.NewGuid().ToString("N"));

        Assert.IsNull(type.GetOptions(cfg, BranchDef()));
    }

    [TestMethod]
    public void GetOptions_NonBranchParameterOrWrongConfig_ReturnsNull()
    {
        var type = new GitNodeType();
        var cfg = (GitNodeConfig)type.CreateDefaultConfig();
        var repoRootDef = type.ParameterGroups.SelectMany(g => g.Parameters)
            .Single(p => p.Key == nameof(GitNodeConfig.RepoRoot));

        // RepoRoot 只提供静态文本框，不提供动态选项
        Assert.IsNull(type.GetOptions(cfg, repoRootDef));
        Assert.IsNull(type.GetOptions(new MSBuildNodeConfig(), BranchDef()));
    }

    // ── 空值语义（跟随当前分支） ────────────────────────────────────────────

    [TestMethod]
    public void BranchParameter_IsComboBoxThatAllowsEmptyValue()
    {
        var def = BranchDef();

        Assert.AreEqual(PropertyValueType.ComboBox, def.ValueType);
        Assert.IsTrue(def.AllowEmptyValue, "空值代表「跟随当前分支」，必须允许写回。");
        Assert.IsNull(def.Options, "不提供静态选项：解析不到仓库时靠空选项退化为文本框。");
    }

    [TestMethod]
    public void AllowEmptyValue_ComboBox_AcceptsClearing()
    {
        var cfg = new GitNodeConfig { NodeTypeId = "Git", Branch = "main" };
        var item = new ParameterItemViewModel(BranchDef(), cfg);

        item.Value = string.Empty;

        Assert.AreEqual(string.Empty, cfg.Branch, "AllowEmptyValue 的下拉应允许写入空值。");
    }

    [TestMethod]
    public void DefaultComboBox_StillRejectsEmptyWriteBack()
    {
        // 防回归：普通下拉（如 MSBuild 的 Configuration）在重建项源写回空串时必须被拦住
        var strict = new ParameterDef
        {
            Key = nameof(GitNodeConfig.Branch),
            DisplayName = "Branch",
            ValueType = PropertyValueType.ComboBox
        };
        var cfg = new GitNodeConfig { NodeTypeId = "Git", Branch = "main" };
        var item = new ParameterItemViewModel(strict, cfg);

        item.Value = string.Empty;

        Assert.AreEqual("main", cfg.Branch, "未声明 AllowEmptyValue 的下拉仍不应被空值清空。");
    }

    [TestMethod]
    public void EmptyBranch_IsOmittedFromGitArguments()
    {
        // 「当前分支」= 空值 → 命令行里不带分支参数，等价于跟随当前分支
        var node = new GitNode(new GitNodeParams
        {
            RepoRoot = @"C:\repo",
            Operation = "pull",
            Branch = "",
            Projects = [new RepoForge.Models.ProjectItem { Name = "App", FilePath = @"C:\repo" }]
        });

        Assert.AreEqual("pull", node.BuildArguments());
    }

    // ── 按 Operation 隐藏无效参数 ───────────────────────────────────────────

    [TestMethod]
    public void IsParameterVisible_HidesFetchOnlyOptionsWhenOperationIsPull()
    {
        var type = new GitNodeType();
        var cfg = (GitNodeConfig)type.CreateDefaultConfig();
        var defs = type.ParameterGroups.SelectMany(g => g.Parameters).ToDictionary(p => p.Key);

        Assert.AreEqual(GitNodeType.OperationPull, cfg.Operation);
        Assert.IsFalse(type.IsParameterVisible(cfg, defs[nameof(GitNodeConfig.Prune)]),
            "pull 不消费 --prune，应隐藏。");
        Assert.IsFalse(type.IsParameterVisible(cfg, defs[nameof(GitNodeConfig.FetchTags)]),
            "pull 不消费 --tags，应隐藏。");
        Assert.IsTrue(type.IsParameterVisible(cfg, defs[nameof(GitNodeConfig.Branch)]));

        cfg.Operation = GitNodeType.OperationFetch;
        Assert.IsTrue(type.IsParameterVisible(cfg, defs[nameof(GitNodeConfig.Prune)]));
        Assert.IsTrue(type.IsParameterVisible(cfg, defs[nameof(GitNodeConfig.FetchTags)]));
    }

    // ── 真实仓库（环境无 git 时跳过） ───────────────────────────────────────

    private static bool Git(string repoRoot, string arguments)
        => GitService.RunGitAsync(repoRoot, arguments, _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();

    /// <summary>建一个含一次提交的临时仓库；git 不可用时返回 null。</summary>
    private static string? CreateTempRepo()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-branch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        if (Git(dir, "init -q") &&
            Git(dir, "-c user.email=t@t.local -c user.name=t commit -q --allow-empty -m init"))
            return dir;

        try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        return null;
    }

    [TestMethod]
    public void GitNode_SlashedLocalBranch_IsNotMistakenForARemote()
    {
        // feature/x 是**本地**分支名，不是“远端 feature 的分支 x”
        var dir = CreateTempRepo();
        if (dir == null) { Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        try
        {
            Assert.IsTrue(Git(dir, "branch feature/x"));

            var node = new GitNode(new GitNodeParams
            {
                RepoRoot = dir,
                Operation = "pull",
                Branch = "feature/x"
            });

            Assert.AreEqual("pull origin feature/x", node.BuildArguments());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    [TestMethod]
    public void GitNode_RemoteTrackingBranchOfANonDefaultRemote_UsesThatRemote()
    {
        // 只有真仓库才知道 upstream 是远端名（与 feature/x 的形状完全一样）
        var dir = CreateTempRepo();
        if (dir == null) { Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        try
        {
            Assert.IsTrue(Git(dir, "remote add upstream https://example.invalid/x.git"));

            var node = new GitNode(new GitNodeParams
            {
                RepoRoot = dir,
                Operation = "pull",
                Branch = "upstream/main"
            });

            Assert.AreEqual("pull upstream main", node.BuildArguments());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    [TestMethod]
    public void ListBranches_RealRepository_MarksTheCurrentBranch()
    {
        var dir = CreateTempRepo();
        if (dir == null) { Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        try
        {
            var branches = GitService.ListBranches(dir);

            Assert.AreEqual(1, branches.Count);
            Assert.IsFalse(string.IsNullOrWhiteSpace(branches[0].Name));
            Assert.IsTrue(branches[0].IsCurrent, "仓库唯一的分支应被标记为当前分支。");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    [TestMethod]
    public async Task GetOptions_RealRepository_PrependsFollowCurrentOption()
    {
        var dir = CreateTempRepo();
        if (dir == null) { Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        try
        {
            Assert.IsTrue(Git(dir, "branch feature-x"));

            var type = new GitNodeType();
            var cfg = new GitNodeConfig { NodeTypeId = "Git", RepoRoot = dir };

            var options = await type.GetOptionsAsync(cfg, BranchDef());

            Assert.IsNotNull(options);
            Assert.AreEqual(string.Empty, options![0].Value, "首项应为「当前分支」（空值）。");
            Assert.AreEqual(GitNodeType.CurrentBranchOption.Display, options[0].Display);
            Assert.IsTrue(options.Any(o => o.Value == "feature-x"), "新建的分支应出现在选项中。");
            Assert.IsTrue(options.Any(o => o.Display.EndsWith("（当前）", StringComparison.Ordinal)),
                "当前分支应带「（当前）」标记。");

            // 同一仓库重复调用应命中缓存且结果一致
            var again = await type.GetOptionsAsync(cfg, BranchDef());
            Assert.IsNotNull(again);
            CollectionAssert.AreEqual(
                options.Select(o => o.Value).ToArray(),
                again!.Select(o => o.Value).ToArray());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    [TestMethod]
    public async Task GetOptions_RealRepository_FirstSyncCall_ReturnsPlaceholderWithoutEnumeration()
    {
        var dir = CreateTempRepo();
        if (dir == null) { Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        try
        {
            Assert.IsTrue(Git(dir, "branch feature-x"));

            var type = new GitNodeType();
            var cfg = new GitNodeConfig { NodeTypeId = "Git", RepoRoot = dir };

            // 首次同步调用不得 spawn git：只有占位项，下拉立刻可渲染，UI 线程不阻塞
            var sync = type.GetOptions(cfg, BranchDef());

            Assert.IsNotNull(sync);
            Assert.AreEqual(1, sync!.Count, "无缓存时同步 GetOptions 应只返回占位项。");
            Assert.AreEqual(string.Empty, sync[0].Value, "占位项的 Value 必须为空（语义 = 跟随当前分支）。");
            Assert.AreEqual(GitNodeType.CurrentBranchOption.Display, sync[0].Display);

            // 完整列表由异步调用补齐（首项仍是占位项）
            var full = await type.GetOptionsAsync(cfg, BranchDef());

            Assert.IsNotNull(full);
            Assert.IsTrue(full!.Count > 1, "异步调用应补齐仓库里的分支。");
            Assert.AreEqual(string.Empty, full[0].Value, "完整列表首项仍是「当前分支」占位项。");
            Assert.IsTrue(full.Any(o => o.Value == "feature-x"));
            Assert.IsTrue(full.Any(o => o.Display.EndsWith("（当前）", StringComparison.Ordinal)));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    /// <summary>模拟「被阻塞的 UI 线程」：Post 进来的续体永远不会被执行。</summary>
    private sealed class NonPumpingSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { /* 故意丢弃 */ }
    }

    [TestMethod]
    public void ListBranches_DoesNotDeadlock_WhenCalledWithASynchronizationContext()
    {
        // 面板在 UI 线程上**同步**调用 GetOptions → ListBranches（sync-over-async）。
        // 若 RunGitAsync 的 await 捕获了 SynchronizationContext，它的续体会被投递回
        // 那个已经被阻塞的线程 → 永久死锁（界面卡死、无超时）。
        var dir = CreateTempRepo();
        if (dir == null) { Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        var finished = new ManualResetEventSlim();
        Exception? error = null;

        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new NonPumpingSynchronizationContext());
                _ = GitService.ListBranches(dir);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                finished.Set();
            }
        });
        thread.IsBackground = true;
        thread.Start();

        try
        {
            Assert.IsTrue(finished.Wait(TimeSpan.FromSeconds(15)),
                "ListBranches 在有 SynchronizationContext 的线程上死锁了 —— RunGitAsync 必须用 ConfigureAwait(false)。");
            Assert.IsNull(error, error?.ToString());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }
}
