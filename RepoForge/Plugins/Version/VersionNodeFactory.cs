using RepoForge.Models;
using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

/// <summary>
/// 创建 <see cref="VersionNode"/> 的工厂。
/// </summary>
public sealed class VersionNodeFactory : IPipelineNodeFactory<VersionNodeParams>
{
    public string NodeTypeId => "Version";

    public IPipelineNode Create(VersionNodeParams parameters) => new VersionNode(parameters);
}
