using System.IO;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RepoForge.Tests;

/// <summary>
/// 发布版本治理守卫：版本与产品元数据的唯一来源是仓库根 <c>Directory.Build.props</c>，
/// 程序集里的 InformationalVersion / AssemblyVersion / FileVersion / Company / Product /
/// Copyright / NeutralLanguage 必须与之一致。
/// <para>
/// 断言只读取编译期程序集元数据与仓库内的 XML 文件，不依赖构建时间、绝对路径、
/// 机器用户名或当前工作目录（仓库根按 RepoForge.slnx 向上定位，与其它仓库级守卫一致）。
/// </para>
/// </summary>
[TestClass]
public class ReleaseMetadataTests
{
    /// <summary>本版本发布线；与 Directory.Build.props 的 Version 保持一致。</summary>
    private const string ExpectedVersion = "0.2.1";

    private static readonly Regex ThreePartVersion = new(@"^\d+\.\d+\.\d+$");
    private static readonly Regex FourPartVersion = new(@"^\d+\.\d+\.\d+\.\d+$");

    private static Assembly AppAssembly => typeof(RepoForge.Views.AboutWindow).Assembly;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "RepoForge.slnx")))
            dir = dir.Parent;
        Assert.IsNotNull(dir, "找不到 RepoForge.slnx，无法定位仓库根。");
        return dir!.FullName;
    }

    private static string PropsPath() => Path.Combine(RepoRoot(), "Directory.Build.props");

    /// <summary>读取 Directory.Build.props 的所有属性（属性名大小写不敏感，同名属性只取第一次定义）。</summary>
    private static Dictionary<string, string> ReadProps()
    {
        var document = XDocument.Load(PropsPath());
        Assert.IsNotNull(document.Root, "Directory.Build.props 缺少根元素。");
        return document.Root!.Elements("PropertyGroup")
            .Elements()
            .GroupBy(element => element.Name.LocalName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.First().Value.Trim(),
                StringComparer.OrdinalIgnoreCase);
    }

    private static string? MetadataValue<TAttribute>() where TAttribute : Attribute
    {
        var attribute = AppAssembly.GetCustomAttribute<TAttribute>();
        return attribute switch
        {
            AssemblyCompanyAttribute company => company.Company,
            AssemblyProductAttribute product => product.Product,
            AssemblyCopyrightAttribute copyright => copyright.Copyright,
            AssemblyFileVersionAttribute fileVersion => fileVersion.Version,
            AssemblyInformationalVersionAttribute informational => informational.InformationalVersion,
            NeutralResourcesLanguageAttribute neutral => neutral.CultureName,
            _ => null,
        };
    }

    [TestMethod]
    public void InformationalVersion_EqualsVersionFromProps_WithoutSourceRevisionSuffix()
    {
        var props = ReadProps();
        Assert.AreEqual(ExpectedVersion, props["Version"], "Directory.Build.props 的 Version 与本版本发布线不一致。");

        var informational = MetadataValue<AssemblyInformationalVersionAttribute>();
        Assert.IsFalse(string.IsNullOrWhiteSpace(informational), "程序集缺少 AssemblyInformationalVersion。");

        // SDK 会追加 "+<提交哈希>"；发布 tag 与「关于」窗口展示的是去掉后缀的版本。
        var plusIndex = informational!.IndexOf('+');
        var semanticVersion = plusIndex >= 0 ? informational[..plusIndex] : informational;

        Assert.IsTrue(ThreePartVersion.IsMatch(semanticVersion), $"InformationalVersion '{semanticVersion}' 不是三段语义版本。");
        Assert.AreEqual(props["Version"], semanticVersion, "程序集 InformationalVersion 与 Directory.Build.props 的 Version 不一致。");
    }

    [TestMethod]
    public void AssemblyVersionAndFileVersion_AreFourPart_AndDeriveFromPropsVersion()
    {
        var props = ReadProps();
        var expectedFourPart = props["Version"] + ".0";
        Assert.IsTrue(FourPartVersion.IsMatch(expectedFourPart), "Directory.Build.props 的 Version 无法补成四段版本号。");

        var assemblyVersion = AppAssembly.GetName().Version?.ToString();
        Assert.IsNotNull(assemblyVersion, "程序集缺少 AssemblyVersion。");
        Assert.IsTrue(FourPartVersion.IsMatch(assemblyVersion!), $"AssemblyVersion '{assemblyVersion}' 不是四段版本号。");
        Assert.AreEqual(expectedFourPart, assemblyVersion);

        var fileVersion = MetadataValue<AssemblyFileVersionAttribute>();
        Assert.IsFalse(string.IsNullOrWhiteSpace(fileVersion), "程序集缺少 AssemblyFileVersion。");
        Assert.IsTrue(FourPartVersion.IsMatch(fileVersion!), $"FileVersion '{fileVersion}' 不是四段版本号。");
        Assert.AreEqual(expectedFourPart, fileVersion);
    }

    [TestMethod]
    public void CompanyProductCopyright_ArePopulated_AndMatchProps()
    {
        var props = ReadProps();

        var company = MetadataValue<AssemblyCompanyAttribute>();
        var product = MetadataValue<AssemblyProductAttribute>();
        var copyright = MetadataValue<AssemblyCopyrightAttribute>();

        Assert.IsFalse(string.IsNullOrWhiteSpace(company), "程序集缺少 Company（AssemblyCompanyAttribute）。");
        Assert.IsFalse(string.IsNullOrWhiteSpace(product), "程序集缺少 Product（AssemblyProductAttribute）。");
        Assert.IsFalse(string.IsNullOrWhiteSpace(copyright), "程序集缺少 Copyright（AssemblyCopyrightAttribute）。");

        Assert.AreEqual(props["Company"], company);
        Assert.AreEqual(props["Product"], product);
        Assert.AreEqual(props["Copyright"], copyright);
    }

    [TestMethod]
    public void NeutralLanguage_IsChineseSimplified_AndMatchesProps()
    {
        var culture = MetadataValue<NeutralResourcesLanguageAttribute>();
        Assert.AreEqual("zh-CN", culture, "程序集的中性资源语言应为 zh-CN。");
        Assert.AreEqual(ReadProps()["NeutralLanguage"], culture);
    }

    [TestMethod]
    public void DirectoryBuildProps_DefinesAllGovernedProperties_Consistently()
    {
        var props = ReadProps();
        var required = new[]
        {
            "Version", "AssemblyVersion", "FileVersion", "Company", "Authors",
            "Copyright", "Product", "NeutralLanguage", "Deterministic",
        };

        foreach (var name in required)
        {
            Assert.IsTrue(props.TryGetValue(name, out var value), $"Directory.Build.props 缺少受治理属性 {name}。");
            Assert.IsFalse(string.IsNullOrWhiteSpace(value), $"Directory.Build.props 的 {name} 为空。");
        }

        Assert.IsTrue(ThreePartVersion.IsMatch(props["Version"]), "Version 必须是三段语义版本。");
        Assert.IsTrue(FourPartVersion.IsMatch(props["AssemblyVersion"]), "AssemblyVersion 必须是四段版本号。");
        Assert.IsTrue(FourPartVersion.IsMatch(props["FileVersion"]), "FileVersion 必须是四段版本号。");
        Assert.AreEqual(props["Version"] + ".0", props["AssemblyVersion"], "AssemblyVersion 应为 <Version>.0。");
        Assert.AreEqual(props["Version"] + ".0", props["FileVersion"], "FileVersion 应为 <Version>.0。");
        Assert.AreEqual("true", props["Deterministic"], ignoreCase: true, "Deterministic 必须为 true。");
    }

    [TestMethod]
    public void DirectoryBuildProps_HasExactlyOneDefinitionPerGovernedProperty()
    {
        var document = XDocument.Load(PropsPath());
        var duplicates = document.Root!.Elements("PropertyGroup")
            .Elements()
            .GroupBy(element => element.Name.LocalName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();

        CollectionAssert.AreEqual(Array.Empty<string>(), duplicates,
            "Directory.Build.props 中同一属性只能定义一次：" + string.Join(", ", duplicates));
    }

    [TestMethod]
    public void RepoForgeProject_DoesNotDuplicateGovernedProperties()
    {
        var governed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Version", "AssemblyVersion", "FileVersion", "Company", "Authors",
            "Copyright", "Product", "NeutralLanguage", "Deterministic",
        };

        var projectPath = Path.Combine(RepoRoot(), "RepoForge", "RepoForge.csproj");
        var document = XDocument.Load(projectPath);
        var duplicates = document.Descendants()
            .Where(element => governed.Contains(element.Name.LocalName))
            .Select(element => element.Name.LocalName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        CollectionAssert.AreEqual(Array.Empty<string>(), duplicates,
            "版本/产品属性必须只来自 Directory.Build.props，RepoForge.csproj 里不要再重复定义：" +
            string.Join(", ", duplicates));
    }
}
