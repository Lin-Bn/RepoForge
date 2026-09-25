using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

public sealed class VersionReadNodeFactory : IPipelineNodeFactory<VersionReadNodeParams>
{
    public string NodeTypeId => "VersionRead";
    public IPipelineNode Create(VersionReadNodeParams p) => new VersionReadNode(p);
}
