using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Git;
using RepoForge.Plugins.Script;
using RepoForge.Plugins.Version;
using RepoForge.Services;

namespace RepoForge.ViewModels.Pipeline;

public class PipelineWindowViewModel : ViewModelBase, IPipelineSummaryCallback
{
    private bool _isExecuting;
    private string _statusText = string.Empty;

    public PipelineCanvasViewModel Canvas { get; } = new();
    public ObservableCollection<OutputLine> OutputLines { get; } = [];
    public ObservableCollection<RunSummary> SummaryEntries { get; } = [];

    private readonly object _outputLock = new();
    private readonly object _summaryLock = new();
    private readonly BuildService _buildService = new();
    private readonly GitService _gitService = new();
    private readonly PluginLoader _pluginLoader;
    private readonly PipelineExecutor _pipelineExecutor;
    private readonly NodeTypeCatalog _nodeTypes;

    public bool IsExecuting
    {
        get => _isExecuting;
        set => SetField(ref _isExecuting, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetField(ref _statusText, value);
    }

    public ICommand ExecuteCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand LoadCommand { get; }
    public ICommand ClearOutputCommand { get; }

    public PipelineWindowViewModel()
    {
        _pluginLoader = new PluginLoader();
        _pluginLoader.Register(new BuildPlugin(_buildService));
        _pluginLoader.Register(new GitPlugin());
        _pluginLoader.Register(new ScriptPlugin());
        _pluginLoader.Register(new VersionPlugin());
        _pipelineExecutor = new PipelineExecutor(this);
        _nodeTypes = new NodeTypeCatalog(_pluginLoader.NodeTypes);
        Canvas.SetNodeTypes(_nodeTypes);

        // 始终可点击：空画布 / 无有效节点时给出明确提示，避免"按钮灰着像没反应"。
        // 用 AsyncRelayCommand 而非 RelayCommand(async …)：
        //   1) 执行期间自带重入保护，避免连点并发跑同一条流水线；
        //   2) await 语义正确，配合 ExecuteAsync 内部的 try/catch 兜底，异常不会逃逸成 async void 未观察异常。
        ExecuteCommand = new AsyncRelayCommand(ExecuteAsync, () => !IsExecuting);
        SaveCommand = new RelayCommand(SaveTemplate);
        LoadCommand = new RelayCommand(LoadTemplate);
        ClearOutputCommand = new RelayCommand(() => { lock (_outputLock) OutputLines.Clear(); });

        // Demo nodes as visual examples — NOT executable until user configures them
        AddDemoNodes();
    }

    private void AddDemoNodes()
    {
        var build = Canvas.AddNode(PipelineNodeKind.Build, 100, 80);
        build.DisplayName = "Build Project";
        // ProjectName left empty — user must configure before running

        var script = Canvas.AddNode(PipelineNodeKind.Script, 320, 160);
        script.DisplayName = "Run Script";
        // ScriptPath left empty — user must configure before running

        var git = Canvas.AddNode(PipelineNodeKind.GitPull, 540, 240);
        git.DisplayName = "Git Pull";
        // RepoRoot left empty — user must configure before running

        Canvas.Connect(build.Id, script.Id);
        Canvas.Connect(script.Id, git.Id);
        Canvas.SelectedNode = null;
    }

    private async Task ExecuteAsync()
    {
        // 约定：**每条提前返回的分支都必须留下可见输出**，否则用户会看到"点了没反应"。
        // IsExecuting 由 finally 兜底复位，避免异常后按钮永久禁用。
        try
        {
            IsExecuting = true;
            StatusText = "Running...";
            lock (_outputLock) OutputLines.Clear();
            ClearSummaries();
            AppendOutput($"[INFO] Pipeline run started · {DateTime.Now:HH:mm:ss}");

            var stages = Canvas.TopologicalStages(out var unordered);

            // 循环依赖：位置无法确定。宁可拒绝运行，也不能按错误顺序执行
            if (unordered.Count > 0)
            {
                AppendOutput($"[ERROR] 画布存在循环依赖，涉及 {unordered.Count} 个节点：" +
                             string.Join("、", unordered.Select(n => n.DisplayName)));
                AppendOutput("[ERROR] 请先断开形成环的连线，再运行。");
                StatusText = "Cyclic dependency.";
                return;
            }

            if (stages.Count == 0)
            {
                AppendOutput("[INFO] Canvas is empty — drag a node from the toolbox first.");
                StatusText = "Canvas is empty.";
                return;
            }

            // Reset run state
            foreach (var stageNodes in stages)
                foreach (var node in stageNodes)
                    node.RunSuccess = null;

            // Validate and warn
            var invalidNodes = Canvas.Nodes
                .Select(n => (Node: n, Error: n.Validate()))
                .Where(x => x.Error != null)
                .ToList();

            if (invalidNodes.Count > 0)
            {
                var result = MessageBox.Show(
                    $"{invalidNodes.Count} node(s) are not fully configured:\n\n" +
                    string.Join("\n", invalidNodes.Select(x => $"  • {x.Node.DisplayName}: {x.Error}")) +
                    "\n\nContinue with valid nodes only?",
                    "Configuration Warning",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (result != MessageBoxResult.Yes)
                {
                    AppendOutput("[INFO] Execution cancelled by user.");
                    StatusText = "Execution cancelled.";
                    return;
                }

                foreach (var (node, _) in invalidNodes)
                    node.RunSuccess = false;
            }

            var pipelineStages = new List<PipelineStage>();
            foreach (var stageNodes in stages)
            {
                var nodes = new List<IPipelineNode>();
                foreach (var model in stageNodes)
                {
                    var error = model.Validate();
                    if (error != null)
                    {
                        AppendOutput($"[SKIP] {model.DisplayName} — {error}");
                        continue;
                    }

                    var node = CreateNode(model);
                    if (node != null) nodes.Add(node);
                }
                if (nodes.Count > 0)
                    pipelineStages.Add(new PipelineStage($"Stage {pipelineStages.Count + 1}", nodes));
            }

            if (pipelineStages.Count == 0)
            {
                AppendOutput("[WARN] No executable node — nothing was run. " +
                             "Fill in the required fields (e.g. Project Path) and try again.");
                StatusText = "Nothing to run.";
                return;
            }

            AppendOutput($"[INFO] Executing {pipelineStages.Sum(s => s.Nodes.Count)} node(s) " +
                         $"in {pipelineStages.Count} stage(s).");

            var definition = new PipelineDefinition("Pipeline", pipelineStages);
            using var cts = new CancellationTokenSource();
            // 必须用 RunAsync 的返回值下结论：RunSuccess 为 null 的节点（校验不过被跳过、
            // 或取消）在计数里既不是成功也不是失败，会把「什么都没跑成」显示成 “Done — 0 succeeded, 0 failed.”
            bool succeeded = await _pipelineExecutor.RunAsync(definition, AppendOutput, cts.Token);

            int ok = Canvas.Nodes.Count(n => n.RunSuccess == true);
            int fail = Canvas.Nodes.Count(n => n.RunSuccess == false);
            int skipped = Canvas.Nodes.Count - ok - fail;
            var verdict = succeeded ? "Done" : "Finished with failures";
            var detail = $"{ok} succeeded, {fail} failed" + (skipped > 0 ? $", {skipped} skipped" : string.Empty);
            AppendOutput($"[INFO] {verdict} — {detail}.");
            StatusText = $"{verdict} — {detail}.";
        }
        catch (Exception ex)
        {
            AppendOutput($"[ERROR] {ex.GetType().Name}: {ex.Message}");
            StatusText = "Execution crashed.";
        }
        finally
        {
            IsExecuting = false;
        }
    }

    private void SaveTemplate()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save Pipeline Template",
            Filter = "Pipeline templates (*.pipeline.json)|*.pipeline.json",
            FileName = $"{Canvas.TemplateName}.pipeline",
            DefaultExt = ".pipeline.json"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            File.WriteAllText(dlg.FileName, Canvas.SerializeToJson(), System.Text.Encoding.UTF8);
            StatusText = $"Saved to {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            // 只读目录 / 被占用 / 权限不足等等：给出提示，不要让异常冒泡成「未处理异常」对话框
            AppendOutput($"[ERROR] 保存失败：{ex.Message}");
            StatusText = "Save failed.";
        }
    }

