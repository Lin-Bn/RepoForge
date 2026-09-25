using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace RepoForge.Models.Pipeline;

public enum PortDirection { Input, Output }

public enum PipelineNodeKind
{
    MSBuild,       // MSBuild 编译
    Build = MSBuild, // [兼容别名]
    Git,           // Git pull/fetch（参数化）
    GitPull,       // [兼容旧版]
    GitFetch,      // [兼容旧版]
    GitCommit,     // git commit
    GitTag,        // git tag
    GitPush,       // git push
    Script,        // 执行脚本
    VersionSave,   // 版本文件写入
    Version = VersionSave, // [兼容别名]
    VersionRead,   // 读取版本
    VersionBump    // 递增版本
}

public sealed class PortModel
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string Label { get; init; } = string.Empty;
    public PortDirection Direction { get; init; }
    internal double NodeX { get; set; }
    internal double NodeY { get; set; }
    internal double NodeW { get; set; }
    internal double NodeH { get; set; }

    public double X => Direction == PortDirection.Input ? NodeX : NodeX + NodeW;
    public double Y => NodeY + NodeH / 2;
}

public sealed class PipelineEdgeModel
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string SourceNodeId { get; init; } = string.Empty;
    public string TargetNodeId { get; init; } = string.Empty;
}

/// <summary>画布上的可拖拽节点，支持属性变更通知以驱动 WPF 绑定更新。</summary>
public sealed class PipelineNodeModel : INotifyPropertyChanged
{
    private double _x, _y;
    private bool _isSelected;
    private bool _isRunning;
    private bool? _runSuccess;
    private string _displayName = string.Empty;
    private NodeConfig? _config;

    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public PipelineNodeKind Kind { get; init; }

