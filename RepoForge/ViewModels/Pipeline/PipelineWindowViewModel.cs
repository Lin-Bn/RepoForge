using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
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
using RepoForge.Views;
using RepoForge.Services;

namespace RepoForge.ViewModels.Pipeline;

public class PipelineWindowViewModel : ViewModelBase
{
    private bool _isExecuting;
    private string _statusText = string.Empty;
    private bool _isDirty;
    private bool _suppressDirty;

    public PipelineCanvasViewModel Canvas { get; } = new();
    public ObservableCollection<OutputLine> OutputLines { get; } = [];
    /// <summary>Summary 树的运行列表（投影器持有；名字保持不变以兼容既有绑定）。</summary>
    public ObservableCollection<RunSummary> SummaryEntries => _summaryProjector.Runs;

    private readonly object _outputLock = new();
    private readonly PipelineRunProjector _summaryProjector;
    private readonly GitService _gitService = new();
    private readonly PluginLoader _pluginLoader;
    private readonly PipelineExecutor _pipelineExecutor;
    private readonly NodeTypeCatalog _nodeTypes;

    /// <summary>Summary 投影器（测试用）。</summary>
    internal PipelineRunProjector SummaryProjector => _summaryProjector;

    /// <summary>当前工作区的模板目录（保存/打开模板时的默认位置）。null = 不干预对话框初始目录。</summary>
    private readonly string? _templateDirectory;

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

    /// <summary>画布/节点是否被修改且尚未保存（关闭窗口前用于确认）。</summary>
    public bool IsDirty
    {
        get => _isDirty;
        private set => SetField(ref _isDirty, value);
    }

    public ICommand ExecuteCommand { get; }
    public ICommand RunSelectedCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand LoadCommand { get; }
    public ICommand ClearOutputCommand { get; }

    /// <summary>节点类型目录（测试/诊断用）。</summary>
    internal NodeTypeCatalog NodeTypes => _nodeTypes;

    /// <summary>运行中取消用；每次运行新建，结束后释放。</summary>
    private CancellationTokenSource? _cts;

    /// <param name="pluginLoader">测试用：注入插件加载器（此时不注册内置插件、不扫描 plugins 目录）。</param>
    /// <param name="addDemoNodes">
    /// 测试用：为 true 时注入三个示例节点（Build / Script / Git Pull）。
    /// 生产路径必须保持 false —— 真实用户打开编辑器应是空画布，由空态引导提示如何添加节点；
    /// 示例节点只是可视化样例、未配置前不可执行，注入进产品会让用户误以为模板已就绪。
    /// </param>
    public PipelineWindowViewModel(string? templateDirectory = null,
        PluginLoader? pluginLoader = null, bool addDemoNodes = false)
    {
        _templateDirectory = string.IsNullOrWhiteSpace(templateDirectory) ? null : templateDirectory;
        // 画布显示名可能与节点名不同（同名节点也必须能分别显示），由投影器统一取显示名
        _summaryProjector = new PipelineRunProjector { TaskLabel = LabelForNode };
        _summaryProjector.NodeStarted += OnSummaryNodeStarted;
        _summaryProjector.NodeSettled += OnSummaryNodeSettled;
        // 默认用应用级共享宿主（与主窗口同一份加载器/目录）；测试可注入独立加载器
        _pluginLoader = pluginLoader ?? PluginHost.Shared.Loader;
        _pipelineExecutor = new PipelineExecutor(_summaryProjector);
        _nodeTypes = pluginLoader == null
            ? PluginHost.Shared.NodeTypes
            : new NodeTypeCatalog(_pluginLoader.NodeTypes);
        Canvas.SetNodeTypes(_nodeTypes);
        SubscribeCanvasChanges();

        // 始终可点击：空画布 / 无有效节点时给出明确提示，避免"按钮灰着像没反应"。
        // 用 AsyncRelayCommand 而非 RelayCommand(async …)：
        //   1) 执行期间自带重入保护，避免连点并发跑同一条流水线；
        //   2) await 语义正确，配合 ExecuteAsync 内部的 try/catch 兜底，异常不会逃逸成 async void 未观察异常。
        ExecuteCommand = new AsyncRelayCommand(() => ExecuteAsync(), () => !IsExecuting);
        RunSelectedCommand = new AsyncRelayCommand(() => ExecuteAsync(selectedOnly: true), () => !IsExecuting);
        StopCommand = new RelayCommand(StopExecution, () => IsExecuting);
        SaveCommand = new RelayCommand(SaveTemplate);
        LoadCommand = new RelayCommand(LoadTemplate);
        ClearOutputCommand = new RelayCommand(() => { lock (_outputLock) OutputLines.Clear(); });

        // Demo nodes as visual examples — NOT executable until user configures them
        if (addDemoNodes) AddDemoNodes();
    }

