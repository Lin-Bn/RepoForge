using System.IO;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins;
using RepoForge.Plugins.Git;
using RepoForge.Plugins.Script;
using RepoForge.Services;
using RepoForge.Views.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 第二轮审计发现的缺陷的回归测试。
/// 覆盖：脚本解释器分派（.py/.sh）、脚本路径为空、插件卸载、git 参数转义、
/// “没有可提交内容”不应算失败。
/// </summary>
[TestClass]
public class AuditRound2Tests
{
    // ── 脚本解释器分派 ──────────────────────────────────────────────────────
    // 回归：.py/.sh 曾被当作可执行文件直接 CreateProcess → Win32Exception，
    // 而属性面板的文件过滤器又明确允许这两种扩展名。

    [TestMethod]
    public void ResolveLaunch_PowerShell_UsesPowershellWithBypass()
    {
        var launch = ScriptService.ResolveLaunch(@"C:\s\a.ps1", "-x 1");

        Assert.AreEqual("powershell.exe", launch.Executor);
        StringAssert.Contains(launch.Arguments, "-ExecutionPolicy Bypass");
        StringAssert.Contains(launch.Arguments, @"-File ""C:\s\a.ps1""");
        StringAssert.Contains(launch.Arguments, "-x 1");
    }

    [TestMethod]
    public void ResolveLaunch_Batch_UsesCmdWithSlashC()
    {
        var launch = ScriptService.ResolveLaunch(@"C:\s\a.bat", "");

        Assert.AreEqual("cmd.exe", launch.Executor);
        StringAssert.Contains(launch.Arguments, "/c");
        StringAssert.Contains(launch.Arguments, @"C:\s\a.bat");
    }

    [DataTestMethod]
    [DataRow(@"C:\s\a.py")]
    [DataRow(@"C:\s\a.PY")]
    [DataRow(@"C:\s\a.sh")]
    public void ResolveLaunch_InterpreterBackedScripts_NeverUseTheScriptAsExecutor(string scriptPath)
    {
        var launch = ScriptService.ResolveLaunch(scriptPath, "--flag");

        Assert.AreNotEqual(scriptPath, launch.Executor, "脚本本身不是可执行文件，必须交给解释器。");
        Assert.IsFalse(launch.Executor.EndsWith(".py", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(launch.Executor.EndsWith(".sh", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(launch.Arguments, scriptPath);
        StringAssert.Contains(launch.Arguments, "--flag");
    }

    [TestMethod]
    public void ResolveLaunch_Python_FallsBackToAPathReachableName()
    {
        var executor = Path.GetFileName(ScriptService.ResolveLaunch(@"C:\s\a.py", "").Executor);

        // PATH 上可能找到 py.exe / python.exe 的完整路径；都没有时也必须给出可查找到的原因（python）
        Assert.IsTrue(
            executor.Equals("python", StringComparison.OrdinalIgnoreCase) ||
            executor.Equals("python.exe", StringComparison.OrdinalIgnoreCase) ||
            executor.Equals("py.exe", StringComparison.OrdinalIgnoreCase),
            $"意外的 Python 解释器：{executor}");
    }

    [TestMethod]
    public void ResolveLaunch_Executable_PassesThrough()
    {
        var launch = ScriptService.ResolveLaunch(@"C:\s\a.exe", "-v");

        Assert.AreEqual(@"C:\s\a.exe", launch.Executor);
        Assert.AreEqual("-v", launch.Arguments);
    }

    [TestMethod]
    public void FindOnPath_PrefersThePythonLauncherOverPlainPython()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "python.exe"), string.Empty);
            File.WriteAllText(Path.Combine(dir, "py.exe"), string.Empty);

            Assert.AreEqual(
                Path.Combine(dir, "py.exe"),
                ScriptService.FindOnPath("py.exe", dir));
            Assert.AreEqual(
                Path.Combine(dir, "python.exe"),
                ScriptService.FindOnPath("python.exe", dir));
            Assert.IsNull(ScriptService.FindOnPath("bash.exe", dir), "目录里没有 bash.exe 时应返回 null。");
        }
        finally { Cleanup(dir); }
    }

