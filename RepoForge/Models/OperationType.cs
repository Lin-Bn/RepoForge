namespace RepoForge.Models;

/// <summary>Categorises an operation for summary display and per-project log routing.</summary>
public enum OperationType
{
    Build,
    Script,
    GitPull,
    Version
}

/// <summary>Lifecycle status of a single operation shown in the summary panel.</summary>
public enum OperationStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Cancelled,
    Skipped
}
