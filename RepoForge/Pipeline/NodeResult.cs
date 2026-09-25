namespace RepoForge.Pipeline;

/// <summary>
/// 节点执行结果。携带成功/失败状态和可选的错误消息。
/// </summary>
public sealed class NodeResult
{
    public bool Success { get; }
    public string? ErrorMessage { get; }

    private NodeResult(bool success, string? errorMessage = null)
    {
        Success = success;
        ErrorMessage = errorMessage;
    }

    public static NodeResult Ok() => new(true);
    public static NodeResult Fail(string? message = null) => new(false, message);
    public static NodeResult Cancelled() => new(false, "Cancelled");
}
