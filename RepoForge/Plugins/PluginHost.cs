using System.IO;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Git;
using RepoForge.Plugins.Script;
using RepoForge.Plugins.Version;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins;

/// <summary>
/// 应用级插件宿主：进程内**只加载一次**内置插件与 <c>plugins\</c> 目录，
/// 主窗口与画布编辑器共用同一份 <see cref="PluginLoader"/> 与 <see cref="NodeTypeCatalog"/>。
/// <para>
/// 之前两个窗口各自 <c>new PluginLoader()</c> 并各自扫描目录：外部 DLL 会被加载两次
/// （两个可卸载 ALC），而且"给主窗口加一个内置插件"要改两处，漏一处就只在一边生效。
/// </para>
/// </summary>
public sealed class PluginHost
{
    private static readonly Lazy<PluginHost> LazyShared = new(() => new PluginHost(scanPluginsDirectory: true));

    /// <summary>进程内共享实例。</summary>
    public static PluginHost Shared => LazyShared.Value;

    private PluginHost(bool scanPluginsDirectory)
    {
        Loader = new PluginLoader();
        Loader.Register(new BuildPlugin(new BuildService()));
        Loader.Register(new GitPlugin());
        Loader.Register(new ScriptPlugin());
        Loader.Register(new VersionPlugin());

        if (scanPluginsDirectory)
            Loader.LoadFromDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plugins"));

        // 注册顺序快照：工具箱、属性面板、建节点都从这里取
        NodeTypes = new NodeTypeCatalog(Loader.NodeTypes);
    }

    /// <summary>唯一的插件加载器（含外部 DLL 的 ALC 生命周期）。</summary>
    public PluginLoader Loader { get; }

    /// <summary>节点类型目录（启动时的注册快照）。</summary>
    public NodeTypeCatalog NodeTypes { get; }
}
