using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

public sealed class VersionBumpNodeFactory : IPipelineNodeFactory<VersionBumpNodeParams>
{
    public string NodeTypeId => "VersionBump";
    public IPipelineNode Create(VersionBumpNodeParams p) => new VersionBumpNode(p);
}
