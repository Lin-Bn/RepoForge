using System.IO;
using System.Text.Json;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Git;
using RepoForge.Plugins.Script;
using RepoForge.Plugins.Version;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 全链路集成测试：真实节点类型 + 真实 <see cref="PipelineExecutor"/> + 真实文件 / 真实进程 / 真实 git。
/// <para>
/// 既有的节点测试大多用假节点或单节点契约断言，覆盖不到「节点类型 → CreateNode → 执行器调度 →
/// 真实副作用（写盘 / 起进程 / 提交打 tag）」这条缝。这里的用例全部走产品代码路径，不做 mock。
/// </para>
/// <para>
/// 约束：只能在无 <c>Application</c> 的 MSTest 进程里跑（不创建任何 WPF 窗口/控件）；
/// 每个用例使用独立的 <c>%TEMP%\repoforge-tests\&lt;guid&gt;</c> 目录并在 finally 里清理。
/// </para>
/// </summary>
[TestClass]
public class PipelineIntegrationTests
{
    // ── 测试替身：线程安全的 Summary 记录器 ─────────────────────────────────

    /// <summary>
    /// <see cref="IPipelineSummaryCallback"/> 的最小实现。
    /// <para>
    /// 只记录 run / phase / task 状态，用于断言「执行器到底把节点报成了什么」。
    /// 记录列表必须加锁：并行阶段会在多个线程上回调 <see cref="OnNodeComplete"/> /
    /// <see cref="OnNodeSkip"/> / <see cref="OnNodeCancel"/>。
    /// </para>
    /// </summary>
    private sealed class RecordingSummary : IPipelineSummaryCallback
    {
        private readonly object _gate = new();
        private readonly List<string> _log = [];
        private readonly List<(string Phase, string Task, OperationStatus Status, string? Reason)> _tasks = [];
        private RunSummary? _run;

        public RunSummary? LastRun
        {
            get { lock (_gate) return _run; }
        }

        public IReadOnlyList<string> Log
        {
            get { lock (_gate) return [.. _log]; }
        }

        /// <summary>某阶段下某任务最后一次被上报的状态；没记录到时返回 null（而不是猜一个值）。</summary>
        public OperationStatus? StatusOf(string phaseName, string taskLabel)
        {
            lock (_gate)
            {
                for (var i = _tasks.Count - 1; i >= 0; i--)
                {
                    var entry = _tasks[i];
                    if (string.Equals(entry.Phase, phaseName, StringComparison.Ordinal) &&
                        string.Equals(entry.Task, taskLabel, StringComparison.Ordinal))
                        return entry.Status;
                }
            }
            return null;
        }

        /// <summary>失败断言时打印实际记录，便于定位「到底是没回调还是状态不符」。</summary>
        public string Describe()
        {
            lock (_gate)
                return _tasks.Count == 0
                    ? "<没有任何节点记录>"
                    : string.Join(" | ", _tasks.Select(t => $"{t.Phase}/{t.Task}={t.Status}({t.Reason ?? "-"})"));
        }

        public RunSummary OnRunBegin(string runLabel)
        {
            var run = new RunSummary(1, runLabel);
            run.Start();
            lock (_gate) _run = run;
            return run;
        }

        public PhaseSummary OnPhaseBegin(RunSummary run, string phaseName)
        {
            var phase = new PhaseSummary(phaseName);
            // 执行器会在阶段真正开始时调用 phase.Start()，这里保持 Pending（与宿主行为一致）
            run.Phases.Add(phase);
            return phase;
        }

        public TaskSummary OnNodeBegin(PhaseSummary phase, IPipelineNode node, string operationType,
            IEnumerable<string> stepNames)
        {
            var task = new TaskSummary(node.Name, operationType);
            foreach (var step in stepNames)
                task.Steps.Add(new StepSummary(step));

            phase.Tasks.Add(task);
            lock (_gate) _tasks.Add((phase.PhaseName, task.TaskLabel, OperationStatus.Pending, null));
            return task;
        }