    private void SubscribeCanvasChanges()
    {
        Canvas.PropertyChanged += OnCanvasPropertyChanged;
        Canvas.Nodes.CollectionChanged += OnNodesCollectionChanged;
        Canvas.Edges.CollectionChanged += (_, _) => MarkDirty();
        foreach (var node in Canvas.Nodes) node.PropertyChanged += OnNodePropertyChanged;
    }

    private void OnCanvasPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 执行模式/并发/模板名/视口等改动都算「未保存」
        MarkDirty();
    }

    private void OnNodesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
            foreach (PipelineNodeModel node in e.OldItems) node.PropertyChanged -= OnNodePropertyChanged;
        if (e.NewItems != null)
            foreach (PipelineNodeModel node in e.NewItems) node.PropertyChanged += OnNodePropertyChanged;
        MarkDirty();
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e) => MarkDirty();

    private void MarkDirty()
    {
        if (!_suppressDirty) IsDirty = true;
    }

    private void AddDemoNodes()
    {
        _suppressDirty = true;
        try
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
        finally
        {
            _suppressDirty = false;
            IsDirty = false;
        }
    }

    internal async Task ExecuteAsync(bool selectedOnly = false)
    {
        // 约定：**每条提前返回的分支都必须留下可见输出**，否则用户会看到"点了没反应"。
        // IsExecuting 由 finally 兜底复位，避免异常后按钮永久禁用。
        try
        {
            IsExecuting = true;
            StatusText = "Running...";
            lock (_outputLock) OutputLines.Clear();
            ClearSummaries();
            _modelOfNode.Clear();   // 本次运行会重新创建节点对象，旧映射不再需要
            AppendOutput($"[INFO] Pipeline run started · {DateTime.Now:HH:mm:ss}");

            var startNodeId = selectedOnly ? Canvas.SelectedNode?.Id : null;
            if (selectedOnly && startNodeId == null)
            {
                AppendOutput("[WARN] 请先在画布上选中一个节点，再使用「Run Selected」。");
                StatusText = "Select a node first.";
                return;
            }

            var stages = Canvas.TopologicalStagesFor(startNodeId, out var unordered);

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

            // 部分运行只校验/统计被选中的那部分，避免无关的未配置节点弹出警告
            var stageNodeList = stages.SelectMany(s => s).ToList();

            // Validate and warn
            var invalidNodes = stageNodeList
                .Select(n => (Node: n, Error: n.Validate()))
                .Where(x => x.Error != null)
                .ToList();

            if (invalidNodes.Count > 0)
            {
                var result = AppMessageBox.Show(
                    null,
                    $"{invalidNodes.Count} 个节点尚未配置完整：\n\n" +
                    string.Join("\n", invalidNodes.Select(x => $"  • {x.Node.DisplayName}: {x.Error}")) +
                    "\n\n只继续运行配置完整的节点吗？",
                    "配置警告",
                    AppMessageSeverity.Warning,
                    AppMessageButtons.YesNo);

                if (result != AppMessageResult.Primary)
                {
                    AppendOutput("[INFO] 用户取消了执行。");
                    StatusText = "已取消执行。";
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
                    pipelineStages.Add(new PipelineStage($"Stage {pipelineStages.Count + 1}", nodes)
                    {
                        ExecutionMode = Canvas.ExecutionMode,
                        MaxParallelism = Canvas.MaxParallelism,
                        ContinueOnFailure = Canvas.ContinueOnFailure
                    });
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
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            // 必须用 RunAsync 的返回值下结论：RunSuccess 为 null 的节点（校验不过被跳过、
            // 或取消）在计数里既不是成功也不是失败，会把「什么都没跑成」显示成 “Done — 0 succeeded, 0 failed.”
            bool succeeded = await _pipelineExecutor.RunAsync(definition, AppendOutput, token);

            int ok = stageNodeList.Count(n => n.RunSuccess == true);
            int fail = stageNodeList.Count(n => n.RunSuccess == false);
            int skipped = stageNodeList.Count - ok - fail;
            var cancelled = token.IsCancellationRequested;
            var verdict = cancelled ? "Cancelled" : succeeded ? "Done" : "Finished with failures";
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
            _cts?.Dispose();
            _cts = null;
            IsExecuting = false;
        }
    }

    /// <summary>取消当前运行（与主窗口的 Cancel 同语义：取消不算成功）。</summary>
    private void StopExecution()
    {
        if (!IsExecuting) return;
        StatusText = "Cancelling...";
        AppendOutput("[INFO] Cancelling — waiting for running nodes to stop...");
        _cts?.Cancel();
    }

    private void SaveTemplate()
    {
        if (_templateDirectory != null)
        {
            try { Directory.CreateDirectory(_templateDirectory); } catch { /* 目录不可建时退回系统默认 */ }
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存流水线模板",
            Filter = "流水线模板 (*.pipeline.json)|*.pipeline.json",
            FileName = $"{Canvas.TemplateName}.pipeline",
            DefaultExt = ".pipeline.json",
            InitialDirectory = _templateDirectory ?? string.Empty
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            File.WriteAllText(dlg.FileName, Canvas.SerializeToJson(), System.Text.Encoding.UTF8);
            StatusText = $"Saved to {Path.GetFileName(dlg.FileName)}";
            IsDirty = false;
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
            Title = "载入流水线模板",
            Filter = "流水线模板 (*.pipeline.json)|*.pipeline.json|所有文件 (*.*)|*.*",
            DefaultExt = ".pipeline.json",
            InitialDirectory = _templateDirectory != null && Directory.Exists(_templateDirectory)
                ? _templateDirectory
                : string.Empty
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            // 解析失败时 DeserializeFromJson 会抛异常，且**不会**动到现有画布
            LoadFromJson(File.ReadAllText(dlg.FileName));
            StatusText = $"Loaded — {Canvas.Nodes.Count} nodes, {Canvas.Edges.Count} connections.";
        }
        catch (Exception ex)
        {
            AppendOutput($"[ERROR] 载入失败：{ex.Message}");
            StatusText = "Load failed — canvas unchanged.";
        }
    }

    /// <summary>载入模板并重置脏标记（测试直接调用，避免弹文件对话框）。</summary>
    internal void LoadFromJson(string json)
    {
        _suppressDirty = true;
        try { Canvas.DeserializeFromJson(json); }
        finally { _suppressDirty = false; }
        IsDirty = false;
    }

    /// <summary>
    /// 用画布节点创建可执行节点。同时记下「节点对象 → 画布模型」的对应关系：
    /// 运行状态必须按对象回写，因为画布上两个节点完全可以同名（同一工程 / 同一脚本）。
    /// </summary>
    internal IPipelineNode? CreateNode(PipelineNodeModel model)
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

            var node = type.CreateNode(config, BuildContext());
            _modelOfNode[node] = model;
            return node;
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

    // ── Summary 投影 → 画布状态 ───────────────────────────────────────────
    /// <summary>节点对象 → 画布模型（本次运行创建的可执行节点）。按对象身份回写状态，不靠名字。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IPipelineNode, PipelineNodeModel> _modelOfNode = new();

    /// <summary>正在执行的节点对应的画布模型（按 TaskSummary 实例索引，重名不冲突）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<TaskSummary, PipelineNodeModel> _modelOfTask = new();

    private void ClearSummaries()
    {
        _summaryProjector.Clear();
        _modelOfTask.Clear();
    }

    /// <summary>按显示名找画布节点（仅供无法拿到节点对象的兼容调用；重名时会命中第一个）。</summary>
    private PipelineNodeModel? FindCanvasNodeByName(string label)
        => Canvas.Nodes.FirstOrDefault(n => n.DisplayName == label);

    /// <summary>画布节点显示名优先（同名节点的任务标签因此可读），拿不到模型时退回节点名。</summary>
    private string LabelForNode(IPipelineNode node)
        => _modelOfNode.TryGetValue(node, out var model) ? model.DisplayName : node.Name;

    /// <summary>节点开始执行 → 画布上点亮「运行中」。</summary>
    private void OnSummaryNodeStarted(IPipelineNode node, TaskSummary task)
    {
        var model = _modelOfNode.TryGetValue(node, out var m) ? m : FindCanvasNodeByName(node.Name);
        if (model != null) _modelOfTask[task] = model;

        SetCanvasRunState(model, isRunning: true, runSuccess: null);
    }

    /// <summary>节点结算 → 回写画布结果色。取消 / 跳过都保持中性（既不是成功也不是失败）。</summary>
    private void OnSummaryNodeSettled(IPipelineNode node, TaskSummary task, NodeSettlement settlement)
    {
        var model = TakeModel(task);
        SetCanvasRunState(model, isRunning: false, runSuccess: settlement switch
        {
            NodeSettlement.Succeeded => true,
            NodeSettlement.Failed    => false,
            _                        => (bool?)null   // Cancelled / Skipped
        });
    }

    /// <summary>取出该任务对应的画布模型并清掉记录；取不到时退回按名字匹配。</summary>
    private PipelineNodeModel? TakeModel(TaskSummary task)
    {
        if (_modelOfTask.TryRemove(task, out var model)) return model;
        return FindCanvasNodeByName(task.TaskLabel);
    }

    /// <summary>把节点执行状态映射回画布节点（需在 UI 线程上修改绑定对象）。</summary>
    private void SetCanvasRunState(PipelineNodeModel? canvasNode, bool isRunning, bool? runSuccess)
        => OnUi(() =>
        {
            if (canvasNode == null) return;

            canvasNode.IsRunning = isRunning;
            canvasNode.RunSuccess = runSuccess;
        });
}
