using System.ComponentModel;
using System.IO;
using System.Text;
using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// 补「现有用例还没测到 / 测得很薄」的服务与模型行为，全部可脱离 UI、git、msbuild 运行：
/// <list type="bullet">
///   <item><see cref="ConfigurationReader"/>：.sln / .csproj 的配置解析与回退默认；</item>
///   <item><see cref="TemplateProfileService"/>：默认 profile、保存读回、坏 JSON 容错；</item>
///   <item><see cref="VersionService"/>：渲染三种标记、另存输出文件、补目录、CRLF、失败路径、LoadRepoVersion；</item>
///   <item><see cref="RunHistoryViewModel"/>：文件顺序、空/坏文件、重复 Load；</item>
///   <item><see cref="ScriptEntryViewModel"/>：配置行映射与回写、属性通知；</item>
///   <item><see cref="ProjectDetailViewModel"/>：集合代理、清除命令可用性、转发通知；</item>
///   <item><see cref="WorkspaceService"/>：slug、保留设备名、未知 id、手工目录识别、损坏 app.json；</item>
///   <item><see cref="NodeCreationContext"/>：只按精确字符串解析；</item>
///   <item><see cref="ProjectItem"/>：GitOnly 与连带通知、构建/重建互斥；</item>
///   <item><see cref="OutputLine.From"/>：各类前缀映射与优先级。</item>
/// </list>
/// 每个用例使用独立临时目录（%TEMP%\repoforge-tests\&lt;guid&gt;），[TestCleanup] 统一清理。
/// </summary>
[TestClass]
public class CoverageServicesTests
{
    private static readonly string[] DefaultConfigurations = ["Debug|Any CPU", "Release|Any CPU"];

    private readonly List<string> _tempDirs = [];