        public void OnStepStatus(TaskSummary task, string stepName, OperationStatus status)
        {
            lock (_gate)
            {
                var step = task.Steps.FirstOrDefault(s => s.StepName == stepName);
                if (step != null) step.Status = status;
            }
        }

        public void OnNodeComplete(TaskSummary task, bool success)
        {
            task.Complete(success);
            lock (_gate)
            {
                _tasks.Add((PhaseOf(task), task.TaskLabel,
                    success ? OperationStatus.Succeeded : OperationStatus.Failed, null));
                _log.Add($"{task.TaskLabel}:{(success ? "ok" : "fail")}");
            }
        }

        public void OnNodeCancel(TaskSummary task)
        {
            task.Cancel();
            lock (_gate)
            {
                _tasks.Add((PhaseOf(task), task.TaskLabel, OperationStatus.Cancelled, null));
                _log.Add($"{task.TaskLabel}:cancelled");
            }
        }

        public void OnNodeSkip(TaskSummary task, string? reason = null)
        {
            task.Skip(reason);
            lock (_gate)
            {
                _tasks.Add((PhaseOf(task), task.TaskLabel, OperationStatus.Skipped, reason));
                _log.Add($"{task.TaskLabel}:skipped({reason ?? ""})");
            }
        }

        public void OnPhaseComplete(PhaseSummary phase) => phase.CompleteFromTasks();

        public void OnRunComplete(RunSummary run) => run.CompleteFromPhases();

        /// <summary>任务自己没有回指阶段，按 run.Phases 反查（只在记录时短暂读取）。</summary>
        private string PhaseOf(TaskSummary task)
        {
            lock (_gate)
            {
                var run = _run;
                if (run != null)
                {
                    foreach (var phase in run.Phases)
                        if (phase.Tasks.Contains(task))
                            return phase.PhaseName;
                }
            }
            return string.Empty;
        }
    }

    /// <summary>
    /// 线程安全的输出收集器。脚本 / git 的 stdout 由进程事件回调在后台线程送达，
    /// 因此列表必须加锁；对「回调可能略晚于进程退出」的断言用 <see cref="WaitFor"/> 做有上限等待。
    /// </summary>
    private sealed class OutputCollector
    {
        private readonly object _gate = new();
        private readonly List<string> _lines = [];

        public void Add(string line)
        {
            lock (_gate) _lines.Add(line);
        }

        public IReadOnlyList<string> Snapshot()
        {
            lock (_gate) return [.. _lines];
        }

        public bool Has(Func<string, bool> predicate)
        {
            lock (_gate) return _lines.Any(predicate);
        }

        /// <summary>有上限地等待满足条件的一行出现（不依赖精确耗时，只给一个宽松上限）。</summary>
        public bool WaitFor(Func<string, bool> predicate, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (Has(predicate)) return true;
                Thread.Sleep(20);
            }
            return Has(predicate);
        }

