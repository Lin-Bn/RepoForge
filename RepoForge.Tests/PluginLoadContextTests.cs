using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using RepoForge.Plugins;

namespace RepoForge.Tests;

/// <summary>
/// 插件依赖 ALC 解析：
/// <list type="bullet">
/// <item><see cref="PluginLoadContext"/> 对宿主/框架程序集返回 null（共享默认上下文），
/// 对依赖在插件目录及子目录里做确定性探测。</item>
/// <item><see cref="PluginLoader.LoadFromDirectory"/> 仍只扫顶层 DLL，依赖可来自子目录，
/// 非插件 DLL 与加载失败的 DLL 仍被跳过。</item>
/// </list>
/// </summary>
[TestClass]
public class PluginLoadContextTests
{
    private const string FixturePluginId = "RepoForge.Tests.FixturePlugin";

    // ── 宿主/框架程序集共享 ────────────────────────────────────────────────

    [TestMethod]
    public void HostAndFrameworkAssemblies_AreLeftToDefaultContext()
    {
        using var temp = new TempPluginDirectory();
        var context = new PluginLoadContext(Path.Combine(temp.Root, "Fixture.Plugin.dll"));

        string[] sharedNames =
        [
            "RepoForge", "System", "System.Runtime", "System.Private.CoreLib",
            "mscorlib", "netstandard", "PresentationFramework", "PresentationCore",
            "WindowsBase", "Microsoft.Win32.Registry",
        ];

        foreach (var name in sharedNames)
        {
            Assert.IsTrue(PluginLoadContext.ShouldUseDefaultContext(new AssemblyName(name)),
                $"{name} 应交给默认上下文解析，避免出现第二套宿主/框架类型。");
            Assert.IsNull(context.ResolveAssemblyPath(new AssemblyName(name)),
                $"{name} 不应被插件目录探测接管。");
        }

        // 宿主程序集确实由默认上下文提供（插件里 IsAssignableFrom(IPlugin) 才能成立）
        var hostFromDefault = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("RepoForge"));
        Assert.AreSame(typeof(PluginLoader).Assembly, hostFromDefault,
            "宿主程序集必须来自默认上下文本身。");

