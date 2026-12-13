using System.IO;
using RepoForge.Models.Pipeline;
using RepoForge.Plugins.Git;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 属性面板的**异步选项**：同步源先渲染（缓存 / 占位 / 静态项），
/// 慢速来源（如 Git 分支枚举）在后台完成后就地替换占位项；
/// 过期结果按版本号丢弃，异步失败 / 返回 null 时回退到静态选项。
/// </summary>
[TestClass]
public class AsyncOptionsTests
{
    private const string PlaceholderDisplay = "（当前分支）";

    private static SelectOption Placeholder()
        => new() { Value = string.Empty, Display = PlaceholderDisplay, IsPlaceholder = true };

    private static ParameterDef BranchDef() => new GitNodeType().ParameterGroups
        .SelectMany(g => g.Parameters)
        .Single(p => p.Key == nameof(GitNodeConfig.Branch));

    private static GitNodeConfig GitConfig(string branch = "")
        => new() { NodeTypeId = GitNodeType.TypeId, Branch = branch };

    /// <summary>
    /// 读取当前选项值的快照。后台 apply 恰好正在清空/重填集合时会抛
    /// 「Collection was modified」，此时返回空快照让自旋重试。
    /// </summary>
    private static string[] CurrentValues(ParameterItemViewModel item)
    {
        try
        {
            return item.Options.Select(o => o.Value).ToArray();
        }
        catch (InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>自旋等待条件成立；上限只是「最终会更新」的保护，不依赖精确耗时。</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, string message,
        int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
                Assert.Fail(message);
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    // ── 1. 异步结果替换同步占位项 ───────────────────────────────────────────

    [TestMethod]
    public async Task AsyncOptions_ReplaceSyncPlaceholder()
    {
        var def = BranchDef();
        var cfg = GitConfig();

        Func<ParameterDef, Task<IReadOnlyList<SelectOption>?>> provider = async _ =>
        {
            await Task.Delay(50).ConfigureAwait(false);
            return new SelectOption[]
            {
                new() { Value = "main", Display = "main" },
                new() { Value = "dev", Display = "dev" }
            };
        };

        var item = new ParameterItemViewModel(
            def, cfg,
            _ => new[] { Placeholder() },
            asyncOptionsProvider: provider);

        Assert.AreEqual(1, item.Options.Count, "构造后应先用同步占位项渲染，不能等异步结果。");
        Assert.AreEqual(string.Empty, item.Options[0].Value);

        await WaitUntilAsync(() => CurrentValues(item).Length == 2,
            "异步 provider 的结果应替换占位项。");

        CollectionAssert.AreEqual(
            new[] { "main", "dev" },
            CurrentValues(item));
    }

    // ── 2. 过期结果被丢弃（版本号） ─────────────────────────────────────────

    [TestMethod]
    public async Task StaleAsyncResult_IsDiscarded()
    {
        var def = BranchDef();
        var cfg = GitConfig();

        var optionA = new SelectOption { Value = "A", Display = "A" };
        var optionB = new SelectOption { Value = "B", Display = "B" };
        var calls = 0;
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Func<ParameterDef, Task<IReadOnlyList<SelectOption>?>> provider = async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                // 第 1 次（构造时发起）故意慢：等快速请求先落地，模拟「慢请求晚到」。
                firstStarted.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
                firstFinished.TrySetResult();
                return new[] { optionA };
            }

            await Task.Delay(10).ConfigureAwait(false);
            return new[] { optionB };
        };

        var item = new ParameterItemViewModel(
            def, cfg,
            _ => new[] { Placeholder() },
            asyncOptionsProvider: provider);

        // 构造时已排了第 1 次请求；确认它已进入 provider 后再排两次 → 慢请求必定是旧版本
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        item.ScheduleAsyncOptionsRefresh();
        item.ScheduleAsyncOptionsRefresh();

        await WaitUntilAsync(
            () => CurrentValues(item) is ["B"],
            "最新一次请求（B）应替换选项。");

        // 放行慢请求：它返回的 A 已过期，必须被丢弃
        releaseFirst.TrySetResult();
        await firstFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        CollectionAssert.AreEqual(
            new[] { "B" },
            CurrentValues(item),
            "过期请求的结果（A）不得覆盖最新结果（B）。");
    }

    // ── 3. 异步返回 null → 回退到静态选项 ───────────────────────────────────

