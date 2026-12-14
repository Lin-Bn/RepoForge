using System.IO;
using System.Text;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Version;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// 版本链的「兑现承诺」回归：
/// <list type="bullet">
///   <item>模板里没有版本标记时必须报错，而不是原样写回 + 报成功（曾经的伪成功）；</item>
///   <item>(0,0,0) 不再被当作「没有版本」的哨兵；</item>
///   <item>VersionRead → VersionBump → VersionSave 通过 PipelineContext 真正串起来；</item>
///   <item>仓库配了 .repoforge-template.json 时，编辑器节点写输出文件而不是覆盖模板。</item>
/// </list>
/// </summary>
[TestClass]
public class VersionServiceTests
{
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
            try { Directory.Delete(dir, recursive: true); } catch { /* 测试清理失败不影响结论 */ }
        }
        _tempDirs.Clear();
    }

    private static PipelineContext RunContext() => new(_ => { }, CancellationToken.None);

    private static NodeCreationContext CreateContext() => new() { OnOutput = _ => { } };

    // ── 解析 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void TryParseVersion_DistinguishesMissingMarkerFromRealZeroVersion()
    {
        Assert.IsTrue(VersionService.TryParseVersion("return \"0.0.0\";", out var zero));
        Assert.AreEqual((0, 0, 0), zero, "0.0.0 是合法版本号，不能与「解析失败」混为一谈。");

        Assert.IsFalse(VersionService.TryParseVersion("no version here", out _));
    }

    [TestMethod]
    [DataRow("inline { return \"1.2.3\"; }")]
    [DataRow("{{ '1.2.3' }}")]
    [DataRow("{{ \"1.2.3\" }}")]
    [DataRow("{{ version }}")]
    public void TryApplyVersion_RecognizesEverySupportedForm(string template)
    {
        Assert.IsTrue(VersionService.TryApplyVersion(template, 4, 5, 6, out var rendered));
        StringAssert.Contains(rendered, "4.5.6");
    }

    [TestMethod]
    public void TryApplyVersion_ReturnsFalseWhenNoMarker()
    {
        Assert.IsFalse(VersionService.TryApplyVersion("just text", 1, 2, 3, out var rendered));
        Assert.AreEqual("just text", rendered, "失败时不得改动内容。");
    }

    [TestMethod]
    public void TryApplyVersion_ReplacesAllMarkersInMixedTemplate()
    {
        const string template =
            "inline QString version() { return \"1.0.0\"; }\n" +
            "const char* suffix = \"{{ version }}\";\n" +
            "const char* literal = \"{{ '1.0.0' }}\";";

        Assert.IsTrue(VersionService.TryApplyVersion(template, 4, 5, 6, out var rendered));
        Assert.IsFalse(rendered.Contains("{{ version }}"), "占位符必须一起替换，不能因为先命中 return 字面量就提前返回。");
        Assert.IsFalse(rendered.Contains("{{ '1.0.0' }}"), "Jinja 字面量也必须一起替换。");
        Assert.IsFalse(rendered.Contains("1.0.0"), "旧版本号不能残留在混合模板里。");
        Assert.AreEqual(3, CountOccurrences(rendered, "4.5.6"), "三处标记都应写成 4.5.6。");
    }

    [TestMethod]
    public void TryApplyVersion_ReplacesMixedMarkersRegardlessOfOrder()
    {
        const string template =
            "const char* first = \"{{ version }}\";\n" +
            "inline QString version() { return \"1.0.0\"; }";

        Assert.IsTrue(VersionService.TryApplyVersion(template, 2, 3, 4, out var rendered));
        Assert.IsFalse(rendered.Contains("{{ version }}"));
        Assert.IsFalse(rendered.Contains("1.0.0"));
        Assert.AreEqual(2, CountOccurrences(rendered, "2.3.4"));
    }

    private static int CountOccurrences(string value, string needle)
    {
        var count = 0;
        for (var index = value.IndexOf(needle, StringComparison.Ordinal);
             index >= 0;
             index = value.IndexOf(needle, index + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    [TestMethod]
    public void ApplyVersion_ThrowsWhenNoMarker()
    {
        Assert.ThrowsException<InvalidOperationException>(
            () => VersionService.ApplyVersion("just text", 1, 2, 3));
    }

    // ── 写盘 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void SaveVersion_ThrowsWhenTemplateHasNoMarker_AndLeavesFileUntouched()
    {
        var dir = NewTempDir();
        var file = Path.Combine(dir, "version.h");
        File.WriteAllText(file, "no marker at all");
        var info = new RepoForge.Models.RepoVersionInfo
        {
            TemplatePath = file,
            VersionFilePath = file,
            Major = 1,
            Minor = 2,
            Patch = 3
        };

        Assert.ThrowsException<InvalidOperationException>(() => VersionService.SaveVersion(info));
        Assert.AreEqual("no marker at all", File.ReadAllText(file), "失败时不得留下半成品。");
    }

    [TestMethod]
    public void SaveVersion_RendersVersionAndPreservesCppSyntax()
    {
        var dir = NewTempDir();
        var file = Path.Combine(dir, "version.h");
        File.WriteAllText(file, "inline QString version() { return \"1.2.3\"; }");
        var info = new RepoForge.Models.RepoVersionInfo
        {
            TemplatePath = file,
            VersionFilePath = file,
            Major = 7,
            Minor = 8,
            Patch = 9
        };

        VersionService.SaveVersion(info);

        var written = File.ReadAllText(file);
        StringAssert.Contains(written, "7.8.9");
        StringAssert.Contains(written, "return", "C++ 语法骨架必须保留。");
    }

    // ── 节点：读取 / 递增 ───────────────────────────────────────────────────

    [TestMethod]
    public async Task VersionReadNode_FileWithoutVersion_FailsInsteadOfReportingZero()
    {
        var dir = NewTempDir();
        var file = Path.Combine(dir, "version.h");
        File.WriteAllText(file, "nothing to parse");

        var type = new VersionReadNodeType();
        var node = type.CreateNode(new VersionReadNodeConfig { FilePath = file }, CreateContext());

        var result = await node.ExecuteAsync(RunContext(), null);

        Assert.IsFalse(result.Success, "解析不到版本必须失败，否则 Bump 会把 0.0.0 当成真版本。");
    }

    [TestMethod]
    public async Task VersionBumpNode_BumpsGenuineZeroVersion()
    {
        var type = new VersionBumpNodeType();
        var node = type.CreateNode(new VersionBumpNodeConfig
        {
            InputKey = "CurrentVersion",
            Strategy = "patch",
            OutputKey = "BumpedVersion"
        }, CreateContext());

        var context = RunContext();
        context.Set("CurrentVersion", (0, 0, 0));

        var result = await node.ExecuteAsync(context, null);

        Assert.IsTrue(result.Success, "0.0.0 应该可以递增。");
        Assert.AreEqual((0, 0, 1), context.Get<(int, int, int)>("BumpedVersion"));
    }

    [TestMethod]
    public async Task VersionBumpNode_MissingInput_Fails()
    {
        var type = new VersionBumpNodeType();
        var node = type.CreateNode(new VersionBumpNodeConfig { InputKey = "NothingHere" }, CreateContext());

        var result = await node.ExecuteAsync(RunContext(), null);

        Assert.IsFalse(result.Success);
    }

    // ── 端到端：Read → Bump → Save ──────────────────────────────────────────

    [TestMethod]
    public async Task VersionChain_ReadBumpSave_WritesBumpedVersionToDisk()
    {
        var dir = NewTempDir();
        var file = Path.Combine(dir, "version.h");
        File.WriteAllText(file, "inline { return \"1.2.3\"; }");

        var context = RunContext();
        var creation = CreateContext();

        var read = new VersionReadNodeType().CreateNode(
            new VersionReadNodeConfig { FilePath = file }, creation);
        Assert.IsTrue((await read.ExecuteAsync(context, null)).Success);

        var bump = new VersionBumpNodeType().CreateNode(new VersionBumpNodeConfig
        {
            InputKey = "CurrentVersion",
            Strategy = "patch",
            OutputKey = "BumpedVersion"
        }, creation);
        Assert.IsTrue((await bump.ExecuteAsync(context, null)).Success);

        // 关键：Save 不再只读配置——它从上下文取 Bump 的结果
        var save = new VersionSaveNodeType().CreateNode(new VersionSaveNodeConfig
        {
            VersionFilePath = file,
            VersionInputKey = "BumpedVersion"
        }, creation);
        var saveResult = await save.ExecuteAsync(context, null);

        Assert.IsTrue(saveResult.Success, saveResult.ErrorMessage ?? "save 应成功");
        var written = File.ReadAllText(file);
        StringAssert.Contains(written, "1.2.4");
    }

    [TestMethod]
    public async Task VersionSaveNode_InputKeyMissing_FailsWithoutWriting()
    {
        var dir = NewTempDir();
        var file = Path.Combine(dir, "version.h");
        File.WriteAllText(file, "inline { return \"1.2.3\"; }");

        var node = new VersionSaveNodeType().CreateNode(new VersionSaveNodeConfig
        {
            VersionFilePath = file,
            VersionInputKey = "NoSuchKey"
        }, CreateContext());

        var result = await node.ExecuteAsync(RunContext(), null);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("inline { return \"1.2.3\"; }", File.ReadAllText(file));
    }

    // ── 编辑器路径不再覆盖模板 ──────────────────────────────────────────────

    [TestMethod]
    public async Task VersionSaveNode_WithTemplateProfile_WritesOutputAndLeavesTemplateIntact()
    {
        var repo = NewTempDir();
        var ciDir = Path.Combine(repo, "CI");
        Directory.CreateDirectory(ciDir);
        var template = Path.Combine(ciDir, "version.h.j2");
        const string templateContent = "inline { return \"1.2.3\"; }";
        File.WriteAllText(template, templateContent);
        File.WriteAllText(Path.Combine(repo, ".repoforge-template.json"),
            """{ "FilePath": "CI/version.h.j2", "OutputFile": "" }""");

        var output = Path.Combine(repo, "version.h");
        var type = new VersionSaveNodeType();
        var cfg = (VersionSaveNodeConfig)type.CreateDefaultConfig();   // 0.0.1
        cfg.RepoRoot = repo;
        cfg.VersionFilePath = output;

        var node = type.CreateNode(cfg, CreateContext());
        var result = await node.ExecuteAsync(RunContext(), null);

        Assert.IsTrue(result.Success, result.ErrorMessage ?? "save 应成功");
        Assert.AreEqual(templateContent, File.ReadAllText(template),
            "模板必须保持原样 —— 原地渲染会把 .j2 变成死文件。");
        Assert.IsTrue(File.Exists(output), "应写入配置指定的输出文件。");
        StringAssert.Contains(File.ReadAllText(output), "0.0.1");
    }
}
