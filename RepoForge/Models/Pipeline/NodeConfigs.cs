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
    public int TimeoutSeconds { get; set; } = 300;
    public string? OutputDirectory { get; set; }
    public string? LogFilePath { get; set; }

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
        if (TimeoutSeconds < 10 || TimeoutSeconds > 3600)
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
        LogFilePath = LogFilePath,
        Switches = [.. Switches]
    };
}

public sealed class GitNodeConfig : NodeConfig
{
    public string RepoRoot { get; set; } = string.Empty;
    public string Operation { get; set; } = "pull"; // "pull" or "fetch"
    public string? Branch { get; set; }
    public bool Prune { get; set; } = true;
    public bool FetchTags { get; set; }
    public int TimeoutSeconds { get; set; } = 120;

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(RepoRoot))
            return ValidationResult.Fail("Repo root is required.");
        return ValidationResult.Ok();
    }

    public override NodeConfig Clone() => new GitNodeConfig
    {
        NodeTypeId = NodeTypeId,
        RepoRoot = RepoRoot,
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
        PushTags = PushTags
    };
}

public sealed class ScriptNodeConfig : NodeConfig
{
    public string ScriptPath { get; set; } = string.Empty;
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public bool ContinueOnFailure { get; set; }
    public int TimeoutSeconds { get; set; } = 600;

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(ScriptPath))
            return ValidationResult.Fail("Script path is required.");
        return ValidationResult.Ok();
    }

    public override NodeConfig Clone() => new ScriptNodeConfig
    {
        NodeTypeId = NodeTypeId,
        ScriptPath = ScriptPath,
        Arguments = Arguments,
        WorkingDirectory = WorkingDirectory,
        ContinueOnFailure = ContinueOnFailure,
        TimeoutSeconds = TimeoutSeconds
    };
}

public sealed class VersionSaveNodeConfig : NodeConfig
{
    public string? RepoRoot { get; set; }
    public string VersionFilePath { get; set; } = string.Empty;
    public int Major { get; set; }
    public int Minor { get; set; }
    public int Patch { get; set; } = 1;
    public string TagPrefix { get; set; } = "V";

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
        TagPrefix = TagPrefix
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
