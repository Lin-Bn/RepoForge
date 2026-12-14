using System.Text.Json.Serialization;

namespace RepoForge.Models.Pipeline;

public sealed class MSBuildNodeConfig : NodeConfig
{
    public string ProjectPath { get; set; } = string.Empty;
    public string Configuration { get; set; } = "Debug";
    public string? Platform { get; set; }
    public string Target { get; set; } = "Build";
    public string? ExtraArguments { get; set; }
    public string Verbosity { get; set; } = "minimal";
    /// <summary>0 = 不超时（默认）；正整数时必须 10..3600 秒。</summary>
    public int TimeoutSeconds { get; set; }
    public string? OutputDirectory { get; set; }

    /// <summary>常用布尔开关的**多选**结果（如 <c>/m</c>、<c>/restore</c>、<c>/bl</c>）。</summary>
    public List<string> Switches { get; set; } = [];

    /// <summary>
    /// 运行时项目对象（P1-b）：程序化编排时直接携带活对象以保留其勾选/依赖等运行时状态；
    /// 模板 / 编辑器路径下为 null，节点按 <see cref="ProjectPath"/> 构造等价对象。不参与序列化。
    /// </summary>
    [JsonIgnore]
    public ProjectItem? Project { get; set; }

    public override ValidationResult Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(ProjectPath))
            errors.Add("Project path is required.");
        if (TimeoutSeconds != 0 && (TimeoutSeconds < 10 || TimeoutSeconds > 3600))
            errors.Add("Timeout must be between 10 and 3600 seconds.");
        return errors.Count == 0 ? ValidationResult.Ok() : ValidationResult.FailMany(errors);
    }

    public override NodeConfig Clone() => new MSBuildNodeConfig
    {
        NodeTypeId = NodeTypeId,
        ProjectPath = ProjectPath,
        Configuration = Configuration,
        Platform = Platform,
        Target = Target,
        ExtraArguments = ExtraArguments,
        Verbosity = Verbosity,
        TimeoutSeconds = TimeoutSeconds,
        OutputDirectory = OutputDirectory,
        Switches = [.. Switches]
    };
}

public sealed class GitNodeConfig : NodeConfig
{
    public string RepoRoot { get; set; } = string.Empty;

    /// <summary>远端名（如 origin）。仅当 <see cref="Branch"/> 只写了本地分支名时才用得上。</summary>
    public string Remote { get; set; } = "origin";

    public string Operation { get; set; } = "pull"; // "pull" or "fetch"
    public string? Branch { get; set; }
    public bool Prune { get; set; } = true;
    public bool FetchTags { get; set; }

    /// <summary>超时秒数；&lt;= 0 表示不超时。</summary>
    public int TimeoutSeconds { get; set; } = 300;

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(RepoRoot))
            return ValidationResult.Fail("Repo root is required.");
        if (Operation is not ("pull" or "fetch"))
            return ValidationResult.Fail("Operation must be 'pull' or 'fetch'.");
        return ValidationResult.Ok();
    }

    public override NodeConfig Clone() => new GitNodeConfig
    {
        NodeTypeId = NodeTypeId,
        RepoRoot = RepoRoot,
        Remote = Remote,
        Operation = Operation,
        Branch = Branch,
        Prune = Prune,
        FetchTags = FetchTags,
        TimeoutSeconds = TimeoutSeconds
    };
}

public sealed class GitCommitNodeConfig : NodeConfig
{
    public string RepoRoot { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(RepoRoot))
            return ValidationResult.Fail("Repo root is required.");
        return ValidationResult.Ok();
    }

    public override NodeConfig Clone() => new GitCommitNodeConfig
    {
        NodeTypeId = NodeTypeId,
        RepoRoot = RepoRoot,
        FilePath = FilePath,
        Message = Message
    };
}

public sealed class GitTagNodeConfig : NodeConfig
{
    public string RepoRoot { get; set; } = string.Empty;
    public string TagName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(RepoRoot))
            return ValidationResult.Fail("Repo root is required.");
        if (string.IsNullOrWhiteSpace(TagName))
            return ValidationResult.Fail("Tag name is required.");
        return ValidationResult.Ok();
    }

    public override NodeConfig Clone() => new GitTagNodeConfig
    {
        NodeTypeId = NodeTypeId,
        RepoRoot = RepoRoot,
        TagName = TagName,
        Message = Message
    };
}

public sealed class GitPushNodeConfig : NodeConfig
{
    public string RepoRoot { get; set; } = string.Empty;
    public bool PushTags { get; set; } = true;

