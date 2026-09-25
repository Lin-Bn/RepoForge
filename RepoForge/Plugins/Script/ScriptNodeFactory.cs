using RepoForge.Pipeline;

namespace RepoForge.Plugins.Script;

/// <summary>
/// ScriptNode 工厂，由 ScriptPlugin 注册到 PluginLoader。
/// </summary>
public sealed class ScriptNodeFactory : IPipelineNodeFactory<ScriptNodeParams>
{
    public string NodeTypeId => "Script";

    public IPipelineNode Create(ScriptNodeParams parameters)
        => new ScriptNode(parameters);
}