    [TestMethod]
    public async Task AsyncNull_FallsBackToStaticOptions()
    {
        var cfg = GitConfig();
        var def = new ParameterDef
        {
            Key = nameof(GitNodeConfig.Branch),
            DisplayName = "Branch",
            ValueType = PropertyValueType.ComboBox,
            AllowEmptyValue = true,
            Options =
            [
                new SelectOption { Value = "static-a", Display = "Static A" },
                new SelectOption { Value = "static-b", Display = "Static B" }
            ]
        };

        Func<ParameterDef, Task<IReadOnlyList<SelectOption>?>> provider = async _ =>
        {
            await Task.Delay(50).ConfigureAwait(false);
            return null;
        };

        var item = new ParameterItemViewModel(
            def, cfg,
            _ => new[] { Placeholder() },
            asyncOptionsProvider: provider);

        // 同步源先给 1 个占位项（若直接给静态项，就看不出「回退」发生了）
        Assert.AreEqual(1, item.Options.Count, "构造时应先用同步占位项。");

        await WaitUntilAsync(() => CurrentValues(item).Length == 2,
            "异步返回 null 时应回退到 ParameterDef.Options 的静态项。");

        CollectionAssert.AreEqual(
            new[] { "static-a", "static-b" },
            CurrentValues(item));
    }

    // ── 4. Git：不存在的仓库 → null，且不 spawn git ─────────────────────────

    [TestMethod]
    public async Task GetOptionsAsync_MissingRepository_ReturnsNull()
    {
        var type = new GitNodeType();
        var cfg = new GitNodeConfig
        {
            NodeTypeId = GitNodeType.TypeId,
            RepoRoot = Path.Combine(Path.GetTempPath(),
                "repoforge-async-" + Guid.NewGuid().ToString("N"))
        };

        Assert.IsNull(await type.GetOptionsAsync(cfg, BranchDef()),
            "路径不存在时应直接返回 null，不启动 git。");

        cfg.RepoRoot = "   ";
        Assert.IsNull(await type.GetOptionsAsync(cfg, BranchDef()),
            "未选仓库时同样返回 null。");
    }

    // ── 5. 没有 async provider → 安全空操作 ─────────────────────────────────

    [TestMethod]
    public void ScheduleAsyncOptionsRefresh_WithoutProvider_IsSafeNoOp()
    {
        var item = new ParameterItemViewModel(
            BranchDef(), GitConfig("main"),
            _ => new[] { Placeholder() });

        // 构造时已尝试排过一次；再显式排两次也不应有任何副作用 / 异常
        item.ScheduleAsyncOptionsRefresh();
        item.ScheduleAsyncOptionsRefresh();

        Assert.AreEqual(1, item.Options.Count);
        Assert.AreEqual(string.Empty, item.Options[0].Value);
        Assert.AreEqual(PlaceholderDisplay, item.Options[0].Display);
    }

    // ── 6. 分组把 async provider 透传给每个参数项 ───────────────────────────

    [TestMethod]
    public async Task GroupViewModel_PassesAsyncProviderThrough()
    {
        var cfg = GitConfig("main");
        var group = new ParameterGroup
        {
            GroupName = "Remote",
            Parameters = [BranchDef()]
        };

        Func<ParameterDef, Task<IReadOnlyList<SelectOption>?>> provider = async _ =>
        {
            await Task.Delay(50).ConfigureAwait(false);
            return new SelectOption[]
            {
                new() { Value = "main", Display = "main" },
                new() { Value = "dev", Display = "dev" }
            };
        };

        var vm = new ParameterGroupViewModel(
            group, cfg,
            _ => new[] { Placeholder() },
            asyncOptionsProvider: provider);

        var item = vm.Parameters.Single();

        await WaitUntilAsync(() => CurrentValues(item).Length == 2,
            "分组应把 async provider 透传给每个参数项。");

        CollectionAssert.AreEqual(new[] { "main", "dev" }, CurrentValues(item));
    }

    // ── 7. 同步占位不得清空已配置的分支（数据丢失回归） ─────────────────────

    [TestMethod]
    public void SyncPlaceholder_DoesNotClearConfiguredBranch()
    {
        var cfg = GitConfig("main");
        var neverCompletes = new TaskCompletionSource<IReadOnlyList<SelectOption>?>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var item = new ParameterItemViewModel(
            BranchDef(), cfg,
            _ => new[] { Placeholder() },
            asyncOptionsProvider: _ => neverCompletes.Task);

        // 模拟 RepoRoot 逐字输入触发的同步刷新：此时分支枚举还没完成
        item.RefreshOptions();

        Assert.AreEqual("main", cfg.Branch,
            "占位项不是权威值：不能因为 main 不在占位列表里就把用户的 Branch 回退成空值。");
    }
}
