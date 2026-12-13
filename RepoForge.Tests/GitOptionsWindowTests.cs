using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using RepoForge.Models.Pipeline;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// Git 节点 Branch 下拉的**窗口级**异步加载回归用例（P2-4）。
/// <para>
/// 缺陷背景：属性面板曾在 UI 线程上同步枚举 git 分支（<c>git for-each-ref</c>），
/// 大仓库 / 慢盘上选中 Git 节点就会卡住整个窗口。修复后：
/// <list type="bullet">
///   <item><c>GetOptions</c> 只返回缓存或「（当前分支）」占位项，绝不在 UI 线程 spawn git；</item>
///   <item><c>GetOptionsAsync</c> 在后台枚举，结果回填到参数项源。</item>
/// </list>
/// 本用例用**真实临时仓库 + 真实窗口**验证这两点：布局必须很快返回（占位项先出现），
/// 随后 <c>feature-x</c> 由异步结果补进下拉。
/// </para>
/// <para>
/// 关于线程：测试宿主通常没有 <see cref="Application"/>、也没有 <see cref="SynchronizationContext"/>，
/// 此时 <see cref="ParameterItemViewModel"/> 的后台结果会直接在线程池线程写入 <c>ObservableCollection</c>。
/// 该集合随后绑定到 ComboBox，WPF 默认禁止跨线程改项源（会抛 <c>NotSupportedException</c>），
/// 因此在 ComboBox 实例化前用 <see cref="BindingOperations.EnableCollectionSynchronization"/>
/// 登记同步信息，让变更走 WPF 官方支持的回投路径；生产环境有 <see cref="Application"/>，
/// 结果本来就回到 UI 线程。
/// </para>
/// </summary>
[TestClass]
public class GitOptionsWindowTests
{
    /// <summary>布局预算 3s：只用于拦截「同步等待 git」造成的卡死，不惩罚偶发慢机器。</summary>
    private const int LayoutBudgetMs = 3000;

    /// <summary>异步枚举要启动 git 子进程；5s 足够回填，也能暴露“结果永不刷新”的缺陷。</summary>
    private const int AsyncBudgetMs = 5000;

    /// <summary>临时仓库里额外创建的分支名。</summary>
    private const string FeatureBranch = "feature-x";

    // ── STA 线程 ────────────────────────────────────────────────────────────