    /// <summary>要推送的标签名；仅当 <see cref="PushTags"/> 为 true 且非空时才推送。</summary>
    public string? TagName { get; set; }

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(RepoRoot))
            return ValidationResult.Fail("Repo root is required.");
        return ValidationResult.Ok();
    }

    public override NodeConfig Clone() => new GitPushNodeConfig
    {
        NodeTypeId = NodeTypeId,
        RepoRoot = RepoRoot,
        PushTags = PushTags,
        TagName = TagName
    };
}

public sealed class ScriptNodeConfig : NodeConfig
{
    /// <summary>脚本文件路径（编辑器路径下由用户选择）。</summary>
    public string ScriptPath { get; set; } = string.Empty;

    /// <summary>
    /// 追加到脚本命令行的参数。编辑器路径下会映射到合成脚本项的**当前配置**键上
    /// （<see cref="ScriptEntry.Arguments"/> 是按配置名索引的字典）。
    /// </summary>
    public string? Arguments { get; set; }

    /// <summary>
    /// 程序化编排专用：参与执行的项目文件路径（键，由 <c>NodeCreationContext.ResolveProject</c> 解析）。
    /// 非空时脚本来自各项目自身的 <see cref="ProjectItem.Scripts"/>，忽略 <see cref="ScriptPath"/>。
    /// **不作为面板参数暴露**（集合类型无法由当前参数面板编辑）。
    /// </summary>
    public List<string> ProjectPaths { get; set; } = [];

    public override ValidationResult Validate()
    {
        // 程序化路径：脚本来自身已配置好的项目，无需 ScriptPath
        if (ProjectPaths.Count > 0) return ValidationResult.Ok();

        if (string.IsNullOrWhiteSpace(ScriptPath))
            return ValidationResult.Fail("Script path is required.");
        return ValidationResult.Ok();
    }

    public override NodeConfig Clone() => new ScriptNodeConfig
    {
        NodeTypeId = NodeTypeId,
        ScriptPath = ScriptPath,
        Arguments = Arguments,
        ProjectPaths = [.. ProjectPaths]
    };
}

public sealed class VersionSaveNodeConfig : NodeConfig
{
    public string? RepoRoot { get; set; }
    public string VersionFilePath { get; set; } = string.Empty;

    /// <summary>
    /// 版本号三件套：<c>null</c> 表示沿用仓库/模板中的当前值（程序化路径），
    /// 编辑器路径由 <c>VersionSaveNodeType.CreateDefaultConfig</c> 给出可用默认值。
    /// </summary>
    public int? Major { get; set; }
    public int? Minor { get; set; }
    public int? Patch { get; set; }

    /// <summary>
    /// 可选的流水线上下文 key：非空时从 <see cref="RepoForge.Pipeline.PipelineContext"/> 取
    /// <c>(Major, Minor, Patch)</c>，优先于 <see cref="Major"/>/<see cref="Minor"/>/<see cref="Patch"/>。
    /// 用于把 <c>VersionRead → VersionBump</c> 的结果直接写盘（此前 BumpedVersion 无人消费）。
    /// </summary>
    public string? VersionInputKey { get; set; }

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(VersionFilePath))
            return ValidationResult.Fail("Version file path is required.");
        return ValidationResult.Ok();
    }

    public override NodeConfig Clone() => new VersionSaveNodeConfig
    {
        NodeTypeId = NodeTypeId,
        RepoRoot = RepoRoot,
        VersionFilePath = VersionFilePath,
        Major = Major,
        Minor = Minor,
        Patch = Patch,
        VersionInputKey = VersionInputKey
    };
}

public sealed class VersionReadNodeConfig : NodeConfig
{
    public string FilePath { get; set; } = string.Empty;
    public string OutputKey { get; set; } = "CurrentVersion";

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(FilePath))
            return ValidationResult.Fail("File path is required.");
        return ValidationResult.Ok();
    }

    public override NodeConfig Clone() => new VersionReadNodeConfig
    {
        NodeTypeId = NodeTypeId,
        FilePath = FilePath,
        OutputKey = OutputKey
    };
}

public sealed class VersionBumpNodeConfig : NodeConfig
{
    public string InputKey { get; set; } = "CurrentVersion";
    public string Strategy { get; set; } = "patch"; // major, minor, patch
    public string OutputKey { get; set; } = "BumpedVersion";

    public override ValidationResult Validate() => ValidationResult.Ok();

    public override NodeConfig Clone() => new VersionBumpNodeConfig
    {
        NodeTypeId = NodeTypeId,
        InputKey = InputKey,
        Strategy = Strategy,
        OutputKey = OutputKey
    };
}
