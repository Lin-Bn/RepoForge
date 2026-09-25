namespace RepoForge.Pipeline;

/// <summary>
/// 可选接口：节点实现此接口以声明其操作类型（字符串标识，如 "MSBuild", "Git", "Script"）。
/// </summary>
public interface IOperationTypeProvider
{
    string OperationType { get; }
}

/// <summary>
/// 可选接口：节点实现此接口以预先声明其子步骤名称列表（用于 Summary 树预填充）。
/// </summary>
public interface IStepNamesProvider
{
    IEnumerable<string> StepNames { get; }
}