    private string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
        _tempDirs.Clear();
    }

    private static string WriteText(string directory, string fileName, string content)
    {
        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private static List<string?> RecordPropertyChanges(INotifyPropertyChanged source)
    {
        var names = new List<string?>();
        source.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        return names;
    }

    // ════════════════════════════════════════════════════════════════════════
    //  ConfigurationReader
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Read_MissingUnknownOrMalformedFile_FallsBackToDefaultConfiguration()
    {
        var dir = NewTempDir();

        CollectionAssert.AreEqual(
            DefaultConfigurations,
            ConfigurationReader.Read(Path.Combine(dir, "Missing.csproj")).ToArray(),
            "文件不存在时必须给默认配置，界面才有东西可选。");

        var notes = WriteText(dir, "notes.txt", "hello");
        CollectionAssert.AreEqual(
            DefaultConfigurations,
            ConfigurationReader.Read(notes).ToArray(),
            "不支持的扩展名不能去解析内容，直接回退默认是唯一安全的做法。");

        var broken = WriteText(dir, "Broken.csproj", "<Project><PropertyGroup>");
        CollectionAssert.AreEqual(
            DefaultConfigurations,
            ConfigurationReader.Read(broken).ToArray(),
            "坏 XML 必须被吞掉并回退默认 —— 一个手改坏的工程文件不能把项目管理器一起弄崩。");
    }

    [TestMethod]
    public void Read_Sln_ParsesSolutionConfigurationPlatforms_AndIgnoresOtherSections()
    {
        var dir = NewTempDir();
        var sln = WriteText(dir, "App.sln", """
            Microsoft Visual Studio Solution File, Format Version 12.00
            # Visual Studio Version 17
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "App", "App\App.csproj", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            Global
            	GlobalSection(SolutionConfigurationPlatforms) = preSolution
            		Debug|x64 = Debug|x64
            		Staging|Win32 = Staging|Win32
            		Release|Any CPU = Release|Any CPU
            	EndGlobalSection
            	GlobalSection(ProjectConfigurationPlatforms) = postSolution
            		{11111111-1111-1111-1111-111111111111}.Debug|x64.ActiveCfg = Debug|x64
            	EndGlobalSection
            EndGlobal
            """);

        CollectionAssert.AreEqual(
            new[] { "Debug|x64", "Staging|Win32", "Release|Any CPU" },
            ConfigurationReader.Read(sln).ToArray(),
            "只取 SolutionConfigurationPlatforms 节的等号左侧，且保持文件里的顺序。");

        var plain = WriteText(dir, "Plain.sln", """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "App", "App.csproj", "{22222222-2222-2222-2222-222222222222}"
            EndProject
            """);
        CollectionAssert.AreEqual(
            DefaultConfigurations,
            ConfigurationReader.Read(plain).ToArray(),
            "没有配置节的 sln（Project 行里也有等号）不能被误当成配置，应回退默认。");
    }

    [TestMethod]
    public void Read_Csproj_ExpandsConfigurationsAcrossPlatforms()
    {
        var dir = NewTempDir();

        var withPlatforms = WriteText(dir, "Multi.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <Configurations>Debug;Release;Staging</Configurations>
                <Platforms>AnyCPU;x64</Platforms>
              </PropertyGroup>
            </Project>
            """);

        CollectionAssert.AreEqual(
            new[]
            {
                "Debug|Any CPU", "Debug|x64",
                "Release|Any CPU", "Release|x64",
                "Staging|Any CPU", "Staging|x64"
            },
            ConfigurationReader.Read(withPlatforms).ToArray(),
            "<Configurations> 与 <Platforms> 是笛卡尔积，且 AnyCPU 要显示成 'Any CPU'（msbuild 用的写法）。");

        var withoutPlatforms = WriteText(dir, "NoPlatforms.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <Configurations>Debug;Release</Configurations>
              </PropertyGroup>
            </Project>
            """);
        CollectionAssert.AreEqual(
            DefaultConfigurations,
            ConfigurationReader.Read(withoutPlatforms).ToArray(),
            "只声明了 <Configurations> 时应按 Any CPU 展开，而不是丢掉平台。");
    }

    [TestMethod]
    public void Read_Csproj_PropertyGroupCondition_IsUsedWhenNoConfigurationsElement()
    {
        var dir = NewTempDir();
        var project = WriteText(dir, "Conditioned.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup Condition=" '$(Configuration)|$(Platform)' == 'Debug|AnyCPU' ">
                <DefineConstants>DEBUG</DefineConstants>
              </PropertyGroup>
              <PropertyGroup Condition=" '$(Configuration)|$(Platform)' == 'Release|x64' ">
                <DefineConstants>TRACE</DefineConstants>
              </PropertyGroup>
              <PropertyGroup>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);

        CollectionAssert.AreEqual(
            new[] { "Debug|Any CPU", "Release|x64" },
            ConfigurationReader.Read(project).ToArray(),
            "老式工程没有 <Configurations>，只能从 PropertyGroup 的 Condition 里取组合；无 Condition 的组不算配置。");
    }

    [TestMethod]
    public void Read_Csproj_EmptyConfigurationsOrPlatforms_FallsBackToSaneDefaults()
    {
        var dir = NewTempDir();

        var emptyConfigs = WriteText(dir, "EmptyConfigs.csproj",
            "<Project><PropertyGroup><Configurations></Configurations></PropertyGroup></Project>");
        CollectionAssert.AreEqual(DefaultConfigurations, ConfigurationReader.Read(emptyConfigs).ToArray(),
            "空 <Configurations> 应回退默认配置，而不是给界面一个空下拉框。");

        var emptyPlatforms = WriteText(dir, "EmptyPlatforms.csproj",
            "<Project><PropertyGroup><Configurations>Debug;Release</Configurations><Platforms></Platforms></PropertyGroup></Project>");
        CollectionAssert.AreEqual(new[] { "Debug|Any CPU", "Release|Any CPU" },
            ConfigurationReader.Read(emptyPlatforms).ToArray(),
            "空 <Platforms> 应回退 Any CPU，而不是产生零个配置。");
    }

    // ════════════════════════════════════════════════════════════════════════
    //  TemplateProfileService
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Load_WhenProfileFileIsMissing_ReturnsDefaultProfile()
    {
        var existingDir = NewTempDir();

        var fromExistingDir = TemplateProfileService.Load(existingDir);
        Assert.AreEqual("CI/version.h.j2", fromExistingDir.FilePath,
            "没有 .repoforge-template.json 时约定就是 CI/version.h.j2。");
        Assert.AreEqual(string.Empty, fromExistingDir.OutputFile,
            "默认是原地渲染（无独立输出文件），否则升级前的仓库会多出一个文件。");

        var missingDir = Path.Combine(existingDir, "not-yet-a-repo");
        var fromMissingDir = TemplateProfileService.Load(missingDir);
        Assert.AreEqual("CI/version.h.j2", fromMissingDir.FilePath,
            "仓库根都还不存在时也要能拿到默认 profile，而不是抛异常。");
    }

    [TestMethod]
    public void SaveThenLoad_RoundTripsFieldsAndWritesWithoutBom()
    {
        var repo = NewTempDir();

        TemplateProfileService.Save(repo, new TemplateProfile
        {
            FilePath = "CI/v.h.j2",
            OutputFile = "gen/version.h"
        });

        var path = Path.Combine(repo, ".repoforge-template.json");
        Assert.IsTrue(File.Exists(path), "Save 应写到仓库根的 .repoforge-template.json。");

        var bytes = File.ReadAllBytes(path);
        Assert.IsFalse(
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "不应带 UTF-8 BOM：仓库里的 JSON 要能被其它工具/脚本直接读。");

        var loaded = TemplateProfileService.Load(repo);
        Assert.AreEqual("CI/v.h.j2", loaded.FilePath);
        Assert.AreEqual("gen/version.h", loaded.OutputFile,
            "保存后读回必须一致，否则版本节点会写错文件。");
    }

    [TestMethod]
    public void Load_CorruptOrNullJson_ReturnsDefaultProfile()
    {
        var corruptRepo = NewTempDir();
        WriteText(corruptRepo, ".repoforge-template.json", "{ this is not json");

        var fromCorrupt = TemplateProfileService.Load(corruptRepo);
        Assert.AreEqual("CI/version.h.j2", fromCorrupt.FilePath,
            "profile 坏了要静默回退默认（而不是让项目管理器打不开）。");
        Assert.AreEqual(string.Empty, fromCorrupt.OutputFile);

        var nullRepo = NewTempDir();
        WriteText(nullRepo, ".repoforge-template.json", "null");

        var fromNull = TemplateProfileService.Load(nullRepo);
        Assert.AreEqual("CI/version.h.j2", fromNull.FilePath,
            "JSON 字面量 null 反序列化得到 null 对象，也必须换成默认 profile 而不是空引用。");
    }

    // ════════════════════════════════════════════════════════════════════════
    //  VersionService
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void ApplyVersion_RendersEverySupportedMarkerToBareVersion()
    {
        Assert.AreEqual("v = 1.2.3;", VersionService.ApplyVersion("v = {{ version }};", 1, 2, 3),
            "首次保存要把 {{ version }} 变成裸版本号，否则产物里还留着 Jinja 语法。");
        Assert.AreEqual("4.5.6", VersionService.ApplyVersion("{{ '1.2.3' }}", 4, 5, 6),
            "单引号字面量整体替换为裸版本号。");
        Assert.AreEqual("4.5.6", VersionService.ApplyVersion("{{ \"1.2.3\" }}", 4, 5, 6),
            "双引号字面量（旧模板写法）同样替换为裸版本号。");

        var rendered = VersionService.ApplyVersion("a {{ version }} b", 7, 8, 9);
        Assert.IsFalse(rendered.Contains("{{"), "渲染结果里不能残留任何 {{ 标记。");
        Assert.IsFalse(rendered.Contains("version"), "占位符名也不应残留，「a 7.8.9 b」才是干净结果。");
    }

    [TestMethod]
    public void SaveVersion_CreatesMissingDirectoriesForTheOutputFile()
    {
        var dir = NewTempDir();
        var template = WriteText(dir, "version.h.j2", "{{ version }}");
        var output = Path.Combine(dir, "out", "nested", "version.h");

        VersionService.SaveVersion(new RepoVersionInfo
        {
            TemplatePath = template,
            VersionFilePath = output,
            Major = 2,
            Minor = 0,
            Patch = 1
        });

        Assert.IsTrue(File.Exists(output), "输出文件所在目录不存在时必须自动创建，否则首次保存必失败。");
        Assert.AreEqual("2.0.1", File.ReadAllText(output), "写入内容应是裸版本号。");
    }

    [TestMethod]
    public void SaveVersion_WritesSeparateOutput_AndLeavesTemplateIntact()
    {
        var dir = NewTempDir();
        var template = WriteText(dir, "version.h.j2", "// generated\nreturn {{ version }};\n");
        var output = Path.Combine(dir, "version.h");

        VersionService.SaveVersion(new RepoVersionInfo
        {
            TemplatePath = template,
            VersionFilePath = output,
            Major = 3,
            Minor = 1,
            Patch = 4
        });

        Assert.AreEqual("// generated\nreturn {{ version }};\n", File.ReadAllText(template),
            "模板是只读源：另存模式下绝不能原地渲染，否则 .j2 模板退化成一次性文件。");
        Assert.AreEqual("// generated\nreturn 3.1.4;\n", File.ReadAllText(output),
            "输出文件要拿到渲染后的版本，周围语法原样保留。");
    }

    [TestMethod]
    public void SaveVersion_PreservesCrlfLineEndings()
    {
        var dir = NewTempDir();
        var template = WriteText(dir, "version.h.j2", "// header\r\ninline { return \"1.0.0\"; }\r\n// footer\r\n");
        var output = Path.Combine(dir, "version.h");

        VersionService.SaveVersion(new RepoVersionInfo
        {
            TemplatePath = template,
            VersionFilePath = output,
            Major = 2,
            Minor = 1,
            Patch = 0
        });

        var written = File.ReadAllText(output);
        StringAssert.Contains(written, "2.1.0", "版本号应被替换。");
        Assert.IsTrue(written.Contains("\r\n"), "CRLF 模板写回后必须仍是 CRLF。");
        Assert.IsFalse(written.Replace("\r\n", string.Empty).Contains('\n'),
            "不得出现裸 LF：混行尾会让 Windows 上的 diff 全面翻红。");
    }

    [TestMethod]
    public void SaveVersion_WithoutUsableTemplate_ThrowsAndWritesNothing()
    {
        var dir = NewTempDir();
        var output = Path.Combine(dir, "version.h");

        Assert.ThrowsException<InvalidOperationException>(() => VersionService.SaveVersion(new RepoVersionInfo
        {
            TemplatePath = null,
            VersionFilePath = output,
            Major = 1,
            Minor = 0,
            Patch = 0
        }), "没有模板路径时是「用错 API」，应抛 InvalidOperationException 而不是空引用。");

        Assert.ThrowsException<FileNotFoundException>(() => VersionService.SaveVersion(new RepoVersionInfo
        {
            TemplatePath = Path.Combine(dir, "gone.j2"),
            VersionFilePath = output,
            Major = 1,
            Minor = 0,
            Patch = 0
        }), "模板路径存在但文件已被删，应抛 FileNotFoundException 让调用方区分。");

        Assert.IsFalse(File.Exists(output), "两次失败都不应留下输出文件（不能写入一半就报错）。");
    }

    [TestMethod]
    public void LoadRepoVersion_ReadsVersionFromOutputFile_AndReportsMissingTemplate()
    {
        var repo = NewTempDir();
        Directory.CreateDirectory(Path.Combine(repo, "CI"));
        var template = WriteText(Path.Combine(repo, "CI"), "version.h.j2", "{{ version }}");
        var output = WriteText(repo, "version.h", "return \"2.3.4\";");
        WriteText(repo, ".repoforge-template.json", """
            { "FilePath": "CI/version.h.j2", "OutputFile": "version.h" }
            """);

        var info = VersionService.LoadRepoVersion(repo, new[] { "App", "Lib" }, isGitRepo: false);

        Assert.AreEqual(template, info.TemplatePath, "TemplatePath 应指向 profile 指定的模板。");
        Assert.AreEqual(output, info.VersionFilePath, "配置了 OutputFile 时版本文件是输出文件，不是模板。");
        Assert.AreEqual((2, 3, 4), (info.Major, info.Minor, info.Patch),
            "版本号必须从输出文件读（那才是渲染后的真值），而不是从还含占位符的模板读。");
        CollectionAssert.AreEqual(new[] { "App", "Lib" }, info.ProjectNames.ToArray(),
            "项目名列表应原样透传并保持顺序。");
        Assert.IsFalse(info.IsGitRepo, "isGitRepo 是宿主的判断结果，服务只负责透传。");
        Assert.IsTrue(info.HasVersionFile, "找到了模板就应报告可保存版本。");
        Assert.AreEqual("V2.3.4", info.TagName);
        Assert.AreEqual(Path.GetFileName(repo), info.RepoName, "仓库名取根目录最后一段。");

        // 反面：仓库里根本没有模板时，必须如实报告「没有版本文件」，而不是凭空造一个。
        var emptyRepo = NewTempDir();
        var none = VersionService.LoadRepoVersion(emptyRepo, Array.Empty<string>());

        Assert.IsNull(none.TemplatePath, "没有 CI/version.h.j2 时不应凭空给出模板路径。");
        Assert.IsNull(none.VersionFilePath, "没有模板就没有输出文件（不论输出文件是否已存在）。");
        Assert.IsFalse(none.HasVersionFile, "HasVersionFile 为 false 时界面才会禁用保存按钮。");
        Assert.AreEqual((0, 0, 0), (none.Major, none.Minor, none.Patch));
        Assert.IsTrue(none.IsGitRepo, "isGitRepo 默认 true，与磁盘上是否真有 .git 无关。");
    }

    // ════════════════════════════════════════════════════════════════════════
    //  RunHistoryViewModel
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Load_PreservesFileOrderAndFields()
    {
        var dir = NewTempDir();
        var path = WriteText(dir, "run-history.json", """
            [
              { "Operation": "Build", "StartedAt": "2026-01-02T03:04:05Z", "Elapsed": "00:00:02", "Status": "Success", "ProjectNames": ["App", "Lib"] },
              { "Operation": "Git Pull", "StartedAt": "2026-01-01T00:00:00Z", "Elapsed": "00:00:01", "Status": "Failed", "ProjectNames": [] }
            ]
            """);

        var vm = new RunHistoryViewModel(new RunHistoryService(path));
        vm.Load();

        Assert.AreEqual(2, vm.Entries.Count);
        Assert.AreEqual("Build", vm.Entries[0].Operation,
            "界面顺序应等于文件顺序（服务不做排序，最新的在最前由 Append 保证）。");
        Assert.AreEqual("Git Pull", vm.Entries[1].Operation);
        Assert.AreEqual(new DateTime(2026, 1, 2), vm.Entries[0].StartedAt.Date, "时间戳应完整读回。");
        Assert.AreEqual("00:00:02", vm.Entries[0].Elapsed, "耗时字符串原样保留（不要重新格式化）。");
        Assert.AreEqual("Success", vm.Entries[0].Status);
        Assert.AreEqual("App, Lib", vm.Entries[0].ProjectNamesDisplay, "多个项目名按 ', ' 连接。");
        Assert.AreEqual(0, vm.Entries[1].ProjectNames.Count, "空项目列表要保持为空，不能变成 null。");

        vm.Load();

        Assert.AreEqual(2, vm.Entries.Count, "重复 Load 必须先清空再填充，否则重新打开窗口会看到重复记录。");
    }

    [TestMethod]
    public void Load_ToleratesMissingEmptyOrCorruptFiles()
    {
        var dir = NewTempDir();

        var missingVm = new RunHistoryViewModel(new RunHistoryService(Path.Combine(dir, "missing.json")));
        missingVm.Load();
        Assert.AreEqual(0, missingVm.Entries.Count, "历史文件还没生成时窗口应是空列表而不是异常。");

        var emptyPath = WriteText(dir, "empty.json", "[]");
        var emptyVm = new RunHistoryViewModel(new RunHistoryService(emptyPath));
        emptyVm.Load();
        Assert.AreEqual(0, emptyVm.Entries.Count, "空数组就是空列表。");

        var corruptPath = WriteText(dir, "corrupt.json", "{ not json at all");
        var corruptVm = new RunHistoryViewModel(new RunHistoryService(corruptPath));
        corruptVm.Load();
        Assert.AreEqual(0, corruptVm.Entries.Count,
            "损坏的历史文件只能退化成空列表：既不能崩窗口，也不能冒出假记录。");
    }

    // ════════════════════════════════════════════════════════════════════════
    //  ScriptEntryViewModel
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Constructor_MapsEntryFieldsAndCreatesOneRowPerConfiguration()
    {
        var entry = new ScriptEntry
        {
            Name = "deploy",
            ScriptPath = @"C:\tools\deploy.ps1",
            RunAfterBuild = false
        };
        entry.Arguments["Release|Any CPU"] = "--release";

        var vm = new ScriptEntryViewModel(
            entry, new[] { "Debug|Any CPU", "Release|Any CPU" }, @"C:\proj");

        Assert.AreEqual("deploy", vm.Name);
        Assert.AreEqual(@"C:\tools\deploy.ps1", vm.ScriptPath);
        Assert.IsFalse(vm.RunAfterBuild, "RunAfterBuild=false 的脚本不能被界面悄悄改回 true。");
        Assert.IsNotNull(vm.BrowseCommand, "界面要能绑定浏览按钮命令（不执行它，避免弹窗）。");

        Assert.AreEqual(2, vm.ConfigurationArguments.Count, "每个配置一行参数输入。");
        Assert.AreEqual("Debug|Any CPU", vm.ConfigurationArguments[0].Configuration,
            "行的顺序应跟随传入的配置列表，界面列才不会乱。");
        Assert.AreEqual(string.Empty, vm.ConfigurationArguments[0].Arguments,
            "没配参数的配置要给空串而不是 null，绑定到 TextBox 才不会显示空白异常。");
        Assert.AreEqual("--release", vm.ConfigurationArguments[1].Arguments,
            "已存的参数要落到对应配置行。");
    }

    [TestMethod]
    public void ToScriptEntry_DropsBlankArgumentsAndKeepsConfiguredValues()
    {
        var vm = new ScriptEntryViewModel(
            new ScriptEntry { Name = "deploy", ScriptPath = @"C:\tools\deploy.ps1", RunAfterBuild = false },
            new[] { "Debug|Any CPU", "Release|Any CPU" });

        vm.ConfigurationArguments[1].Arguments = "--release --verbose";
        var result = vm.ToScriptEntry();

        Assert.AreEqual("deploy", result.Name);
        Assert.AreEqual(@"C:\tools\deploy.ps1", result.ScriptPath);
        Assert.IsFalse(result.RunAfterBuild);
        Assert.AreEqual(1, result.Arguments.Count,
            "空参数不应写进字典，否则配置文件里会堆满无意义的空条目。");
        Assert.AreEqual("--release --verbose", result.Arguments["Release|Any CPU"],
            "参数应以配置为键回写，构建时按 project.SelectedConfiguration 取用。");
    }

    [TestMethod]
    public void ToScriptEntry_PreservesArgumentsForConfigurationsHiddenFromTheEditor()
    {
        var entry = new ScriptEntry { Name = "deploy", ScriptPath = @"C:\tools\deploy.ps1" };
        entry.Arguments["Debug|Any CPU"] = "--debug";
        entry.Arguments["Release|Any CPU"] = "--release";
        entry.Arguments["Staging|Any CPU"] = "--staging";

        // 当前工程的 csproj 只列出 Release；Debug/Staging 是外部编辑或旧配置留下的参数。
        var vm = new ScriptEntryViewModel(entry, new[] { "Release|Any CPU" });
        vm.ConfigurationArguments[0].Arguments = "--release --verbose";

        var result = vm.ToScriptEntry();
        Assert.AreEqual("--release --verbose", result.Arguments["Release|Any CPU"]);
        Assert.AreEqual("--debug", result.Arguments["Debug|Any CPU"],
            "界面上看不到的配置参数不能被丢掉。");
        Assert.AreEqual("--staging", result.Arguments["Staging|Any CPU"],
            "旧配置/被删配置的参数要原样保留。");
    }

    [TestMethod]
    public void ToScriptEntry_BlankVisibleRowRemovesOnlyThatConfiguration()
    {
        var entry = new ScriptEntry { Name = "deploy", ScriptPath = @"C:\tools\deploy.ps1" };
        entry.Arguments["Debug|Any CPU"] = "--debug";
        entry.Arguments["Release|Any CPU"] = "--release";

        var vm = new ScriptEntryViewModel(entry, new[] { "Release|Any CPU" });
        vm.ConfigurationArguments[0].Arguments = "";

        var result = vm.ToScriptEntry();
        Assert.IsFalse(result.Arguments.ContainsKey("Release|Any CPU"),
            "用户清空当前配置行时应删除该配置，而不是保留旧值。");
        Assert.AreEqual("--debug", result.Arguments["Debug|Any CPU"],
            "清空一个配置不能影响其他未展示配置。");
    }

    [TestMethod]
    public void EditingFields_RaisesPropertyChanged_OncePerRealChange()
    {
        var vm = new ScriptEntryViewModel(new ScriptEntry(), new[] { "Debug|Any CPU" });
        var changed = RecordPropertyChanges(vm);
        var rowChanged = RecordPropertyChanges(vm.ConfigurationArguments[0]);

        vm.Name = "renamed";
        vm.ScriptPath = @"C:\new.ps1";
        vm.RunAfterBuild = false;
        vm.Name = "renamed";                                        // 同值：不应再通知
        vm.ConfigurationArguments[0].Arguments = "-x";              // 行 VM 的通知（在行实例上观察）

        CollectionAssert.Contains(changed, nameof(ScriptEntryViewModel.Name));
        CollectionAssert.Contains(changed, nameof(ScriptEntryViewModel.ScriptPath),
            "脚本路径变了要通知（界面上还有依赖它的显示）。");
        CollectionAssert.Contains(changed, nameof(ScriptEntryViewModel.RunAfterBuild));
        CollectionAssert.Contains(rowChanged, nameof(ConfigurationArgumentEntry.Arguments),
            "每行参数也要能通知，否则编辑后视图不刷新。");
        Assert.AreEqual(1, changed.Count(n => n == nameof(ScriptEntryViewModel.Name)),
            "重复赋同值不应重复通知，避免无谓的界面刷新。");
    }

    // ════════════════════════════════════════════════════════════════════════
    //  ProjectDetailViewModel
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void OutputAndDependencyCollections_AreTheProjectOwnInstances()
    {
        var project = new ProjectItem { Name = "Demo", FilePath = @"C:\repo\Demo.csproj" };
        var vm = new ProjectDetailViewModel(project);

        Assert.AreSame(project.BuildOutputLines, vm.BuildOutput, "详情页必须直接代理 Build 输出，不能复制。");
        Assert.AreSame(project.ScriptOutputLines, vm.ScriptOutput, "脚本输出同理。");
        Assert.AreSame(project.GitOutputLines, vm.GitOutput, "Git 输出同理。");
        Assert.AreSame(project.DependencyNames, vm.Dependencies, "依赖列表就是 ProjectItem 里那份。");
    }

    [TestMethod]
    public void ClearCommands_OnlyClearTheirOwnCollection_AndCanExecuteFollowsCount()
    {
        var project = new ProjectItem { Name = "Demo", FilePath = @"C:\repo\Demo.csproj" };
        var vm = new ProjectDetailViewModel(project);
        project.BuildOutputLines.Add(new OutputLine("building", OutputLineType.Heading));
        project.ScriptOutputLines.Add(new OutputLine("scripting", OutputLineType.Normal));

        Assert.IsTrue(vm.ClearBuildOutputCommand.CanExecute(null), "有输出时清除按钮应可用。");
        Assert.IsFalse(vm.ClearGitOutputCommand.CanExecute(null),
            "Git 输出为空时按钮应是灰的（命令可用性跟随集合项数）。");

        vm.ClearBuildOutputCommand.Execute(null);

        Assert.AreEqual(0, project.BuildOutputLines.Count);
        Assert.AreEqual(1, project.ScriptOutputLines.Count, "清 Build 日志不能顺手清掉 Script 日志。");
        Assert.IsFalse(vm.ClearBuildOutputCommand.CanExecute(null), "清空后命令应立即变为不可用。");
    }

    [TestMethod]
    public void ForwardedProperties_Notify_WhenTheProjectChanges()
    {
        var project = new ProjectItem { Name = "旧名", FilePath = @"C:\repo\X.csproj" };
        var vm = new ProjectDetailViewModel(project);
        var changed = RecordPropertyChanges(vm);

        Assert.AreEqual(0, vm.ActiveTab, "默认停在 Build 标签页（0）。");
        vm.ActiveTab = 2;
        project.Name = "新名";
        project.BuildStatus = BuildStatus.Building;
        project.GitStatus = GitStatus.Success;
        project.DependencyNames.Add("Lib");

        Assert.AreEqual("新名", vm.Name);
        Assert.AreEqual(BuildStatus.Building, vm.BuildStatus, "状态要实时反映到详情页徽标。");
        Assert.AreEqual(GitStatus.Success, vm.GitStatus);
        CollectionAssert.AreEqual(new[] { "Lib" }, vm.Dependencies.ToArray());

        CollectionAssert.Contains(changed, nameof(ProjectDetailViewModel.Name));
        CollectionAssert.Contains(changed, nameof(ProjectDetailViewModel.BuildStatus));
        CollectionAssert.Contains(changed, nameof(ProjectDetailViewModel.GitStatus));
        CollectionAssert.Contains(changed, nameof(ProjectDetailViewModel.ActiveTab),
            "切换标签页也要通知，否则界面不回写选中项。");
    }

    // ════════════════════════════════════════════════════════════════════════
    //  WorkspaceService
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Slug_ReplacesIllegalCharacters_TrimsAndFallsBackToWorkspace()
    {
        Assert.AreEqual("发布-v2", WorkspaceService.Slug("发布 v2!"),
            "字母数字保留，其余折叠成 '-'，首尾的 '-' 裁掉。");
        Assert.AreEqual("spaced", WorkspaceService.Slug("  spaced  "), "首尾空白先裁掉再转换。");
        Assert.AreEqual("a-b", WorkspaceService.Slug("a.b"), "点号对目录名不友好，也折叠成 '-'。");
        Assert.AreEqual("workspace", WorkspaceService.Slug("!!!"),
            "全是非法字符时必须有兜底名，否则目录名为空会直接创建失败。");
        Assert.AreEqual(40, WorkspaceService.Slug(new string('a', 64)).Length,
            "目录名要限长，避免超长路径问题。");
    }

    [TestMethod]
    public void Create_ReservedDeviceName_UsesWorkspaceFallbackId()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());

        var first = service.Create("名称", "NUL");
        Assert.AreEqual("workspace", first.Id,
            "Windows 保留设备名不能当目录名（会创建失败或行为诡异），必须换兜底 id。");

        var second = service.Create("名称2", "com3");
        Assert.AreEqual("workspace-2", second.Id,
            "第二个保留名同样要兜底，并且拿到唯一后缀。");
        Assert.AreNotEqual(first.Id, second.Id);
    }

    [TestMethod]
    public void Create_TrimsDisplayName_AndRejectsWhitespaceOnlyNames()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());
        var workspace = service.Create("  发布  ");

        Assert.AreEqual("发布", workspace.Name, "显示名首尾空白应被裁掉。");
        Assert.AreEqual("发布", workspace.Id, "目录名（身份）也基于裁剪后的名字。");

        Assert.ThrowsException<ArgumentException>(() => service.Create("   "),
            "纯空白名称应被拒绝：否则会撞出同名/空名目录。");
    }

    [TestMethod]
    public void RenameAndDelete_UnknownIds_ReturnFalseWithoutSideEffects()
    {
        var service = new WorkspaceService(NewTempDir(), NewTempDir());
        var a = service.Create("A");
        var b = service.Create("B");

        Assert.IsFalse(service.Rename("no-such-id", "x"),
            "未知工作区不能凭空写出一份 workspace.json。");
        Assert.IsFalse(service.Delete("no-such-id"),
            "未知 id 应返回 false，而不是抛异常或删掉别的目录。");
        Assert.AreEqual(2, service.List().Count, "两次失败都不能影响已有工作区。");

        Assert.IsTrue(service.Rename(b.Id, " B2 "));
        Assert.AreEqual("B2", service.Find(b.Id)!.Name, "重命名要裁掉首尾空白并持久化。");
        Assert.ThrowsException<ArgumentException>(() => service.Rename(b.Id, "   "),
            "重命名成空白名同样应被拒绝。");

        Assert.IsTrue(service.Delete(a.Id));
        Assert.IsNull(service.Find(a.Id), "删除后不应再被列举出来。");
        Assert.AreEqual(b.Id, service.List()[0].Id, "删掉 A 之后只剩 B。");
    }

    [TestMethod]
    public void List_RecognizesManuallyCopiedDirectory_AndSkipsNoise()
    {
        var root = NewTempDir();
        var service = new WorkspaceService(root, NewTempDir());
        var workspaces = service.WorkspacesDirectory;
        Directory.CreateDirectory(workspaces);

        var manual = Path.Combine(workspaces, "Manual");
        Directory.CreateDirectory(manual);
        WriteText(manual, "projects.json", """{ "Projects": [] }""");

        Directory.CreateDirectory(Path.Combine(workspaces, "Empty"));      // 没有任何描述文件
        var hidden = Path.Combine(workspaces, ".trash");                   // 隐藏目录
        Directory.CreateDirectory(hidden);
        WriteText(hidden, "projects.json", "{}");

        var list = service.List();

        Assert.AreEqual(1, list.Count, "只有带 projects.json / workspace.json 的非隐藏目录才算工作区。");
        Assert.AreEqual("Manual", list[0].Id);
        Assert.AreEqual("Manual", list[0].Name, "没有 workspace.json 时用目录名当显示名（手工拷贝也能用）。");
        Assert.AreEqual(manual, list[0].Directory);

        Assert.AreEqual(0, new WorkspaceService(NewTempDir(), NewTempDir()).List().Count,
            "workspaces 目录还不存在时应返回空列表而不是抛异常。");
    }

    [TestMethod]
    public void ResolveStartupWorkspace_CorruptAppStateWithoutDefault_UsesFirstAvailable()
    {
        var root = NewTempDir();
        var service = new WorkspaceService(root, NewTempDir());
        var only = service.Create("Zeta");          // 刻意不叫 Default
        WriteText(root, "app.json", "{ broken json");

        Assert.IsNull(service.LastWorkspaceId, "app.json 损坏时应视为「没有记忆」，而不是让启动失败。");

        var resolved = service.ResolveStartupWorkspace();

        Assert.AreEqual(only.Id, resolved.Id,
            "没有记忆、也没有 Default 工作区时应落到列表里第一个可用工作区。");
        Assert.AreEqual(only.Id, service.LastWorkspaceId, "解析完成后要把它写回，下次启动就不用再猜。");
    }

    [TestMethod]
    public void WorkspaceInfo_EqualityAndNameNotification()
    {
        var a = new WorkspaceInfo { Id = "Default", Name = "one", Directory = @"C:\w\Default" };
        var b = new WorkspaceInfo { Id = "DEFAULT", Name = "two", Directory = @"C:\other" };

        Assert.IsTrue(a.Equals(b), "身份只看 Id，且大小写不敏感（Windows 目录名如此）。");
        Assert.AreEqual(a.GetHashCode(), b.GetHashCode(), "Equals 与 GetHashCode 必须一致。");
        Assert.IsFalse(a.Equals((WorkspaceInfo?)null));
        Assert.IsFalse(a.Equals(new WorkspaceInfo { Id = "Other", Name = "one", Directory = a.Directory }));

        var changed = RecordPropertyChanges(b);
        b.Name = "two";
        Assert.AreEqual(0, changed.Count, "同值赋值不应通知，否则列表会无谓刷新。");

        b.Name = "three";
        Assert.AreEqual(1, changed.Count);
        Assert.AreEqual(nameof(WorkspaceInfo.Name), changed[0]);
    }

    // ════════════════════════════════════════════════════════════════════════
    //  NodeCreationContext
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void ResolveProject_MatchesOnlyTheExactFilePath()
    {
        const string path = @"C:\repo\App\App.csproj";
        var project = new ProjectItem { Name = "App", FilePath = path };
        var context = new NodeCreationContext
        {
            OnOutput = _ => { },
            Projects = [project],
            Repos = []
        };

        Assert.AreSame(project, context.ResolveProject(path));

        Assert.IsNull(context.ResolveProject("App"),
            "解析键只有 FilePath：项目名不是键，同名工程不会互相顶替。");
        Assert.IsNull(context.ResolveProject(path + @"\"),
            "比较是纯字符串，不做路径归一化 —— 尾部分隔符不同就不匹配。");
        Assert.IsNull(context.ResolveProject(" " + path),
            "配置里的脏字符串不会被自动 Trim，解析失败应返回 null 而不是猜。");
        Assert.IsNull(context.ResolveProject(@"repo\App\App.csproj"),
            "相对路径对不上工程里存的绝对路径。");
    }

    [TestMethod]
    public void ResolveRepo_TakesTheFirstExactRootMatch()
    {
        var first = new RepoVersionInfo { RepoRoot = @"C:\repo\A" };
        var second = new RepoVersionInfo { RepoRoot = @"C:\repo\A" };
        var context = new NodeCreationContext
        {
            OnOutput = _ => { },
            Projects = [],
            Repos = [first, second]
        };

        Assert.AreSame(first, context.ResolveRepo(@"C:\repo\A"),
            "仓库根重复时取第一个，后面的不会覆盖。");
        Assert.IsNull(context.ResolveRepo(@"C:\repo\A\"),
            "仓库根同样按精确字符串比较，末尾分隔符不同即不匹配。");
        Assert.IsNull(context.ResolveRepo(@"C:\repo"),
            "父目录不是仓库根。");
    }

    // ════════════════════════════════════════════════════════════════════════
    //  ProjectItem
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void GitOnly_FollowsFileExistence_AndFilePathChangeNotifiesDependents()
    {
        var dir = NewTempDir();
        var projectFile = WriteText(dir, "App.csproj", "<Project />");

        var project = new ProjectItem { Name = "App", FilePath = @"C:\not\on\disk\App.csproj" };
        Assert.IsTrue(project.GitOnly, "文件不存在 → 视为 Git-only（只做拉取/提交，没有可构建的东西）。");

        var changed = RecordPropertyChanges(project);
        project.FilePath = projectFile;

        CollectionAssert.AreEqual(
            new[]
            {
                nameof(ProjectItem.FilePath), nameof(ProjectItem.GitOnly),
                nameof(ProjectItem.DoBuild), nameof(ProjectItem.BuildPlanSummary)
            },
            changed.ToArray(),
            "改 FilePath 必须连带通知 GitOnly / DoBuild，否则界面上的构建复选框不会跟着变。");
        Assert.IsFalse(project.GitOnly, "文件真的存在时才不是 Git-only。");

        project.FilePath = dir;
        Assert.IsTrue(project.GitOnly, "目录没有可构建的项目文件，仍是 Git-only。");
    }

    [TestMethod]
    public void DoBuildAndDoRebuild_AreMutuallyExclusive_WithSaneDefaults()
    {
        var project = new ProjectItem { Name = "App", FilePath = @"C:\repo\App.csproj" };

        Assert.IsTrue(project.DoBuild, "默认是构建而不是重建。");
        Assert.IsFalse(project.DoRebuild);
        Assert.IsFalse(project.IsSkipped);
        Assert.AreEqual(BuildStatus.Idle, project.BuildStatus);
        Assert.AreEqual(GitStatus.Idle, project.GitStatus);
        Assert.AreEqual("Debug|Any CPU", project.SelectedConfiguration);
        CollectionAssert.AreEqual(new[] { "Debug|Any CPU", "Release|Any CPU" },
            project.AvailableConfigurations.ToArray(),
            "还没解析工程文件时，给两个最常用的组合兜底。");

        var changed = RecordPropertyChanges(project);
        project.DoRebuild = true;

        Assert.IsFalse(project.DoBuild,
            "勾了重建就必须取消构建，否则同一工程一次运行会被构建两遍。");
        CollectionAssert.Contains(changed, nameof(ProjectItem.DoRebuild));
        CollectionAssert.Contains(changed, nameof(ProjectItem.DoBuild));

        changed.Clear();
        project.DoRebuild = true;
        Assert.AreEqual(0, changed.Count, "同值赋值不应触发通知。");

        project.DoBuild = true;
        Assert.IsFalse(project.DoRebuild, "反过来也要互斥。");

        project.DoBuild = false;
        Assert.IsTrue(project.IsSkipped, "两个构建标记都为 false 时是显式跳过。");
        project.IsSkipped = true;
        Assert.IsFalse(project.DoBuild);
        Assert.IsFalse(project.DoRebuild);
        project.DoRebuild = true;
        Assert.IsFalse(project.IsSkipped, "重新选择重建后应退出跳过态。");
    }

    // ════════════════════════════════════════════════════════════════════════
    //  OutputLine.From
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void From_BlankTextIsEmpty_AndSeparatorNeedsFiveBoxDrawingChars()
    {
        Assert.AreEqual(OutputLineType.Empty, OutputLine.From(string.Empty).Type,
            "空串归为 Empty，界面才会按空行排版。");
        Assert.AreEqual(OutputLineType.Empty, OutputLine.From(null!).Type,
            "null 也不能抛：输出回调偶发收到 null 时界面不能崩。");

        Assert.AreEqual(OutputLineType.Separator, OutputLine.From(new string('─', 5)).Type,
            "≥5 个制表符宽的横线才当分隔线。");
        Assert.AreEqual(OutputLineType.Normal, OutputLine.From(new string('─', 4)).Type,
            "4 个不够长，只能算普通文本。");
        Assert.AreEqual(OutputLineType.Normal, OutputLine.From("-----").Type,
            "ASCII 短横不是分隔线（只认 U+2500）。");
        Assert.AreEqual("-----", OutputLine.From("-----").Text, "原文必须原样保留。");
    }

    [TestMethod]
    public void From_ClassifiesErrorsAndWarnings_WithZeroCountGuard()
    {
        Assert.AreEqual(OutputLineType.Error, OutputLine.From("[ERR] 编译失败").Type);
        Assert.AreEqual(OutputLineType.Error, OutputLine.From("[ERROR] boom").Type);
        Assert.AreEqual(OutputLineType.Error, OutputLine.From("✘ App").Type);
        Assert.AreEqual(OutputLineType.Error, OutputLine.From("Build FAILED").Type,
            "含 ' FAILED' 的总结行按错误着色。");
        Assert.AreEqual(OutputLineType.Error, OutputLine.From(@"App.cs(1,1): error CS0001: 未定义").Type,
            "msbuild 的 ': error ' 行是错误。");
        Assert.AreEqual(OutputLineType.Normal, OutputLine.From("0 error(s): error summary").Type,
            "以 '0 ' 开头的汇总行是在报告「零错误」，不能染成红色。");

        Assert.AreEqual(OutputLineType.Warning, OutputLine.From("⏭ 已跳过").Type,
            "跳过标记按警告色提示。");
        Assert.AreEqual(OutputLineType.Warning, OutputLine.From(@"App.cs(2,2): warning CS0168: 未使用").Type);
        Assert.AreEqual(OutputLineType.Normal, OutputLine.From("0 warnings: warning summary").Type,
            "零警告的汇总行同理，不该染色。");
    }

    [TestMethod]
    public void From_ClassifiesSuccessHeadingAndInfo_WithSpecificTypesWinning()
    {
        Assert.AreEqual(OutputLineType.Success, OutputLine.From("✔ App").Type);
        Assert.AreEqual(OutputLineType.Success, OutputLine.From("Build succeeded.").Type);
        Assert.AreEqual(OutputLineType.Success, OutputLine.From("Build succeeded").Type,
            "没有句点的前缀形式也要认。");

        Assert.AreEqual(OutputLineType.Heading, OutputLine.From("▶  Building: App.csproj").Type,
            "阶段标题（注意 ▶ 后是两个空格）按标题着色。");
        Assert.AreEqual(OutputLineType.Heading, OutputLine.From("Running scripts for: App").Type);
        Assert.AreEqual(OutputLineType.Heading, OutputLine.From("Build order: A → B").Type);
        Assert.AreEqual(OutputLineType.Heading, OutputLine.From("Rebuild order: A").Type);

        Assert.AreEqual(OutputLineType.Info, OutputLine.From("📜 script output").Type);
        Assert.AreEqual(OutputLineType.Info, OutputLine.From("Build complete in 00:00:02").Type);
        Assert.AreEqual(OutputLineType.Info, OutputLine.From("Rebuild complete").Type);
        Assert.AreEqual(OutputLineType.Info, OutputLine.From("Git pull finished").Type,
            "Git 开头的行是信息性输出。");

        Assert.AreEqual(OutputLineType.Success, OutputLine.From("Git ✔ 完成").Type,
            "同时命中多条规则时，更具体的成功优先于 Git 信息。");
        Assert.AreEqual(OutputLineType.Error, OutputLine.From("Git FAILED").Type,
            "错误优先于 Git 信息。");
        Assert.AreEqual(OutputLineType.Normal, OutputLine.From("普通一行输出").Type);
    }
}