    /// <summary>
    /// 由节点类型驱动的配置（来自 <see cref="RepoForge.Pipeline.INodeType.CreateDefaultConfig"/>）。
    /// 非 null 表示该节点已迁移：属性面板走数据驱动、校验与建节点均委托给节点类型。
    /// </summary>
    public NodeConfig? Config
    {
        get => _config;
        set
        {
            if (ReferenceEquals(_config, value)) return;
            _config = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasConfig));
        }
    }

    /// <summary>是否由节点类型驱动（数据驱动属性面板的开关）。</summary>
    [JsonIgnore]   // 派生自 Config，落盘只会产生噪声
    public bool HasConfig => _config != null;

    public string DisplayName
    {
        get => _displayName;
        set { if (_displayName != value) { _displayName = value; OnPropertyChanged(); } }
    }

    public double X
    {
        get => _x;
        set { if (!Equals(_x, value)) { _x = value; OnPropertyChanged(); } }
    }

    public double Y
    {
        get => _y;
        set { if (!Equals(_y, value)) { _y = value; OnPropertyChanged(); } }
    }

    // ↓ 以下三项是**会话内瞬态状态**（选中 / 执行中 / 上次结果），不随模板持久化：
    //   载入模板时若还原 IsSelected=true，会出现"节点看似选中但 SelectedNode 为空"的不一致。
    [JsonIgnore]
    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    [JsonIgnore]
    public bool IsRunning
    {
        get => _isRunning;
        set { if (_isRunning != value) { _isRunning = value; OnPropertyChanged(); } }
    }

    [JsonIgnore]
    public bool? RunSuccess
    {
        get => _runSuccess;
        set { if (_runSuccess != value) { _runSuccess = value; OnPropertyChanged(); } }
    }

    private string? _projectName;
    private string _configuration = "Debug";
    private string? _platform;
    private string _target = "Build";
    private string? _extraArgs;
    private string _verbosity = "minimal";
    private int _timeoutSeconds = 300;
    private string? _repoRoot;
    private string? _scriptPath;
    private string? _scriptArgs;
    private string? _versionFilePath;
    private string? _versionTagName;
    private string? _message;

    // —— 类型专属配置 ——
    // MSBuild
    public string? ProjectName
    {
        get => _projectName;
        set { if (_projectName != value) { _projectName = value; OnPropertyChanged(); } }
    }
    public string Configuration
    {
        get => _configuration;
        set { if (_configuration != value) { _configuration = value; OnPropertyChanged(); } }
    }
    public string? Platform
    {
        get => _platform;
        set { if (_platform != value) { _platform = value; OnPropertyChanged(); } }
    }
    public string Target
    {
        get => _target;
        set { if (_target != value) { _target = value; OnPropertyChanged(); } }
    }
    public string? ExtraArgs
    {
        get => _extraArgs;
        set { if (_extraArgs != value) { _extraArgs = value; OnPropertyChanged(); } }
    }
    public string Verbosity
    {
        get => _verbosity;
        set { if (_verbosity != value) { _verbosity = value; OnPropertyChanged(); } }
    }
    public int TimeoutSeconds
    {
        get => _timeoutSeconds;
        set { if (_timeoutSeconds != value) { _timeoutSeconds = value; OnPropertyChanged(); } }
    }
    public bool DoRebuild { get; set; }
    // Git
    public string? RepoRoot
    {
        get => _repoRoot;
        set { if (_repoRoot != value) { _repoRoot = value; OnPropertyChanged(); } }
    }
    public bool Prune { get; set; } = true;
    // Script
    public string? ScriptPath
    {
        get => _scriptPath;
        set { if (_scriptPath != value) { _scriptPath = value; OnPropertyChanged(); } }
    }
    public string? ScriptArgs
    {
        get => _scriptArgs;
        set { if (_scriptArgs != value) { _scriptArgs = value; OnPropertyChanged(); } }
    }
    // Version
    public string? VersionFilePath
    {
        get => _versionFilePath;
        set { if (_versionFilePath != value) { _versionFilePath = value; OnPropertyChanged(); } }
    }
    public string? VersionTagName
    {
        get => _versionTagName;
        set { if (_versionTagName != value) { _versionTagName = value; OnPropertyChanged(); } }
    }
    // GitCommit / GitTag
    public string? Message
    {
        get => _message;
        set { if (_message != value) { _message = value; OnPropertyChanged(); } }
    }
    // ↓ 端口位置由 X/Y + 画布常量推导，属**派生值**，无需落盘（且无 setter，反序列化时本就忽略）
    [JsonIgnore]
    public PortModel InputPort => new()
    {
        Label = "in", Direction = PortDirection.Input,
        NodeX = _x, NodeY = _y, NodeW = 152, NodeH = 82
    };

    [JsonIgnore]
    public PortModel OutputPort => new()
    {
        Label = "out", Direction = PortDirection.Output,
        NodeX = _x, NodeY = _y, NodeW = 152, NodeH = 82
    };

    /// <summary>返回 null 表示配置完整，否则返回缺失的字段描述。</summary>
    public string? Validate()
    {
        // 已迁移节点：校验完全委托给配置（其实现由节点类型提供）
        if (_config != null)
        {
            var result = _config.Validate();
            return result.IsValid ? null : string.Join("; ", result.Errors);
        }

        return Kind switch
        {
            PipelineNodeKind.MSBuild or PipelineNodeKind.Build
                when string.IsNullOrWhiteSpace(ProjectName)
                => "Project name/path not configured.",
            PipelineNodeKind.Git or PipelineNodeKind.GitPull or PipelineNodeKind.GitFetch
                or PipelineNodeKind.GitCommit or PipelineNodeKind.GitPush
                when string.IsNullOrWhiteSpace(RepoRoot)
                => "Repo root not configured.",
            PipelineNodeKind.GitTag when string.IsNullOrWhiteSpace(RepoRoot)
                => "Repo root not configured.",
            PipelineNodeKind.Script when string.IsNullOrWhiteSpace(ScriptPath)
                => "Script path not configured.",
            PipelineNodeKind.VersionSave or PipelineNodeKind.Version
                when string.IsNullOrWhiteSpace(VersionFilePath) && string.IsNullOrWhiteSpace(RepoRoot)
                => "Version file path or repo root not configured.",
            PipelineNodeKind.VersionRead or PipelineNodeKind.VersionBump
                => null, // 不需要特殊配置
            _ => null
        };
    }

    public PipelineNodeModel Clone()
    {
        return new PipelineNodeModel
        {
            Id = Id,
            Kind = Kind,
            _config = _config?.Clone(),
            _displayName = _displayName,
            _x = _x,
            _y = _y,
            ProjectName = ProjectName,
            Configuration = Configuration,
            Platform = Platform,
            Target = Target,
            ExtraArgs = ExtraArgs,
            Verbosity = Verbosity,
            TimeoutSeconds = TimeoutSeconds,
            DoRebuild = DoRebuild,
            RepoRoot = RepoRoot,
            Prune = Prune,
            ScriptPath = ScriptPath,
            ScriptArgs = ScriptArgs,
            VersionFilePath = VersionFilePath,
            VersionTagName = VersionTagName,
            Message = Message
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>WPF-friendly toolbox item (named tuple fields aren't bindable in WPF).</summary>
public sealed class ToolboxItem
{
    public PipelineNodeKind Kind { get; init; }
    public string Label { get; init; } = string.Empty;
    public string Color { get; init; } = "#888888";
}