    [TestMethod]
    public void FindBash_PrefersGitForWindowsOverWhateverIsOnPath()
    {
        // System32\bash.exe 是 WSL 的 bash，拿 Windows 路径去跑必然失败 → 优先用 Git 自带的
        var root = NewTempDir();
        try
        {
            var bin = Path.Combine(root, "Git", "bin");
            Directory.CreateDirectory(bin);
            var bash = Path.Combine(bin, "bash.exe");
            File.WriteAllText(bash, string.Empty);

            Assert.AreEqual(bash, ScriptService.FindBash(root));
        }
        finally { Cleanup(root); }
    }

    [TestMethod]
    public void FindBash_FallsBackToPathWhenGitIsNotInstalledThere()
    {
        var root = NewTempDir();
        try
        {
            // 注入的 ProgramFiles 下没有 Git → 退回 PATH 查找（找不到就是 null，交给调用方报错）
            var found = ScriptService.FindBash(root);
            Assert.IsTrue(found == null || File.Exists(found), "返回值必须是一个真实存在的文件路径。");
        }
        finally { Cleanup(root); }
    }

    [TestMethod]
    public void FindOnPath_EmptyOrMissingPath_ReturnsNull()
    {
        Assert.IsNull(ScriptService.FindOnPath("py.exe", ""));
        Assert.IsNull(ScriptService.FindOnPath("py.exe", "   "));
        // 真实 PATH 中不存在这个名字 → 必须返回 null 而不是抛异常
        Assert.IsNull(ScriptService.FindOnPath("repoforge-definitely-missing-tool.exe"));
    }

    // ── 脚本路径为空（模板里写成 null） ─────────────────────────────────────

    [TestMethod]
    public void ScriptNode_NullScriptPath_DoesNotThrow()
    {
        // 回归：DeriveName 对 null 调 .Trim() → NullReferenceException
        var type = new ScriptNodeType();
        var cfg = new ScriptNodeConfig { NodeTypeId = "Script", ScriptPath = null! };

        Assert.IsNull(type.GetNodeTitle(cfg), "路径为空时不应给出标题（由画布用默认标题兜底）。");

        var node = type.CreateNode(cfg, new NodeCreationContext { OnOutput = _ => { } });
        Assert.IsNotNull(node);
    }

    [TestMethod]
    public void ScriptNode_JsonNullScriptPath_LoadsAndCreates()
    {
        var cfg = System.Text.Json.JsonSerializer.Deserialize<ScriptNodeConfig>(
            """{"ScriptPath":null,"Arguments":"-x"}""")!;

        var type = new ScriptNodeType();
        Assert.IsNull(type.GetNodeTitle(cfg));
        Assert.IsNotNull(type.CreateNode(cfg, new NodeCreationContext { OnOutput = _ => { } }));
    }

    // ── 删除字段后旧模板仍可载入 ────────────────────────────────────────────