        var probe = new LoadProbe(Path.Combine(temp.Root, "Fixture.Plugin.dll"));
        Assert.IsNull(probe.InvokeLoad(new AssemblyName("RepoForge")),
            "Load(RepoForge) 必须返回 null，让运行时回落到默认上下文。");
    }

    [TestMethod]
    public void NonSharedAssemblyNames_AreNotTreatedAsHost()
    {
        // "RepoForge.Plugins.Sample" 是插件自己的程序集，不能被 "RepoForge" 前缀误判成宿主
        Assert.IsFalse(PluginLoadContext.ShouldUseDefaultContext(new AssemblyName("RepoForge.Plugins.Sample")));
        Assert.IsFalse(PluginLoadContext.ShouldUseDefaultContext(new AssemblyName("Newtonsoft.Json")));
        Assert.IsFalse(PluginLoadContext.ShouldUseDefaultContext(new AssemblyName("MyPlugin.Dependency")));
    }

    // ── 子目录依赖解析 ─────────────────────────────────────────────────────

    [TestMethod]
    public void SubdirectoryDependency_IsResolvedAndLoadedIntoPluginContext()
    {
        var dependencyPath = FindAvailableDependencyDll();
        var dependencyName = AssemblyName.GetAssemblyName(dependencyPath).Name!;

        using var temp = new TempPluginDirectory();
        // 依赖放在两级子目录里：证明探测是递归的
        var copied = temp.CopyDll(Path.Combine("libs", "third-party", dependencyName + ".dll"), dependencyPath);
        var context = new PluginLoadContext(Path.Combine(temp.Root, "Fixture.Plugin.dll"));

        var resolved = context.ResolveAssemblyPath(new AssemblyName(dependencyName));
        Assert.IsNotNull(resolved, $"子目录里的 {dependencyName}.dll 应被解析到。");
        Assert.AreEqual(copied, resolved, ignoreCase: true);
        Assert.AreEqual(resolved, context.ResolveAssemblyPath(new AssemblyName(dependencyName)),
            "同一程序集每次都应命中同一路径（确定性 + 缓存）。");

        var probe = new LoadProbe(Path.Combine(temp.Root, "Fixture.Plugin.dll"));
        var assembly = probe.InvokeLoad(new AssemblyName(dependencyName));
        Assert.IsNotNull(assembly, "Load 应把子目录里的依赖加载进插件上下文。");
        Assert.AreEqual(dependencyName, assembly!.GetName().Name, ignoreCase: true);
        Assert.IsTrue(probe.Assemblies.Contains(assembly), "依赖应属于该插件 ALC。");

        // 重复 Load 复用已加载程序集，而不是再次 LoadFromAssemblyPath（否则可能 FileLoadException）
        Assert.AreSame(assembly, probe.InvokeLoad(new AssemblyName(dependencyName)));
    }

    [TestMethod]
    public void FileNameLookup_IsCaseInsensitive()
    {
        var dependencyPath = FindAvailableDependencyDll();

        using var temp = new TempPluginDirectory();
        var copied = temp.CopyDll(Path.Combine("Libs", "My.DEPENDENCY.DLL"), dependencyPath);
        var context = new PluginLoadContext(Path.Combine(temp.Root, "Fixture.Plugin.dll"));

        foreach (var requested in new[] { "my.dependency", "MY.DEPENDENCY", "My.Dependency" })
        {
            Assert.AreEqual(copied, context.ResolveAssemblyPath(new AssemblyName(requested)), ignoreCase: true,
                $"请求名 {requested} 应按大小写不敏感地命中同一个文件。");
        }
    }

    [TestMethod]
    public void ProbeOrder_PluginDirectoryFirst_ThenShallowest_ThenOrdinal()
    {
        var dependencyPath = FindAvailableDependencyDll();
        var fileName = AssemblyName.GetAssemblyName(dependencyPath).Name + ".dll";

        using var temp = new TempPluginDirectory();
        var rootCopy = temp.CopyDll(fileName, dependencyPath);
        var shallowA = temp.CopyDll(Path.Combine("a", fileName), dependencyPath);
        var shallowB = temp.CopyDll(Path.Combine("b", fileName), dependencyPath);
        var deepA = temp.CopyDll(Path.Combine("a", "nested", fileName), dependencyPath);

        var pluginDll = Path.Combine(temp.Root, "Fixture.Plugin.dll");
        var dependencyName = new AssemblyName(Path.GetFileNameWithoutExtension(fileName));

        Assert.AreEqual(rootCopy, ResolveWith(pluginDll, dependencyName), ignoreCase: true,
            "插件目录本身应优先于子目录。");

        File.Delete(rootCopy);
        Assert.AreEqual(shallowA, ResolveWith(pluginDll, dependencyName), ignoreCase: true,
            "同层子目录应按路径序数排序，'a' 在 'b' 之前。");

        File.Delete(shallowA);
        Assert.AreEqual(shallowB, ResolveWith(pluginDll, dependencyName), ignoreCase: true,
            "浅层子目录应优先于更深层。");

        File.Delete(shallowB);
        Assert.AreEqual(deepA, ResolveWith(pluginDll, dependencyName), ignoreCase: true,
            "仅剩深层副本时仍应解析到它。");
    }

    // ── 缺失依赖 / 路径穿越 ───────────────────────────────────────────────

    [TestMethod]
    public void MissingDependency_ReturnsNull()
    {
        using var temp = new TempPluginDirectory();
        var pluginDll = Path.Combine(temp.Root, "Fixture.Plugin.dll");
        var context = new PluginLoadContext(pluginDll);

        Assert.IsNull(context.ResolveAssemblyPath(new AssemblyName("RepoForge.Missing.Dependency")));

        var probe = new LoadProbe(pluginDll);
        Assert.IsNull(probe.InvokeLoad(new AssemblyName("RepoForge.Missing.Dependency")),
            "缺失依赖应返回 null，交给默认上下文解析（通常以 FileNotFoundException 收尾）。");

        // 缺失的负缓存不应影响其他依赖
        var dependencyPath = FindAvailableDependencyDll();
        var dependencyName = AssemblyName.GetAssemblyName(dependencyPath).Name!;
        var copied = temp.CopyDll(Path.Combine("libs", dependencyName + ".dll"), dependencyPath);
        Assert.AreEqual(copied, context.ResolveAssemblyPath(new AssemblyName(dependencyName)), ignoreCase: true);
    }

    [TestMethod]
    public void UnsafeAssemblyNames_DoNotEscapePluginDirectory()
    {
        var dependencyPath = FindAvailableDependencyDll();

        using var temp = new TempPluginDirectory();
        temp.CopyDll(Path.Combine("plugins", "Fixture.Plugin.dll"), dependencyPath);
        var outside = temp.CopyDll(Path.Combine("outside", "Evil.dll"), dependencyPath);
        var context = new PluginLoadContext(Path.Combine(temp.Root, "plugins", "Fixture.Plugin.dll"));

        // 不在插件目录树里的文件：向上/向外都探测不到
        Assert.IsNull(context.ResolveAssemblyPath(new AssemblyName("Evil")));

        // AssemblyName 接受 "/" 作为名字的一部分：必须被拒绝，而不是拼成插件目录外的路径
        Assert.IsNull(context.ResolveAssemblyPath(new AssemblyName("../../outside/Evil")));
        Assert.IsNull(context.ResolveAssemblyPath(new AssemblyName("libs/../outside/Evil")));
        Assert.IsTrue(File.Exists(outside), "对照组文件应存在，证明拒绝来自名字校验而不是文件缺失。");
    }

    // ── 真实 LoadFromDirectory ─────────────────────────────────────────────

    [TestMethod]
    public void LoadFromDirectory_LoadsRealPlugin_AndSkipsNonPluginDlls()
    {
        var dependencyPath = FindAvailableDependencyDll();
        var dependencyName = AssemblyName.GetAssemblyName(dependencyPath).Name!;

        using var temp = new TempPluginDirectory();
        // 顶层非插件 DLL：仍应被跳过，且不留下插件/ALC
        temp.CopyDll(dependencyName + ".dll", dependencyPath);
        // 子目录依赖：顶层扫描不应把它当插件，插件加载时也不受影响
        temp.CopyDll(Path.Combine("libs", dependencyName + ".dll"), dependencyPath);
        BuildMinimalPlugin(Path.Combine(temp.Root, "Fixture.Plugin.dll"));

        var loader = new PluginLoader();
        loader.LoadFromDirectory(temp.Root);

        Assert.AreEqual(1, loader.Plugins.Count, "只有真实的最小插件应被注册；非插件 DLL 应被跳过。");
        Assert.AreEqual(FixturePluginId, loader.Plugins[0].Id);
        Assert.AreEqual(0, loader.NodeTypes.Count);

        loader.Unload(FixturePluginId);
        Assert.AreEqual(0, loader.Plugins.Count);
        Assert.AreEqual(0, loader.NodeTypes.Count);
    }

    [TestMethod]
    public void LoadFromDirectory_MissingDirectory_IsNoOp()
    {
        var loader = new PluginLoader();

        loader.LoadFromDirectory(Path.Combine(
            Path.GetTempPath(), "repoforge-nonexistent-" + Guid.NewGuid().ToString("N")));

        Assert.AreEqual(0, loader.Plugins.Count);
        Assert.AreEqual(0, loader.NodeTypes.Count);
    }

    // ── 构造与探测辅助 ─────────────────────────────────────────────────────

    [TestMethod]
    public void Constructor_NormalizesPaths()
    {
        var directory = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        var context = new PluginLoadContext(directory, "MyPlugin.dll");

        Assert.AreEqual(Path.GetFullPath(Path.Combine(directory, "MyPlugin.dll")), context.PluginAssemblyPath,
            ignoreCase: true);
        Assert.AreEqual(Path.GetFullPath(directory), context.PluginDirectory, ignoreCase: true);
        Assert.AreEqual("MyPlugin", context.Name);
    }

    private static string ResolveWith(string pluginAssemblyPath, AssemblyName assemblyName)
    {
        var context = new PluginLoadContext(pluginAssemblyPath);
        var path = context.ResolveAssemblyPath(assemblyName);
        Assert.IsNotNull(path, $"应解析到 {assemblyName.Name}。");
        return path!;
    }

    /// <summary>测试输出目录里取一个「既不是宿主也不是框架」的 DLL，用来模拟插件依赖（无需新 NuGet/网络）。</summary>
    private static string FindAvailableDependencyDll()
    {
        string[] candidates =
        [
            "Newtonsoft.Json.dll",
            "Microsoft.TestPlatform.CoreUtilities.dll",
            "Microsoft.Testing.Platform.dll",
            "Microsoft.TestPlatform.PlatformAbstractions.dll",
        ];

        foreach (var candidate in candidates)
        {
            var path = Path.Combine(AppContext.BaseDirectory, candidate);
            if (File.Exists(path))
                return path;
        }

        Assert.Fail("测试输出目录里找不到可用的依赖 DLL（候选：" + string.Join(", ", candidates) + "）。");
        return string.Empty;
    }

    /// <summary>
    /// 用 <see cref="PersistedAssemblyBuilder"/> 生成一个真实的最小插件 DLL（离线、无 Roslyn/新 NuGet）：
    /// 只有一个实现 <see cref="IPlugin"/> 的公开类型 + 无参构造，<c>Activate</c> 为空。
    /// </summary>
    private static void BuildMinimalPlugin(string targetPath)
    {
        var builder = new PersistedAssemblyBuilder(
            new AssemblyName("RepoForge.Tests.PluginFixture"), typeof(object).Assembly);
        var module = builder.DefineDynamicModule("RepoForge.Tests.PluginFixture");

        var type = module.DefineType(
            "Fixture.MinimalPlugin",
            TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed,
            typeof(object),
            [typeof(IPlugin)]);

        var ctor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes);
        var ctorIl = ctor.GetILGenerator();
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
        ctorIl.Emit(OpCodes.Ret);

        var pluginContract = typeof(IPlugin);
        var idGetter = DefineStringGetter(type, nameof(IPlugin.Id), FixturePluginId);
        type.DefineMethodOverride(idGetter, pluginContract.GetProperty(nameof(IPlugin.Id))!.GetGetMethod()!);
        var displayNameGetter = DefineStringGetter(type, nameof(IPlugin.DisplayName), "Fixture");
        type.DefineMethodOverride(displayNameGetter, pluginContract.GetProperty(nameof(IPlugin.DisplayName))!.GetGetMethod()!);

        var activate = type.DefineMethod(
            nameof(IPlugin.Activate),
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
            typeof(void),
            [typeof(IPluginRegistry)]);
        activate.GetILGenerator().Emit(OpCodes.Ret);
        type.DefineMethodOverride(activate, pluginContract.GetMethod(nameof(IPlugin.Activate))!);

        _ = type.CreateType();
        builder.Save(targetPath);
    }

    private static MethodBuilder DefineStringGetter(TypeBuilder type, string propertyName, string value)
    {
        var getter = type.DefineMethod(
            "get_" + propertyName,
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig
                | MethodAttributes.NewSlot | MethodAttributes.SpecialName,
            typeof(string),
            Type.EmptyTypes);

        var il = getter.GetILGenerator();
        il.Emit(OpCodes.Ldstr, value);
        il.Emit(OpCodes.Ret);
        return getter;
    }

    /// <summary>暴露 <see cref="PluginLoadContext.Load"/> 给测试直接调用（模拟运行时对依赖的解析）。</summary>
    private sealed class LoadProbe(string pluginAssemblyPath) : PluginLoadContext(pluginAssemblyPath)
    {
        public Assembly? InvokeLoad(AssemblyName assemblyName) => Load(assemblyName);
    }

    /// <summary>临时插件目录；测试结束整体删除。</summary>
    private sealed class TempPluginDirectory : IDisposable
    {
        public TempPluginDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), "repoforge-tests", "plugin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string CopyDll(string relativePath, string source)
        {
            var target = Path.Combine(Root, relativePath);
            var directory = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(directory);
            File.Copy(source, target, overwrite: true);
            return Path.GetFullPath(target);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch
            {
                // 清理失败（例如收集型 ALC 仍持有文件）不影响测试结论
            }
        }
    }
}
