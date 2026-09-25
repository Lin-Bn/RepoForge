namespace RepoForge.Plugins.Script;

/// <summary>
/// 内置 Script 插件。向宿主注册 <see cref="ScriptNodeType"/>。
/// </summary>
public sealed class ScriptPlugin : IPlugin
{
    public string Id => "RepoForge.Plugins.Script";
    public string DisplayName => "Script";

    public void Activate(IPluginRegistry registry)
    {
        registry.RegisterNodeType(new ScriptNodeType());
    }
}
