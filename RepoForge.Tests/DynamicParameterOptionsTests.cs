using System.IO;
using RepoForge.Models.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// Configuration / Platform 的**动态选项**：由所选工程文件解析而非写死，
/// 以及属性面板在 ProjectPath 变化后刷新兄弟参数选项、自动回退非法值的联动。
/// </summary>
[TestClass]
public class DynamicParameterOptionsTests
{
    private const string CsprojContent = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <Configurations>Debug;Release;Profile</Configurations>
            <Platforms>AnyCPU;x64</Platforms>
          </PropertyGroup>
        </Project>
        """;

    private static string CreateProjectFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-opts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "Sample.csproj");
        File.WriteAllText(path, CsprojContent);
        return path;
    }

    private static void Cleanup(string projectPath)
    {
        try { Directory.Delete(Path.GetDirectoryName(projectPath)!, recursive: true); }
        catch { /* 清理失败不影响断言 */ }
    }

    private static MSBuildNodeType Type() => new(new BuildService());

    private static ParameterDef Def(MSBuildNodeType type, string key)
        => type.ParameterGroups.SelectMany(g => g.Parameters).Single(p => p.Key == key);

    private static ParameterGroupViewModel ProjectGroup(MSBuildNodeType type, MSBuildNodeConfig cfg)
        => new(type.ParameterGroups[0], cfg, def => type.GetOptions(cfg, def));

    // ── GetOptions：解析 ────────────────────────────────────────────────────

    [TestMethod]
    public void GetOptions_ParsesConfigurationsAndPlatformsFromProjectFile()
    {
        var path = CreateProjectFile();
        try
        {
            var type = Type();
            var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
            cfg.ProjectPath = path;

            var configurations = type.GetOptions(cfg, Def(type, nameof(MSBuildNodeConfig.Configuration)));
            var platforms = type.GetOptions(cfg, Def(type, nameof(MSBuildNodeConfig.Platform)));

            Assert.IsNotNull(configurations);
            Assert.IsNotNull(platforms);
            CollectionAssert.AreEqual(
                new[] { "Debug", "Release", "Profile" },
                configurations!.Select(o => o.Value).ToArray());
            CollectionAssert.AreEqual(
                new[] { "Any CPU", "x64" },
                platforms!.Select(o => o.Value).ToArray());
        }
        finally { Cleanup(path); }
    }

    [TestMethod]
    public void GetOptions_ReturnsNullForUnrelatedParameter()
    {
        var path = CreateProjectFile();
        try
        {
            var type = Type();
            var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
            cfg.ProjectPath = path;

            Assert.IsNull(type.GetOptions(cfg, Def(type, nameof(MSBuildNodeConfig.Target))));
            Assert.IsNull(type.GetOptions(cfg, Def(type, nameof(MSBuildNodeConfig.Verbosity))));
            Assert.IsNull(type.GetOptions(cfg, Def(type, nameof(MSBuildNodeConfig.ExtraArguments))));
        }
        finally { Cleanup(path); }
    }

    [TestMethod]
    public void GetOptions_NoProjectOrMissingFile_ReturnsNull()
    {
        var type = Type();
        var def = Def(type, nameof(MSBuildNodeConfig.Configuration));
        var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();

        Assert.IsNull(type.GetOptions(cfg, def), "未选择工程时应回退到静态选项。");

        cfg.ProjectPath = Path.Combine(
            Path.GetTempPath(), "repoforge-missing-" + Guid.NewGuid().ToString("N") + ".csproj");

        Assert.IsNull(type.GetOptions(cfg, def), "工程文件不存在时应回退到静态选项。");
    }

    [TestMethod]
    public void GetOptions_IsCachedPerFile()
    {
        var path = CreateProjectFile();
        try
        {
            var type = Type();
            var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
            cfg.ProjectPath = path;
            var def = Def(type, nameof(MSBuildNodeConfig.Configuration));

            Assert.AreSame(type.GetOptions(cfg, def), type.GetOptions(cfg, def),
                "同一文件应复用缓存实例，避免绑定抖动与重复读盘。");
        }
        finally { Cleanup(path); }
    }

    [TestMethod]
    public void GetOptions_InvalidatesCacheWhenFileChanges()
    {
        var path = CreateProjectFile();
        try
        {
            var type = Type();
            var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
            cfg.ProjectPath = path;
            var def = Def(type, nameof(MSBuildNodeConfig.Configuration));

            var before = type.GetOptions(cfg, def)!;

            File.WriteAllText(path,
                CsprojContent.Replace("Debug;Release;Profile", "Debug;Release;Profile;Benchmark"));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));

            var after = type.GetOptions(cfg, def)!;

            Assert.AreNotSame(before, after, "文件变更后应重新解析。");
            Assert.IsTrue(after.Any(o => o.Value == "Benchmark"));
        }
        finally { Cleanup(path); }
    }

    // ── 面板联动 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void Panel_WithoutProject_FallsBackToStaticOptions()
    {
        var type = Type();
        var group = ProjectGroup(type, (MSBuildNodeConfig)type.CreateDefaultConfig());

        var configuration = group.Parameters.Single(p => p.Key == nameof(MSBuildNodeConfig.Configuration));

        CollectionAssert.AreEqual(
            new[] { "Debug", "Release" },
            configuration.Options.Select(o => o.Value).ToArray());
    }

    [TestMethod]
    public void Panel_SelectingProject_RefreshesSiblingOptions()
    {
        var path = CreateProjectFile();
        try
        {
            var type = Type();
            var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
            var group = ProjectGroup(type, cfg);

            var projectPath = group.Parameters.Single(p => p.Key == nameof(MSBuildNodeConfig.ProjectPath));
            var configuration = group.Parameters.Single(p => p.Key == nameof(MSBuildNodeConfig.Configuration));
            var platform = group.Parameters.Single(p => p.Key == nameof(MSBuildNodeConfig.Platform));

            projectPath.Value = path;   // 组内回调应自动刷新兄弟参数

            CollectionAssert.AreEqual(
                new[] { "Debug", "Release", "Profile" },
                configuration.Options.Select(o => o.Value).ToArray());
            CollectionAssert.AreEqual(
                new[] { "Any CPU", "x64" },
                platform.Options.Select(o => o.Value).ToArray());
        }
        finally { Cleanup(path); }
    }

    [TestMethod]
    public void Panel_InvalidValueIsResetToFirstOption()
    {
        var path = CreateProjectFile();
        try
        {
            var type = Type();
            var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
            var group = ProjectGroup(type, cfg);

            group.Parameters.Single(p => p.Key == nameof(MSBuildNodeConfig.ProjectPath)).Value = path;

            var platform = group.Parameters.Single(p => p.Key == nameof(MSBuildNodeConfig.Platform));
            platform.Value = "NotAPlatform";

            Assert.AreEqual("Any CPU", platform.Value, "非法值应被纠正为动态选项首项。");
            Assert.AreEqual("Any CPU", cfg.Platform);
        }
        finally { Cleanup(path); }
    }

    [TestMethod]
    public void Panel_EditingOneParameter_DoesNotCorruptOthers()
    {
        var path = CreateProjectFile();
        try
        {
            var type = Type();
            var cfg = (MSBuildNodeConfig)type.CreateDefaultConfig();
            var group = ProjectGroup(type, cfg);

            var projectPath = group.Parameters.Single(p => p.Key == nameof(MSBuildNodeConfig.ProjectPath));
            var configuration = group.Parameters.Single(p => p.Key == nameof(MSBuildNodeConfig.Configuration));

            projectPath.Value = path;
            configuration.Value = "Release";   // 合法值 → 不应被刷新逻辑改写

            Assert.AreEqual(path, cfg.ProjectPath);
            Assert.AreEqual("Release", cfg.Configuration);
            Assert.AreEqual("Any CPU", cfg.Platform);
        }
        finally { Cleanup(path); }
    }
}