    [TestMethod]
    public void DeserializeFromJson_LegacyNodeWithRemovedLogFilePath_StillLoads()
    {
        // LogFilePath 过去只被序列化、从未被读取，已删除；老模板里的这个字段必须被安静忽略。
        // 用匿名对象拼 JSON：模板里 Kind 是枚举的**数字**形式，这样也不用写死具体数值。
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            Nodes = new[]
            {
                new
                {
                    Id = "n1",
                    Kind = PipelineNodeKind.MSBuild,
                    X = 10.0,
                    Y = 20.0,
                    DisplayName = "build",
                    ProjectName = @"C:\repo\App.csproj",   // 旧扁平字段（历史上存的是工程文件路径）
                    LogFilePath = @"C:\old\build.log"
                }
            },
            Edges = Array.Empty<object>()
        });

        var vm = new RepoForge.ViewModels.Pipeline.PipelineCanvasViewModel();
        vm.SetNodeTypes(new NodeTypeCatalog([new RepoForge.Plugins.Build.MSBuildNodeType(new BuildService())]));
        vm.DeserializeFromJson(json);

        Assert.AreEqual(1, vm.Nodes.Count, "含已删除字段的旧模板仍应正常载入。");
        var cfg = vm.Nodes[0].Config as MSBuildNodeConfig;
        Assert.IsNotNull(cfg, "旧模板的扁平字段应被升级为 Config。");
        Assert.AreEqual(@"C:\repo\App.csproj", cfg!.ProjectPath);
    }

    // ── 读版本节点 ──────────────────────────────────────────────────────────

    [TestMethod]
    public void VersionReadNode_ValidFile_PublishesTheVersion()
    {
        var dir = NewTempDir();
        try
        {
            var file = Path.Combine(dir, "version.h");
            File.WriteAllText(file, "#define VERSION {{ '2.5.9' }}");

            var node = new RepoForge.Plugins.Version.VersionReadNodeType()
                .CreateNode(new VersionReadNodeConfig { NodeTypeId = "VersionRead", FilePath = file },
                    new NodeCreationContext { OnOutput = _ => { } });

            var context = new PipelineContext(_ => { }, CancellationToken.None);
            var result = node.ExecuteAsync(context, null).GetAwaiter().GetResult();

            Assert.IsTrue(result.Success);
            Assert.AreEqual((2, 5, 9), context.Get<(int, int, int)>("CurrentVersion"));
        }
        finally { Cleanup(dir); }
    }

    [TestMethod]
    public void VersionReadNode_MissingFile_FailsInsteadOfThrowing()
    {
        var missing = Path.Combine(Path.GetTempPath(), "repoforge-missing-" + Guid.NewGuid().ToString("N"), "version.h");

        var node = new RepoForge.Plugins.Version.VersionReadNodeType()
            .CreateNode(new VersionReadNodeConfig { NodeTypeId = "VersionRead", FilePath = missing },
                new NodeCreationContext { OnOutput = _ => { } });

        var result = node.ExecuteAsync(new PipelineContext(_ => { }, CancellationToken.None), null)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result.Success);
    }

    [TestMethod]
    public void VersionReadNode_CancelledToken_ReportsCancelledNotFailed()
    {
        var missing = Path.Combine(Path.GetTempPath(), "repoforge-cancel-" + Guid.NewGuid().ToString("N"), "version.h");

        var node = new RepoForge.Plugins.Version.VersionReadNodeType()
            .CreateNode(new VersionReadNodeConfig { NodeTypeId = "VersionRead", FilePath = missing },
                new NodeCreationContext { OnOutput = _ => { } });

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = node.ExecuteAsync(new PipelineContext(_ => { }, cts.Token), null)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Cancelled", result.ErrorMessage, "取消不应被报告为失败。");
    }

    // ── 插件卸载 ────────────────────────────────────────────────────────────
    [TestMethod]
    public void Unload_UnregistersTheNodeTypesOfThatPlugin()
    {
        var loader = new PluginLoader();
        loader.Register(new FakePlugin("p1"));

        Assert.AreEqual(1, loader.NodeTypes.Count);

        loader.Unload("p1");

        Assert.AreEqual(0, loader.Plugins.Count);
        Assert.AreEqual(0, loader.NodeTypes.Count, "卸载插件必须同时注销它的节点类型。");
        Assert.IsNull(loader.GetNodeType("Fake"));
    }

    [TestMethod]
    public void Unload_KeepsNodeTypesStillOwnedByAnotherPlugin()
    {
        var shared = new FakeNodeType();
        var loader = new PluginLoader();
        loader.Register(new SharingPlugin("p1", shared));
        loader.Register(new SharingPlugin("p2", shared));

        loader.Unload("p1");

        Assert.AreEqual(1, loader.NodeTypes.Count, "还有插件在用这个节点类型，不能注销。");

        loader.Unload("p2");
        Assert.AreEqual(0, loader.NodeTypes.Count);
    }

    [TestMethod]
    public void Register_ActivateThrows_RollsBackPartialRegistrations()
    {
        var loader = new PluginLoader();

        Assert.ThrowsException<InvalidOperationException>(
            () => loader.Register(new ThrowingPlugin("boom", new FakeNodeType())));

        Assert.AreEqual(0, loader.Plugins.Count, "激活失败不应留下插件记录。");
        Assert.AreEqual(0, loader.NodeTypes.Count, "激活失败应回滚已注册的节点类型。");
    }

    [TestMethod]
    public void Register_ActivateThrows_MustNotUnregisterAnotherPluginsType()
    {
        // 回归：重名且激活失败的插件曾把已注册的（内置）节点类型一起注销掉，
        // 于是工具箱还在、点一下却抛“节点类型未注册”。
        var loader = new PluginLoader();
        loader.Register(new FakePlugin("builtin"));
        Assert.IsNotNull(loader.GetNodeType("Fake"));

        Assert.ThrowsException<InvalidOperationException>(
            () => loader.Register(new ThrowingPlugin("evil", new FakeNodeType())));

        Assert.IsNotNull(loader.GetNodeType("Fake"), "重名插件激活失败不得影响已有注册。");
        Assert.AreEqual(1, loader.NodeTypes.Count);
        Assert.AreEqual(1, loader.Plugins.Count);
    }

    // ── git 参数转义 ────────────────────────────────────────────────────────

    [TestMethod]
    public void EscapeArg_OnlyEscapesBackslashesThatPrecedeAQuoteOrTheEnd()
    {
        Assert.AreEqual("no quotes", GitService.EscapeArg("no quotes"));
        Assert.AreEqual("a\\\"b", GitService.EscapeArg("a\"b"));                 // 引号被转义
        Assert.AreEqual(@"C:\temp\dir", GitService.EscapeArg(@"C:\temp\dir"));   // 普通路径不受影响
        Assert.AreEqual("x\\\\", GitService.EscapeArg("x\\"));                   // 结尾反斜杠必须翻倍
        Assert.AreEqual("a\\\\\\\"b", GitService.EscapeArg("a\\\"b"));             // 引号前的反斜杠翻倍后再转义引号
    }

    private const string Backslash = "\\";
    private const string Quote = "\"";

    [DataTestMethod]
    [DataRow("普通消息")]
    [DataRow("路径 C:\\temp\\ 与引号 \" 都不会丢")]
    [DataRow("结尾是反斜杠 \\")]
    [DataRow("引号前的反斜杠 " + Backslash + Quote)]
    [DataRow("反斜杠紧跟引号 " + Backslash + Backslash + Quote)]
    public void CommitAsync_MessageWithSpecialCharacters_RoundTripsExactly(string message)
    {
        // EscapeArg 写错时 git 收到的消息会被悄悄改掉（收尾引号被吃掉 / 反斜杠被翻倍 / 丢字符）
        var dir = NewTempDir();
        if (!Git(dir, "init -q")) { Cleanup(dir); Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        try
        {
            var file = Path.Combine(dir, "version.h");
            File.WriteAllText(file, string.Empty);
            Assert.IsTrue(Git(dir, "add version.h"));

            Assert.AreEqual(GitCommitResult.Committed,
                new GitService().CommitAsync(dir, file, message, _ => { }).GetAwaiter().GetResult());

            var log = new List<string>();
            Assert.IsTrue(GitService.RunGitAsync(dir, "log -1 --format=%s", log.Add, CancellationToken.None)
                .GetAwaiter().GetResult());
            Assert.AreEqual(message, string.Join(string.Empty, log).Trim(), "提交消息必须原样保存。");
        }
        finally { Cleanup(dir); }
    }

    // ── “没有可提交内容” = 成功 ─────────────────────────────────────────────

    private static bool Git(string repoRoot, string arguments)
        => GitService.RunGitAsync(repoRoot, arguments, _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();

    [TestMethod]
    public void CommitAsync_UnchangedFile_SucceedsInsteadOfAbortingThePipeline()
    {
        var dir = NewTempDir();
        if (!Git(dir, "init -q")) { Cleanup(dir); Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        try
        {
            var file = Path.Combine(dir, "version.h");
            File.WriteAllText(file, "#define VERSION \"1.0.0\"");

            Assert.IsTrue(Git(dir, "add version.h"));
            Assert.IsTrue(Git(dir, "-c user.email=t@t.local -c user.name=t commit -q -m init"));

            // 内容没变 → add 之后暂存区与 HEAD 没有差异 → 过去这里返回 false，导致 Tag/Push 全都不执行
            var output = new List<string>();
            var result = new GitService()
                .CommitAsync(dir, file, "no-op", output.Add)
                .GetAwaiter().GetResult();

            Assert.AreEqual(GitCommitResult.NothingToCommit, result,
                "“没有可提交内容”应明确返回 NothingToCommit（既不失败，也不谎报 Committed）。");
            StringAssert.Contains(string.Join('\n', output), "No staged changes");
        }
        finally { Cleanup(dir); }
    }

    [TestMethod]
    public void CommitAsync_ChangedFile_StillCommits()
    {
        var dir = NewTempDir();
        if (!Git(dir, "init -q")) { Cleanup(dir); Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        try
        {
            var file = Path.Combine(dir, "version.h");
            File.WriteAllText(file, "#define VERSION \"1.0.0\"");
            Assert.IsTrue(Git(dir, "add version.h"));
            Assert.IsTrue(Git(dir, "-c user.email=t@t.local -c user.name=t commit -q -m init"));

            File.WriteAllText(file, "#define VERSION \"1.0.1\"");

            Assert.AreEqual(GitCommitResult.Committed,
                new GitService().CommitAsync(dir, file, "bump to 1.0.1", _ => { }).GetAwaiter().GetResult());

            var log = new List<string>();
            Assert.IsTrue(GitService.RunGitAsync(dir, "log -1 --format=%s", log.Add, CancellationToken.None)
                .GetAwaiter().GetResult());
            Assert.AreEqual("bump to 1.0.1", string.Join(string.Empty, log).Trim());
        }
        finally { Cleanup(dir); }
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-audit2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
    }

    private sealed class FakeNodeType : RepoForge.Pipeline.INodeType
    {
        public string NodeTypeId => "Fake";
        public string DisplayName => "Fake";
        public string Category => "Test";
        public string Color => "#000000";
        public PipelineNodeKind Kind => PipelineNodeKind.Script;
        public NodeConfig CreateDefaultConfig() => new MSBuildNodeConfig { NodeTypeId = "Fake" };
        public IReadOnlyList<ParameterGroup> ParameterGroups => [];
        public ValidationResult Validate(NodeConfig config) => ValidationResult.Ok();
        public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
            => throw new NotSupportedException();
    }

    private sealed class FakePlugin(string id) : IPlugin
    {
        public string Id => id;
        public string DisplayName => id;
        public void Activate(IPluginRegistry registry) => registry.RegisterNodeType(new FakeNodeType());
    }

    private sealed class SharingPlugin(string id, RepoForge.Pipeline.INodeType type) : IPlugin
    {
        public string Id => id;
        public string DisplayName => id;
        public void Activate(IPluginRegistry registry) => registry.RegisterNodeType(type);
    }

    private sealed class ThrowingPlugin(string id, RepoForge.Pipeline.INodeType type) : IPlugin
    {
        public string Id => id;
        public string DisplayName => id;
        public void Activate(IPluginRegistry registry)
        {
            registry.RegisterNodeType(type);
            throw new InvalidOperationException("boom");
        }
    }
}
