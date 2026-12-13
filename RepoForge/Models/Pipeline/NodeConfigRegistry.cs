using System.Collections.Concurrent;

namespace RepoForge.Models.Pipeline;

/// <summary>
/// 节点配置类型的序列化注册表：把模板里的 <c>$type</c> 判别符映射到具体的 <see cref="NodeConfig"/> 子类。
/// <para>
/// 内置的 9 种配置在静态构造里登记；外部插件通过 <see cref="Pipeline.INodeType.ConfigType"/>
/// （或默认配置的运行时类型）在注册节点类型时自动登记，因此**新增配置类型不再需要改 <see cref="NodeConfig"/>**。
/// </para>
/// <para>
/// 判别符与历史模板里的 <c>$type</c> 必须保持一致（如 <c>MSBuild</c> / <c>VersionSave</c>），
/// 否则旧模板会读不出来。
/// </para>
/// </summary>
public static class NodeConfigRegistry
{
    private static readonly ConcurrentDictionary<string, Type> ByDiscriminator =
        new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<Type, string> ByType = new();

    static NodeConfigRegistry()
    {
        // 与 Step 1 时代写下的 $type 完全一致，保证旧模板可读
        Register("MSBuild", typeof(MSBuildNodeConfig));
        Register("Git", typeof(GitNodeConfig));
        Register("GitCommit", typeof(GitCommitNodeConfig));
        Register("GitTag", typeof(GitTagNodeConfig));
        Register("GitPush", typeof(GitPushNodeConfig));
        Register("Script", typeof(ScriptNodeConfig));
        Register("VersionSave", typeof(VersionSaveNodeConfig));
        Register("VersionRead", typeof(VersionReadNodeConfig));
        Register("VersionBump", typeof(VersionBumpNodeConfig));
    }

    /// <summary>已登记的配置类型数量（诊断用）。</summary>
    internal static int Count => ByDiscriminator.Count;

    /// <summary>
    /// 登记一个判别符与配置类型的映射。重复登记同一对是幂等的；
    /// 同一判别符指向不同配置类型会抛异常（否则模板会静默解析成错误的类型）。
    /// </summary>
    public static void Register(string discriminator, Type configType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(discriminator);
        ArgumentNullException.ThrowIfNull(configType);

        if (!typeof(NodeConfig).IsAssignableFrom(configType) || configType.IsAbstract)
            throw new ArgumentException(
                $"{configType.FullName} 必须是非抽象的 {nameof(NodeConfig)} 子类。", nameof(configType));

        var key = discriminator.Trim();
        var existing = ByDiscriminator.GetOrAdd(key, configType);
        if (existing != configType)
            throw new InvalidOperationException(
                $"配置判别符 \"{key}\" 已被 {existing.Name} 占用，无法登记 {configType.Name}。");

        // 同一配置类型可能被多个判别符指向（例如插件复用内置配置）；序列化时用先登记的那个
        ByType.TryAdd(configType, key);
    }

    /// <summary>按判别符解析配置类型。</summary>
    public static bool TryResolve(string? discriminator, out Type? configType)
    {
        var key = discriminator?.Trim();
        if (!string.IsNullOrEmpty(key) && ByDiscriminator.TryGetValue(key, out var resolved))
        {
            configType = resolved;
            return true;
        }

        configType = null;
        return false;
    }

    /// <summary>取得配置类型序列化时使用的判别符；未登记时返回 <c>null</c>。</summary>
    public static string? GetDiscriminator(Type configType)
        => ByType.TryGetValue(configType, out var discriminator) ? discriminator : null;

    /// <summary>
    /// 注销一个判别符（仅当它仍映射到给定配置类型时）。
    /// 插件卸载后必须调用，否则同名判别符的新版插件会注册失败、旧类型也会拖住可卸载 ALC。
    /// </summary>
    public static void Unregister(string discriminator, Type configType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(discriminator);
        ArgumentNullException.ThrowIfNull(configType);

        var key = discriminator.Trim();
        if (!ByDiscriminator.TryGetValue(key, out var mapped) || mapped != configType)
            return;
        ByDiscriminator.TryRemove(key, out _);

        // 序列化用的反向映射不能指向已注销的判别符：
        // 若被注销的正好是 ByType 当前值，就改指到仍存活的任一判别符；没有则清除。
        if (ByType.TryGetValue(configType, out var current) &&
            string.Equals(current, key, StringComparison.Ordinal))
        {
            var remaining = ByDiscriminator
                .Where(kv => kv.Value == configType)
                .Select(kv => kv.Key)
                .FirstOrDefault();

            if (remaining != null) ByType[configType] = remaining;
            else ByType.TryRemove(configType, out _);
        }
    }
}
