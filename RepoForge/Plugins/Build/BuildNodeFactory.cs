using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Build;

public sealed class BuildNodeFactory : IPipelineNodeFactory<SingleProjectBuildNodeParams>
{
    private readonly BuildService _buildService;

    public string NodeTypeId => "Build";

    public BuildNodeFactory(BuildService buildService)
    {
        _buildService = buildService;
    }

    public IPipelineNode Create(SingleProjectBuildNodeParams parameters)
        => new MSBuildNode(_buildService, parameters);
}