        public string Join() => string.Join(" | ", Snapshot());
    }

    // ── 用例 1：脚本节点真实执行成功 ────────────────────────────────────────

    [TestMethod]
    public async Task ScriptNode_RealCmdProcess_SucceedsAndWritesMarkerFile()
    {
        // 目的：ScriptNodeType.CreateNode → ScriptNode → ScriptService 用 cmd.exe 起真实进程。
        // 这条路径此前只被「ResolveLaunch 参数拼装」这类纯函数测试覆盖，没验证过进程真的跑起来。
        var dir = NewTempDir();
        try
        {
            var script = WriteScript(dir, "ok.cmd",
                "@echo off\r\n" +
                "echo repoforge-integration-marker\r\n" +
                "echo ok>\"script-marker.txt\"\r\n" +
                "exit /b 0\r\n");
            var marker = Path.Combine(dir, "script-marker.txt");

            var node = new ScriptNodeType().CreateNode(
                new ScriptNodeConfig { NodeTypeId = ScriptNodeType.TypeId, ScriptPath = script },
                CreationContext());
            var summary = new RecordingSummary();
            var output = new OutputCollector();

            var definition = new PipelineDefinition("脚本成功用例",
                [new PipelineStage("阶段一", [node])]);

            var ok = await new PipelineExecutor(summary).RunAsync(definition, output.Add, CancellationToken.None);

            Assert.IsTrue(ok, $"单阶段脚本（exit /b 0）应执行成功，实际返回失败。输出：{output.Join()}");
            Assert.IsTrue(File.Exists(marker),
                "脚本进程必须真的被执行：标记文件应由脚本自己写入，而不是由测试或产品代码代为创建。");
            Assert.AreEqual<OperationStatus?>(OperationStatus.Succeeded, summary.StatusOf("阶段一", "Scripts"),
                $"Summary 应把脚本节点记为成功，实际记录：{summary.Describe()}");

            // 执行器 / ScriptNode 自己产出的脚本相关行（同步输出，不依赖进程 stdout 的时机）
            Assert.IsTrue(output.Has(l => l.Contains("Running 'ok'")),
                $"输出面板应出现脚本启动行（📜 Running ...）。实际输出：{output.Join()}");
            Assert.IsTrue(output.Has(l => l.Contains("Script 'ok'")),
                $"输出面板应出现脚本成功行。实际输出：{output.Join()}");

            // 脚本自身的 stdout 走进程事件回调，允许略晚于进程退出送达
            Assert.IsTrue(output.WaitFor(l => l.Contains("repoforge-integration-marker"), TimeSpan.FromSeconds(10)),
                $"脚本自身的 stdout 必须转发到输出回调。实际输出：{output.Join()}");
        }
        finally { Cleanup(dir); }
    }

    // ── 用例 2：脚本失败向上传播，后续阶段被跳过（且真的没执行） ────────────

    [TestMethod]
    public async Task ScriptNode_NonZeroExit_FailsRunAndSkipsLaterStageWithoutRunningIt()
    {
        // 目的：第一阶段脚本 exit /b 1 → 执行器必须让整条流水线失败，并把第二阶段的节点标成
        // Skipped（而不是「什么都没记录」）。用第二阶段的标记文件证明它连进程都没起过。
        var dir = NewTempDir();
        try
        {
            var failingScript = WriteScript(dir, "fail.cmd",
                "@echo off\r\n" +
                "echo about-to-fail\r\n" +
                "exit /b 1\r\n");
            var laterScript = WriteScript(dir, "later.cmd",
                "@echo off\r\n" +
                "echo should-not-run>\"stage2-marker.txt\"\r\n" +
                "exit /b 0\r\n");
            var laterMarker = Path.Combine(dir, "stage2-marker.txt");

            var context = CreationContext();
            var failingNode = new ScriptNodeType().CreateNode(
                new ScriptNodeConfig { NodeTypeId = ScriptNodeType.TypeId, ScriptPath = failingScript }, context);
            var laterNode = new ScriptNodeType().CreateNode(
                new ScriptNodeConfig { NodeTypeId = ScriptNodeType.TypeId, ScriptPath = laterScript }, context);

            var summary = new RecordingSummary();
            var output = new OutputCollector();

            var definition = new PipelineDefinition("脚本失败用例",
            [
                new PipelineStage("阶段一", [failingNode]),
                new PipelineStage("阶段二", [laterNode])
            ]);

            var ok = await new PipelineExecutor(summary).RunAsync(definition, output.Add, CancellationToken.None);

            Assert.IsFalse(ok, $"第一阶段脚本 exit /b 1 必须让整条流水线失败。输出：{output.Join()}");
            Assert.AreEqual<OperationStatus?>(OperationStatus.Failed, summary.StatusOf("阶段一", "Scripts"),
                $"失败脚本必须被记为 Failed，实际记录：{summary.Describe()}");
            Assert.AreEqual<OperationStatus?>(OperationStatus.Skipped, summary.StatusOf("阶段二", "Scripts"),
                "前一阶段失败后，后续阶段的节点必须被记为 Skipped（由执行器的 OnNodeSkip 上报），" +
                $"实际记录：{summary.Describe()}");
            Assert.IsFalse(File.Exists(laterMarker),
                "后续阶段的脚本绝不能被执行：标记文件的存在即说明跳过失效了。");

            // 第二个阶段连「开始」都不该发生：被跳过的阶段状态是 Skipped 而不是 Failed/Succeeded
            var phases = summary.LastRun!.Phases;
            Assert.AreEqual(OperationStatus.Skipped, phases[1].Status,
                $"被跳过的阶段应显示 ⏭，实际记录：{summary.Describe()}");
        }
        finally { Cleanup(dir); }
    }

    // ── 用例 3：版本链 + 真实 git 提交 / 打 tag ─────────────────────────────

    [TestMethod]
    public async Task VersionReadBumpSaveCommitTag_WithRealGit_ProducesExpectedCommitAndTag()
    {
        // 目的：把 5 种真实节点串成一条链，验证「上下文传递（BumpedVersion）→ 写盘 → 真实 git 提交 → 打 tag」。
        var dir = NewTempDir();
        try
        {
            // ── 临时仓库初始化（无 git 时 inconclusive，而不是失败） ──────────────
            var (initOk, initOutput) = await GitAsync(dir, "init -q");
            if (!initOk)
                Assert.Inconclusive($"环境缺少可用的 git，跳过真实仓库用例。init 输出：{string.Join(" | ", initOutput)}");

            // 身份写在**临时仓库的本地配置**里（不碰用户全局配置）：GitCommitNode 内部直接执行
            // `git commit`，没有 -c 参数，因此必须有可用的身份。
            var (emailOk, _) = await GitAsync(dir, "config user.email repoforge-tests@example.invalid");
            var (nameOk, _) = await GitAsync(dir, "config user.name \"RepoForge Tests\"");
            Assert.IsTrue(emailOk && nameOk, "无法在临时仓库写入本地 git 身份，后续真实提交无法进行。");

            // 关闭签名：用户的全局 commit.gpgsign / tag.gpgSign 会让无人值守的真实提交/打 tag 直接失败
            Assert.IsTrue((await GitAsync(dir, "config commit.gpgsign false")).Ok, "无法关闭临时仓库的 commit.gpgsign。");
            Assert.IsTrue((await GitAsync(dir, "config tag.gpgSign false")).Ok, "无法关闭临时仓库的 tag.gpgSign。");

            var versionFile = Path.Combine(dir, "version.h");
            File.WriteAllText(versionFile, "inline { return \"1.0.0\"; }");

            Assert.IsTrue((await GitAsync(dir, "add version.h")).Ok, "初始提交前 git add 失败。");
            // 初始提交也用 -c 显式给身份，避免依赖（或污染）任何外部 git 配置
            var (initCommitOk, initCommitOut) = await GitAsync(dir,
                "-c user.email=repoforge-tests@example.invalid -c user.name=\"RepoForge Tests\" commit -q -m init");
            Assert.IsTrue(initCommitOk,
                $"初始提交失败，无法建立「已提交的 1.0.0」基线。输出：{string.Join(" | ", initCommitOut)}");

            // ── 5 个真实阶段：Read → Bump(patch) → Save(上下文键) → Commit → Tag ──
            var context = CreationContext();

            var readNode = new VersionReadNodeType().CreateNode(new VersionReadNodeConfig
            {
                NodeTypeId = VersionReadNodeType.TypeId,
                FilePath = versionFile,
                OutputKey = "CurrentVersion"
            }, context);

            var bumpNode = new VersionBumpNodeType().CreateNode(new VersionBumpNodeConfig
            {
                NodeTypeId = VersionBumpNodeType.TypeId,
                InputKey = "CurrentVersion",
                Strategy = "patch",
                OutputKey = "BumpedVersion"
            }, context);

            var saveNode = new VersionSaveNodeType().CreateNode(new VersionSaveNodeConfig
            {
                NodeTypeId = VersionSaveNodeType.TypeId,
                VersionFilePath = versionFile,
                VersionInputKey = "BumpedVersion",
                // Major/Minor/Patch 全留 null：沿用文件中的当前值，否则 0 会把读到的版本清零
            }, context);

            var commitNode = new GitCommitNodeType().CreateNode(new GitCommitNodeConfig
            {
                NodeTypeId = GitCommitNodeType.TypeId,
                RepoRoot = dir,
                FilePath = versionFile,
                Message = "Bump version (pipeline integration)"
            }, context);

            var tagNode = new GitTagNodeType().CreateNode(new GitTagNodeConfig
            {
                NodeTypeId = GitTagNodeType.TypeId,
                RepoRoot = dir,
                TagName = "V-integration",
                Message = "Integration tag from pipeline"
            }, context);

            var summary = new RecordingSummary();
            var output = new OutputCollector();

            var definition = new PipelineDefinition("版本链用例",
            [
                new PipelineStage("读取版本", [readNode]),
                new PipelineStage("递增版本", [bumpNode]),
                new PipelineStage("写入版本", [saveNode]),
                new PipelineStage("提交", [commitNode]),
                new PipelineStage("打标签", [tagNode])
            ]);

            var ok = await new PipelineExecutor(summary).RunAsync(definition, output.Add, CancellationToken.None);

            Assert.IsTrue(ok,
                $"5 级版本链（Read→Bump→Save→Commit→Tag）应整体成功。输出：{output.Join()}");

            // ── 文件被真实写盘 ──────────────────────────────────────────────────
            var content = File.ReadAllText(versionFile);
            StringAssert.Contains(content, "return \"1.0.1\"",
                $"BumpedVersion 应被写进版本文件的 C++ return 字面量（原地替换数字）。实际内容：{content}");
            Assert.IsFalse(content.Contains("1.0.0"),
                $"版本文件不应残留递增前的版本号。实际内容：{content}");

            // ── 真实提交只包含 version.h ────────────────────────────────────────
            var (showOk, showLines) = await GitAsync(dir, "show --name-only --format= HEAD");
            Assert.IsTrue(showOk, $"git show 失败，无法确认提交内容。输出：{string.Join(" | ", showLines)}");
            var committedFiles = showLines
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .ToArray();
            CollectionAssert.AreEquivalent(new[] { "version.h" }, committedFiles,
                $"提交必须只包含 version.h（GitCommitNode 的 FilePath 限定），实际：{string.Join(", ", committedFiles)}");

            // ── 真实 tag 已创建 ─────────────────────────────────────────────────
            var (tagListOk, tagLines) = await GitAsync(dir, "tag --list");
            Assert.IsTrue(tagListOk, $"git tag --list 失败。输出：{string.Join(" | ", tagLines)}");
            var tags = tagLines.Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            CollectionAssert.Contains(tags, "V-integration",
                $"GitTagNode 必须真的创建 tag，实际 tag：{string.Join(", ", tags)}");
        }
        finally { Cleanup(dir); }
    }

    // ── 用例 4：未知的节点配置类型 ──────────────────────────────────────────

    [TestMethod]
    public void DeserializeFromJson_UnknownConfigType_ThrowsJsonExceptionWithTypeName()
    {
        // 目的：走与真实载入完全一致的路径（PipelineCanvasViewModel.DeserializeFromJson），
        // 确认未知 $type 会抛带名字的 JsonException，而不是静默丢掉节点。
        const string json = """
            {
              "Nodes": [
                {
                  "Id": "node-1",
                  "Kind": "Script",
                  "X": 10,
                  "Y": 20,
                  "DisplayName": "unknown",
                  "Config": { "$type": "No.Such.Type", "NodeTypeId": "No.Such.Type", "ScriptPath": "x.cmd" }
                }
              ],
              "Edges": []
            }
            """;

        var canvas = new PipelineCanvasViewModel();
        // 注册真实节点类型（与宿主一致）；异常来自 $type 判别符解析，发生在节点类型查表之前
        canvas.SetNodeTypes(new NodeTypeCatalog([new ScriptNodeType(), new VersionSaveNodeType()]));

        var ex = Assert.ThrowsException<JsonException>(() => canvas.DeserializeFromJson(json));

        StringAssert.Contains(ex.Message, "No.Such.Type",
            $"错误消息必须点名未知的判别符，用户才知道是哪个插件的配置类型没加载。实际消息：{ex.Message}");
        Assert.AreEqual(0, canvas.Nodes.Count,
            "反序列化失败时不应把半截节点加进画布（否则用户会看到「载入了一半」的状态）。");
    }

    // ── 用例 5：取消语义 ────────────────────────────────────────────────────

    [TestMethod]
    public async Task PipelineCancelledBeforeStart_SkipsScriptNodeAndFailsTheRun()
    {
        // 目的：真实节点 + 已取消的令牌。执行器在「阶段开始前」发现取消时走的是 OnNodeSkip 分支
        // （见 PipelineExecutor.RunAsync：阶段循环开头的 cancellationToken.IsCancellationRequested），
        // 因此节点状态是 Skipped，随后在 finally 里 run.Cancel() 让运行级显示 ⏹。
        var dir = NewTempDir();
        try
        {
            var script = WriteScript(dir, "ok.cmd",
                "@echo off\r\n" +
                "echo should-not-run>\"cancelled-marker.txt\"\r\n" +
                "exit /b 0\r\n");
            var marker = Path.Combine(dir, "cancelled-marker.txt");

            var node = new ScriptNodeType().CreateNode(
                new ScriptNodeConfig { NodeTypeId = ScriptNodeType.TypeId, ScriptPath = script },
                CreationContext());
            var summary = new RecordingSummary();
            var output = new OutputCollector();

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var ok = await new PipelineExecutor(summary).RunAsync(
                new PipelineDefinition("取消用例", [new PipelineStage("阶段一", [node])]),
                output.Add, cts.Token);

            Assert.IsFalse(ok, "已取消的运行不能返回成功（否则运行历史会显示 ✔）。");
            Assert.AreEqual<OperationStatus?>(OperationStatus.Skipped, summary.StatusOf("阶段一", "Scripts"),
                "执行器在阶段开始前发现取消时用 OnNodeSkip 上报（不是 Cancelled/Cancel），" +
                $"实际记录：{summary.Describe()}");
            Assert.AreEqual(OperationStatus.Cancelled, summary.LastRun!.Status,
                "运行级必须显示为「已取消」：执行器在 OnRunComplete 聚合之后调用 run.Cancel()，" +
                $"取消要压过阶段的 Skipped。实际记录：{summary.Describe()}");
            Assert.IsFalse(File.Exists(marker),
                "已取消的运行不应启动任何真实进程：脚本的标记文件绝不能出现。");
        }
        finally { Cleanup(dir); }
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static NodeCreationContext CreationContext() => new() { OnOutput = _ => { } };

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言结论 */ }
    }

    /// <summary>在临时目录里写一个真实可执行的 <c>.cmd</c> 脚本（内容保持 ASCII，避免 OEM 代码页问题）。</summary>
    private static string WriteScript(string dir, string fileName, string content)
    {
        var path = Path.Combine(dir, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>跑一条真实 git 命令并收集输出（<see cref="GitService.RunGitAsync"/> 是 internal static）。</summary>
    private static async Task<(bool Ok, List<string> Lines)> GitAsync(string repoRoot, string arguments)
    {
        var lines = new List<string>();
        var gate = new object();

        var ok = await GitService.RunGitAsync(
            repoRoot, arguments, line => { lock (gate) lines.Add(line); }, CancellationToken.None);

        lock (gate) return (ok, new List<string>(lines));
    }
}