    private void LoadTemplate()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Load Pipeline Template",
            Filter = "Pipeline templates (*.pipeline.json)|*.pipeline.json|All files (*.*)|*.*",
            DefaultExt = ".pipeline.json"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            // 解析失败时 DeserializeFromJson 会抛异常，且**不会**动到现有画布
            Canvas.DeserializeFromJson(File.ReadAllText(dlg.FileName));
            StatusText = $"Loaded — {Canvas.Nodes.Count} nodes, {Canvas.Edges.Count} connections.";
        }
        catch (Exception ex)
        {
            AppendOutput($"[ERROR] 载入失败：{ex.Message}");
            StatusText = "Load failed — canvas unchanged.";
        }
    }

    private IPipelineNode? CreateNode(PipelineNodeModel model)
    {
        try
        {
            // 所有 Kind 都已迁移：统一由节点类型创建（配置驱动，宿主无节点专属代码）
            var config = model.Config;
            if (config == null)
            {
                // 旧模板会在载入时被 LegacyNodeUpgrader 升级；这里只剩「对应插件未加载」的情形
                AppendOutput($"[SKIP] {model.DisplayName} — 节点无配置（插件未加载？）。");
                return null;
            }

            var type = _nodeTypes.Get(config.NodeTypeId);
            if (type == null)
            {
                AppendOutput($"[ERROR] 未知节点类型 '{config.NodeTypeId}'。");
                return null;
            }

            return type.CreateNode(config, BuildContext());
        }
        catch (Exception ex)
        {
            AppendOutput($"[ERROR] Failed to create node '{model.DisplayName}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 为当前节点构造运行时上下文。编辑器路径不提供运行时对象集合，**也不设置「按项目分流」的回调**——
    /// 那些回调是为主窗口的每项目输出面板准备的；在这里它们与 <see cref="AppendOutput"/> 同目的地，
    /// 会让每条输出重复出现两次。
    /// </summary>
    private NodeCreationContext BuildContext() => new() { OnOutput = AppendOutput };

    /// <summary>
    /// 输出行一律**排队**到 Dispatcher（没有 <see cref="Application"/> 时直接执行）。
    /// 节点输出来自两条路径：进程输出回调（线程池）与流水线线程。原先 UI 线程上
    /// 直接执行、其它线程排队，会让先发出的行反而后显示（FIFO 被打破）；统一排队才有序。
    /// </summary>
    private void AppendOutput(string line)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            lock (_outputLock) OutputLines.Add(OutputLine.From(line));
            return;
        }

        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            () => { lock (_outputLock) OutputLines.Add(OutputLine.From(line)); });
    }

    /// <summary>
    /// 在 UI 线程上执行动作。
    /// 没有 <see cref="Application"/>（单元测试）或已在 UI 线程时直接执行，
    /// 避免 <c>Application.Current</c> 为空时的 <see cref="NullReferenceException"/>。
    /// </summary>
    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, action);
    }

    // ── IPipelineSummaryCallback ─────────────────────────────────────────

    private RunSummary? _currentRun;
    private PhaseSummary? _currentPhase;

    // 并行阶段下摘要在工作线程上回调，必须用线程安全容器
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskSummary> _activeTasks =
        new(StringComparer.OrdinalIgnoreCase);
    private int _runCounter;

    private void ClearSummaries()
    {
        lock (_summaryLock) SummaryEntries.Clear();
        _activeTasks.Clear();
        _currentRun = null;
        _currentPhase = null;
    }

    RunSummary IPipelineSummaryCallback.OnRunBegin(string runLabel)
    {
        var run = new RunSummary(++_runCounter, runLabel);
        lock (_summaryLock) SummaryEntries.Add(run);
        _currentRun = run;
        run.Start();
        return run;
    }

    PhaseSummary IPipelineSummaryCallback.OnPhaseBegin(RunSummary run, string phaseName)
    {
        var phase = new PhaseSummary(phaseName);
        lock (_summaryLock) run.Phases.Add(phase);
        _currentPhase = phase;
        return phase;
    }

    TaskSummary IPipelineSummaryCallback.OnNodeBegin(PhaseSummary phase, string nodeName, string operationType, IEnumerable<string> stepNames)
    {
        var task = new TaskSummary(nodeName, operationType);
        foreach (var sn in stepNames) task.Steps.Add(new StepSummary(sn));
        lock (_summaryLock) phase.Tasks.Add(task);
        _activeTasks[nodeName] = task;

        SetCanvasRunState(nodeName, isRunning: true, runSuccess: null);

        return task;
    }

    void IPipelineSummaryCallback.OnStepStatus(TaskSummary task, string stepName, OperationStatus status) { }

    void IPipelineSummaryCallback.OnNodeComplete(TaskSummary task, bool success)
    {
        _activeTasks.TryRemove(task.TaskLabel, out _);
        task.Complete(success);
        SetCanvasRunState(task.TaskLabel, isRunning: false, runSuccess: success);
    }

    void IPipelineSummaryCallback.OnNodeCancel(TaskSummary task)
    {
        _activeTasks.TryRemove(task.TaskLabel, out _);
        task.Cancel();
        // 取消不是失败：保持中性色，也不计入失败数
        SetCanvasRunState(task.TaskLabel, isRunning: false, runSuccess: null);
    }

    void IPipelineSummaryCallback.OnNodeSkip(TaskSummary task, string? reason)
    {
        _activeTasks.TryRemove(task.TaskLabel, out _);
        task.Skip(reason);
        // 跳过的节点根本没执行 → 不能画成失败（否则前序失败会把后续节点全部染红并虚增失败数）
        SetCanvasRunState(task.TaskLabel, isRunning: false, runSuccess: null);
    }

    void IPipelineSummaryCallback.OnPhaseComplete(PhaseSummary phase) => phase.CompleteFromTasks();
    void IPipelineSummaryCallback.OnRunComplete(RunSummary run) => run.CompleteFromPhases();

    /// <summary>把节点执行状态映射回画布节点（需在 UI 线程上修改绑定对象）。</summary>
    private void SetCanvasRunState(string nodeLabel, bool isRunning, bool? runSuccess)
        => OnUi(() =>
        {
            var canvasNode = Canvas.Nodes.FirstOrDefault(n => n.DisplayName == nodeLabel);
            if (canvasNode == null) return;

            canvasNode.IsRunning = isRunning;
            canvasNode.RunSuccess = runSuccess;
        });
}