    /// <summary>
    /// 在独立 STA 线程上跑窗口操作（WPF 控件必须 STA）。线程 Join 超时可捕获死循环 / UI 阻塞。
    /// 断言异常会先被捕获、再在测试线程上重抛，避免 STA 线程直接吞掉失败。
    /// </summary>
    private static void RunOnSta(Action action, int timeoutSeconds = 30)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(timeoutSeconds)),
            $"窗口操作未在 {timeoutSeconds}s 内完成——疑似 UI 线程被同步 git 调用阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    /// <summary>把当前 STA 线程 Dispatcher 队列跑空（处理绑定 / 布局 / 跨线程集合回投）。</summary>
    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    // ── 临时仓库 ────────────────────────────────────────────────────────────

    private static bool Git(string repoRoot, string arguments)
        => GitService.RunGitAsync(repoRoot, arguments, _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();

    /// <summary>
    /// 用真实 git 建一个含一次空提交、且额外有 <c>feature-x</c> 分支的临时仓库。
    /// 返回 <c>null</c> 表示环境没有 git（或不支持这些命令），调用方应 Inconclusive。
    /// </summary>
    private static string? TryCreateTempRepository()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-gitopts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            // 空提交是必须的：没有 HEAD 就建不了分支。身份用 -c 临时传入，不污染用户 git 配置。
            if (Git(dir, "init -q") &&
                Git(dir, "-c user.email=test@example.invalid -c user.name=RepoForgeTest " +
                         "commit -q --allow-empty -m init") &&
                Git(dir, $"branch {FeatureBranch}"))
                return dir;
        }
        catch
        {
            // 例如 git 未安装时 Process.Start 抛 Win32Exception —— 按“环境缺 git”处理
        }

        TryDeleteDirectory(dir);
        return null;
    }

    private static void TryDeleteDirectory(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 清理失败不影响断言结果（临时目录由系统回收） */ }
    }

    // ── 模板载入 ────────────────────────────────────────────────────────────

    /// <summary>载入一个配置指向临时仓库的 Git 节点；Windows 路径经 JSON 序列化后自动转义反斜杠。</summary>
    private static PipelineNodeModel LoadGitNode(PipelineWindowViewModel vm, string repoRoot)
    {
        var template = $$"""
            {
              "Nodes": [
                {
                  "Id": "git-async-1",
                  "Kind": "Git",
                  "DisplayName": "Git",
                  "X": 40,
                  "Y": 40,
                  "Config": {
                    "$type": "Git",
                    "NodeTypeId": "Git",
                    "RepoRoot": {{JsonSerializer.Serialize(repoRoot)}},
                    "Operation": "pull"
                  }
                }
              ],
              "Edges": []
            }
            """;

        vm.Canvas.DeserializeFromJson(template);

        Assert.AreEqual(1, vm.Canvas.Nodes.Count, "模板应只载入 1 个 Git 节点。");
        var node = vm.Canvas.Nodes[0];
        Assert.AreEqual(PipelineNodeKind.Git, node.Kind,
            "模板里的字符串 Kind \"Git\" 应反序列化为 PipelineNodeKind.Git。");
        Assert.IsTrue(node.Config is GitNodeConfig,
            "节点配置应反序列化为 GitNodeConfig，否则属性面板拿不到 Branch 参数。");
        Assert.AreEqual(repoRoot, ((GitNodeConfig)node.Config!).RepoRoot,
            "RepoRoot 应原样保留（转义错误会让异步枚举指向不存在的目录）。");

        return node;
    }

    // ── 选项读取 ────────────────────────────────────────────────────────────

    private static bool ContainsOption(ParameterItemViewModel item, string value)
    {
        try
        {
            return item.Options.Any(o => string.Equals(o.Value, value, StringComparison.Ordinal));
        }
        catch (InvalidOperationException)
        {
            // 后台线程正在就地增删项源，ObservableCollection 的枚举器会失效 —— 下一轮再看。
            return false;
        }
    }

    private static bool TrySnapshotOptions(ParameterItemViewModel item, out string snapshot)
    {
        try
        {
            snapshot = string.Join("\u001f", item.Options.Select(o => o.Value));
            return true;
        }
        catch (InvalidOperationException)
        {
            snapshot = string.Empty;
            return false;
        }
    }

    /// <summary>
    /// 等后台把同一批选项全部写完（<c>feature-x</c> 不一定排在最后），
    /// 之后才能安全地泵送视图刷新，避免在生产者仍在写入时枚举项源。
    /// </summary>
    private static void WaitUntilOptionsSettle(ParameterItemViewModel item, int timeoutMs = 1500)
    {
        var timer = Stopwatch.StartNew();
        string? previous = null;
        var stableRounds = 0;

        while (timer.ElapsedMilliseconds < timeoutMs)
        {
            if (TrySnapshotOptions(item, out var snapshot))
            {
                if (string.Equals(snapshot, previous, StringComparison.Ordinal))
                {
                    if (++stableRounds >= 2) return;
                }
                else
                {
                    previous = snapshot;
                    stableRounds = 0;
                }
            }

            Thread.Sleep(50);
        }
    }

    /// <summary>按参数 Key 在可视化树里找属性面板渲染出的 ComboBox（DataContext 是参数项）。</summary>
    private static ComboBox? FindParameterComboBox(DependencyObject root, string parameterKey)
    {
        if (root is ComboBox combo
            && combo.DataContext is ParameterItemViewModel parameter
            && parameter.Key == parameterKey)
            return combo;

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindParameterComboBox(VisualTreeHelper.GetChild(root, i), parameterKey);
            if (found != null) return found;
        }

        return null;
    }

    // ── 用例 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void SelectingGitNode_DoesNotBlockUi_AndBranchOptionsFillAsynchronously()
    {
        var repoRoot = TryCreateTempRepository();
        if (repoRoot == null)
        {
            Assert.Inconclusive("环境缺少 git（或临时仓库初始化失败），跳过真实仓库的窗口级分支选项用例。");
            return;
        }

        try
        {
            RunOnSta(() =>
            {
                // 模拟真实 WPF UI 线程：产品在构造参数项时捕获 SynchronizationContext，
                // 有它才能把后台结果回投到本线程；测试需要显式安装并在等待时泵送。
                var previousContext = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                try
                {
                    var window = new RepoForge.Views.Pipeline.PipelineWindow { ShowActivated = false };
                    try
                    {
                        window.Show();
                        window.UpdateLayout();   // 先完成空面板的首次真实布局

                        var vm = (PipelineWindowViewModel)window.DataContext;
                        var node = LoadGitNode(vm, repoRoot);

                    // ── 选中节点：这一瞬间会构造参数面板，旧实现会在这里同步 spawn git ──
                    var selectionTimer = Stopwatch.StartNew();
                    vm.Canvas.SelectedNode = node;
                    selectionTimer.Stop();

                    Assert.IsTrue(vm.Canvas.HasDataDrivenParams,
                        "Git 节点应走数据驱动属性面板，否则 Branch 下拉根本不会被创建。");
                    Assert.IsTrue(selectionTimer.ElapsedMilliseconds < LayoutBudgetMs,
                        $"选中 Git 节点耗时 {selectionTimer.ElapsedMilliseconds}ms，超过 {LayoutBudgetMs}ms：" +
                        "参数面板构造阶段不应等待 git 子进程。");

                    var branch = vm.Canvas.SelectedParameterGroups
                        .SelectMany(g => g.Parameters)
                        .Single(p => p.Key == nameof(GitNodeConfig.Branch));

                    // 【同步占位】必须早于 UpdateLayout 取样：
                    // 异步结果可能在布局期间返回，若布局后再断言 Count==1 会把“异步已回填”
                    // 误判成“同步枚举”。此刻若出现 >1 项，说明 UI 线程上同步枚举了分支。
                    Assert.AreEqual(1, branch.Options.Count,
                        "选中 Git 节点后 Branch 应只有「（当前分支）」占位项；" +
                        "多于 1 项说明参数面板在 UI 线程上同步枚举了 git 分支。");
                    Assert.AreEqual(string.Empty, branch.Options[0].Value,
                        "占位项的值必须是空串：它代表「跟随当前分支」，而不是某个具体分支。");

                    // 项源的可跨线程更新由产品侧（ParameterItemViewModel）统一登记。
                    // ── 布局：下拉应立刻出现（占位项），且不得卡住 ──
                        var layoutTimer = Stopwatch.StartNew();
                        window.UpdateLayout();
                        layoutTimer.Stop();

                        Assert.IsTrue(layoutTimer.ElapsedMilliseconds < LayoutBudgetMs,
                            $"选中 Git 节点后的首次布局耗时 {layoutTimer.ElapsedMilliseconds}ms，" +
                            $"超过 {LayoutBudgetMs}ms：属性面板可能又在 UI 线程上同步等待 git。");
                        Assert.IsTrue(branch.IsOptions,
                            "Branch 应已渲染为下拉框（IsOptions=true 需要至少 1 个占位项）；" +
                            "否则异步刷新入口不会执行，下拉会退化成文本框。");

                        // ── 等待异步结果回填 feature-x ──
                        var asyncTimer = Stopwatch.StartNew();
                        while (asyncTimer.ElapsedMilliseconds < AsyncBudgetMs &&
                               !ContainsOption(branch, FeatureBranch))
                        {
                            // 产品把异步结果回投到创建面板的线程（Dispatcher），
                            // 必须泵送才能执行 ApplyOptions 并刷新绑定。
                            PumpDispatcher();

                            Task.Delay(25).GetAwaiter().GetResult();
                        }

                        Assert.IsTrue(ContainsOption(branch, FeatureBranch),
                            $"等待 {AsyncBudgetMs}ms 后 Branch 选项里仍没有 {FeatureBranch}：" +
                            "后台分支枚举结果没有回填到下拉项（或没有回到 UI 线程）。");

                        // 等同一批选项写稳，再把 WPF 回投的集合变更泵到 UI 线程（不早于生产者完成）。
                        WaitUntilOptionsSettle(branch);
                        PumpDispatcher();
                        window.UpdateLayout();

                        // 界面层再确认一次：下拉框的项源确实更新了，而不只是 VM 属性变了。
                        var combo = FindParameterComboBox(window, nameof(GitNodeConfig.Branch));
                        Assert.IsNotNull(combo,
                            "属性面板里应能找到绑定 Branch 参数的下拉框（IsOptions=true 时模板才会创建它）。");
                        Assert.IsTrue(combo!.Items.OfType<SelectOption>()
                                .Any(o => string.Equals(o.Value, FeatureBranch, StringComparison.Ordinal)),
                            $"下拉框的实际项源里没有 {FeatureBranch}：异步结果只更新了 VM，界面没有刷新。" +
                            $" combo.Items=[{string.Join(",", combo.Items.OfType<SelectOption>().Select(o => o.Value))}]" +
                            $" (count={combo.Items.Count})，" +
                            $"vm.Options=[{string.Join(",", branch.Options.Select(o => o.Value))}]");
                    }
                    finally
                    {
                        if (window.IsLoaded) window.Close();
                    }
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(previousContext);
                }
            });
        }
        finally
        {
            TryDeleteDirectory(repoRoot);
        }
    }
}
