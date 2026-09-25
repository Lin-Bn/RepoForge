using System.IO;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Git;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// Git 系列节点类型（Git / GitCommit / GitTag / GitPush）的契约与两条建节点路径。
/// 覆盖 D1（<see cref="INodeType.AliasKinds"/>）、D4-1（GitPush.TagName）、
/// D4-2（Prune 接线）、D4-3（超时）与 D7（状态回调，最容易回归的一点）。
/// </summary>
[TestClass]
public class GitNodeTypeTests
{
    private static NodeCreationContext EmptyContext() => new() { OnOutput = _ => { } };

    private static List<INodeType> AllTypes() =>
        [new GitNodeType(), new GitCommitNodeType(), new GitTagNodeType(), new GitPushNodeType()];

    // ── 契约通用检查（4 个类型一起过） ──────────────────────────────────────

    [TestMethod]
    public void AllTypes_HaveConsistentMetadata()
    {
        foreach (var type in AllTypes())
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(type.NodeTypeId), "NodeTypeId 不能为空。");
            Assert.IsFalse(string.IsNullOrWhiteSpace(type.DisplayName), $"{type.NodeTypeId} 缺少 DisplayName。");
            Assert.AreEqual("Git", type.Category, $"{type.NodeTypeId} 应归入 Git 分类。");
            Assert.IsTrue(type.Color.StartsWith('#'), $"{type.NodeTypeId} 的 Color 应是 #RRGGBB。");
            Assert.IsTrue(type.ParameterGroups.Count > 0, $"{type.NodeTypeId} 应声明参数。");
        }
    }

    [TestMethod]
    public void AllTypes_ParameterKeysMapToRealConfigProperties()
    {
        // 面板通过「Key == 配置属性名」反射读写，此测试防止拼写错误导致面板静默失效
        foreach (var type in AllTypes())
        {
            var config = type.CreateDefaultConfig();
            var propertyNames = config.GetType().GetProperties().Select(p => p.Name).ToHashSet();
            var keys = type.ParameterGroups.SelectMany(g => g.Parameters).Select(p => p.Key).ToList();

            foreach (var key in keys)
                Assert.IsTrue(propertyNames.Contains(key),
                    $"{type.NodeTypeId} 的参数 Key '{key}' 在 {config.GetType().Name} 上不存在 —— 面板会静默失效。");

            CollectionAssert.AllItemsAreUnique(keys);
        }
    }

    [TestMethod]
    public void AllTypes_DoNotExposeCollectionValuedProperties()
    {
        // 面板只能编辑 string/int/double/bool；暴露集合会导致写回异常
        foreach (var type in AllTypes())
        {
            var config = type.CreateDefaultConfig();
            var unsupported = config.GetType().GetProperties()
                .Where(p => p.PropertyType != typeof(string) && p.PropertyType != typeof(int)
                            && p.PropertyType != typeof(double) && p.PropertyType != typeof(bool))
                .Select(p => p.Name).ToHashSet();

            var exposed = type.ParameterGroups.SelectMany(g => g.Parameters)
                .Where(p => unsupported.Contains(p.Key)).Select(p => p.Key).ToList();

            Assert.AreEqual(0, exposed.Count,
                $"{type.NodeTypeId} 暴露了无法由面板编辑的参数：{string.Join(", ", exposed)}");
        }
    }

    [TestMethod]
    public void AllTypes_WrongConfigType_FailsValidationAndThrows()
    {
        foreach (var type in AllTypes())
        {
            Assert.IsFalse(type.Validate(new MSBuildNodeConfig()).IsValid,
                $"{type.NodeTypeId} 应拒绝错误的配置类型。");
            Assert.ThrowsException<ArgumentException>(
                () => type.CreateNode(new MSBuildNodeConfig(), EmptyContext()));
        }
    }

    // ── D1：Git 一个类型覆盖三个 Kind ───────────────────────────────────────

    [TestMethod]
    public void Git_KindCoversPullAndFetchAliases()
    {
        var type = new GitNodeType();

        Assert.AreEqual(PipelineNodeKind.Git, type.Kind);
        CollectionAssert.AreEquivalent(
            new[] { PipelineNodeKind.GitPull, PipelineNodeKind.GitFetch },
            type.AliasKinds.ToArray());
    }

    [TestMethod]
    public void Catalog_ResolvesAliasKinds()
    {
        var catalog = new NodeTypeCatalog([new GitNodeType()]);

        Assert.AreSame(catalog.Get("Git"), catalog.GetByKind(PipelineNodeKind.Git));
        Assert.AreSame(catalog.Get("Git"), catalog.GetByKind(PipelineNodeKind.GitPull));
        Assert.AreSame(catalog.Get("Git"), catalog.GetByKind(PipelineNodeKind.GitFetch));
    }

    // ── Git：配置 / 校验 / 标题 ─────────────────────────────────────────────

    [TestMethod]
    public void Git_CreateDefaultConfig_IsUsable()
    {
        var cfg = (GitNodeConfig)new GitNodeType().CreateDefaultConfig();

        Assert.AreEqual("Git", cfg.NodeTypeId);
        Assert.AreEqual("pull", cfg.Operation);
        Assert.IsTrue(cfg.Prune);
        Assert.IsFalse(cfg.FetchTags);
        Assert.IsTrue(cfg.TimeoutSeconds > 0, "默认应有超时保护。");
    }

    [TestMethod]
    public void Git_Validate_RequiresRepoRootAndKnownOperation()
    {
        var type = new GitNodeType();
        var cfg = (GitNodeConfig)type.CreateDefaultConfig();

        Assert.IsFalse(type.Validate(cfg).IsValid, "RepoRoot 为空应校验失败。");

        cfg.RepoRoot = @"C:\repo";
        Assert.IsTrue(type.Validate(cfg).IsValid);

        cfg.Operation = "clone";   // 非法操作
        Assert.IsFalse(type.Validate(cfg).IsValid);
    }

    [TestMethod]
    public void Git_GetNodeTitle_FollowsRepoFolderName()
    {
        var type = new GitNodeType();
        var cfg = (GitNodeConfig)type.CreateDefaultConfig();

        Assert.IsNull(type.GetNodeTitle(cfg), "未选仓库时不应推导标题。");

        cfg.RepoRoot = @"C:\repo\MyRepo\";
        Assert.AreEqual("MyRepo", type.GetNodeTitle(cfg));
    }

    [TestMethod]
    public void Git_MigrateLegacy_GuessesOperationFromKindAndKeepsPrune()
    {
        var type = new GitNodeType();

        var fromGit = (GitNodeConfig)type.MigrateLegacy(new PipelineNodeModel
        {
            Kind = PipelineNodeKind.Git, RepoRoot = @"C:\repo", Prune = false
        })!;
        Assert.AreEqual("pull", fromGit.Operation);
        Assert.AreEqual(@"C:\repo", fromGit.RepoRoot);
        Assert.IsFalse(fromGit.Prune, "旧扁平字段 Prune 应被迁移。");

        var fromPull = (GitNodeConfig)type.MigrateLegacy(new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitPull, RepoRoot = @"C:\repo"
        })!;
        Assert.AreEqual("pull", fromPull.Operation);

        var fromFetch = (GitNodeConfig)type.MigrateLegacy(new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitFetch, RepoRoot = @"C:\repo"
        })!;
        Assert.AreEqual("fetch", fromFetch.Operation, "原 Kind 为 GitFetch 时应迁移为 fetch。");
    }

    // ── Git：两条建节点路径 ─────────────────────────────────────────────────

    [TestMethod]
    public void Git_CreateNode_EditorPath_SynthesizesOneProjectFromRepoRoot()
    {
        var cfg = new GitNodeConfig { NodeTypeId = "Git", RepoRoot = @"C:\repo\MyRepo", Operation = "pull" };

        var node = new GitNodeType().CreateNode(cfg, EmptyContext());

        Assert.IsTrue(node is GitNode);
        Assert.AreEqual("MyRepo", node.Name, "编辑器路径应用仓库目录名合成项目。");
        Assert.AreEqual("GitPull", ((IOperationTypeProvider)node).OperationType);
        CollectionAssert.AreEqual(new[] { "git pull" }, ((IStepNamesProvider)node).StepNames.ToArray());
    }

    [TestMethod]
    public void Git_CreateNode_ContextPath_UsesProjectsInRepository()
    {
        // 程序化路径：FindGitRoot 向上查到 .git，把该项目归入该仓库，而不是合成占位项目
        var root = Path.Combine(Path.GetTempPath(), "repoforge-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, ".git"));

        try
        {
            var project = new ProjectItem { Name = "App", FilePath = Path.Combine(root, "App.csproj") };
            var context = new NodeCreationContext { OnOutput = _ => { }, Projects = [project] };

            var cfg = new GitNodeConfig { NodeTypeId = "Git", RepoRoot = root, Operation = "fetch" };
            var node = new GitNodeType().CreateNode(cfg, context);

            Assert.AreEqual("App", node.Name, "应解析出该仓库下的运行时项目。");
            Assert.AreEqual("GitFetch", ((IOperationTypeProvider)node).OperationType);
            CollectionAssert.AreEqual(new[] { "git fetch" }, ((IStepNamesProvider)node).StepNames.ToArray());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    // ── D4-2：命令行拼装 ────────────────────────────────────────────────────

    private static GitNode BuildGitNode(string operation = "pull", bool prune = true,
        bool fetchTags = false, string? branch = null, string? remote = null)
        => new(new GitNodeParams
        {
            RepoRoot = @"C:\repo",
            Operation = operation,
            Prune = prune,
            FetchTags = fetchTags,
            Branch = branch,
            Remote = remote ?? "origin",
            Projects = [new ProjectItem { Name = "App", FilePath = @"C:\repo" }]
        });

    [DataTestMethod]
    [DataRow("pull", true, false, null, null, "pull")]
    [DataRow("pull", false, true, null, null, "pull")]                              // prune / tags 对 pull 无效
    [DataRow("fetch", true, false, null, null, "fetch --prune")]
    [DataRow("fetch", false, false, null, null, "fetch")]                           // prune 关闭时不再硬编码 --prune
    [DataRow("fetch", true, true, null, null, "fetch --prune --tags")]
    [DataRow("pull", true, false, "main", null, "pull origin main")]               // 裸分支名必须补上远端
    [DataRow("pull", true, false, "main", "upstream", "pull upstream main")]       // 非 origin 的远端
    [DataRow("fetch", false, false, "  dev  ", null, "fetch origin dev")]           // 分支名去空白
    [DataRow("pull", true, false, "origin/main", null, "pull origin main")]        // 远端跟踪名自带远端
    [DataRow("pull", true, false, "feature/x", null, "pull origin feature/x")]     // 带斜杠的**本地**分支不是远端
    [DataRow("pull", true, false, "release/1.0", null, "pull origin release/1.0")]
    [DataRow("pull", true, false, "upstream/main", "upstream", "pull upstream main")]
    [DataRow("fetch", false, false, "upstream/feature/x", null, "fetch origin upstream/feature/x")]   // 查不到仓库时保守当作本地分支名
    public void GitNode_BuildsExpectedArguments(string operation, bool prune, bool fetchTags,
        string? branch, string? remote, string expected)
    {
        Assert.AreEqual(expected, BuildGitNode(operation, prune, fetchTags, branch, remote).BuildArguments());
    }

    [TestMethod]
    public void GitNode_WithBranch_AlwaysEmitsRepositoryAndRefspec()
    {
        // 回归：`git pull main` 会把 main 当成**仓库名**，报 "does not appear to be a git repository"
        foreach (var operation in new[] { "pull", "fetch" })
        {
            var args = BuildGitNode(operation, branch: "main").BuildArguments();

            Assert.IsFalse(args.EndsWith(" main", StringComparison.Ordinal) && !args.Contains("origin "),
                $"'{args}' 缺少远端名。");
            StringAssert.Contains(args, "origin main");
        }
    }

    // ── D7：状态回调（旧 GitPullNode 是直接改 ProjectItem，迁移后靠回调） ───

    [TestMethod]
    public void GitNode_ReportsRunningThenFailed_WhenGitIsUnavailable()
    {
        var project = new ProjectItem { Name = "App", FilePath = @"C:\repo\App.csproj" };
        var reported = new List<OperationStatus>();

        // 不存在的目录 → RunGitAsync 直接失败，但状态回调必须照常上报
        var node = new GitNode(new GitNodeParams
        {
            RepoRoot = Path.Combine(Path.GetTempPath(), "repoforge-no-such-repo-" + Guid.NewGuid().ToString("N")),
            Operation = "pull",
            TimeoutSeconds = 5,
            Projects = [project],
            OnProjectStatus = (_, st) => reported.Add(st)
        });

        var result = node.ExecuteAsync(
            new PipelineContext(_ => { }, CancellationToken.None), null).GetAwaiter().GetResult();

        Assert.IsFalse(result.Success);
        CollectionAssert.AreEqual(
            new[] { OperationStatus.Running, OperationStatus.Failed }, reported,
            "必须上报 Running → Failed（主界面靠它统计成功/失败）。");
        Assert.AreEqual(GitStatus.Failed, project.GitStatus);
    }

    [TestMethod]
    public void GitNode_WhenAlreadyCancelled_ReportsCancelledWithoutRunningGit()
    {
        var project = new ProjectItem { Name = "App", FilePath = @"C:\repo\App.csproj" };
        var reported = new List<OperationStatus>();

        var node = new GitNode(new GitNodeParams
        {
            RepoRoot = @"C:\repo",
            Projects = [project],
            OnProjectStatus = (_, st) => reported.Add(st)
        });

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = node.ExecuteAsync(new PipelineContext(_ => { }, cts.Token), null)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result.Success);
        CollectionAssert.AreEqual(new[] { OperationStatus.Cancelled }, reported);
        Assert.AreEqual(GitStatus.Idle, project.GitStatus, "取消后应恢复为 Idle（而非 Failed）。");
    }

    [TestMethod]
    public void ApplyGitStatus_MapsOperationStatusToGitStatus()
    {
        // MainViewModel 用这个映射把回调翻译回 ui 状态，统计与配色都依赖它
        var project = new ProjectItem { Name = "App" };

        MainViewModel.ApplyGitStatus(project, OperationStatus.Running);
        Assert.AreEqual(GitStatus.Pulling, project.GitStatus);

        MainViewModel.ApplyGitStatus(project, OperationStatus.Succeeded);
        Assert.AreEqual(GitStatus.Success, project.GitStatus);

        MainViewModel.ApplyGitStatus(project, OperationStatus.Failed);
        Assert.AreEqual(GitStatus.Failed, project.GitStatus);

        MainViewModel.ApplyGitStatus(project, OperationStatus.Cancelled);
        Assert.AreEqual(GitStatus.Idle, project.GitStatus);
    }

    // ── GitCommit ───────────────────────────────────────────────────────────

    [TestMethod]
    public void GitCommit_Validate_RequiresRepoRoot()
    {
        var type = new GitCommitNodeType();
        var cfg = (GitCommitNodeConfig)type.CreateDefaultConfig();

        Assert.IsFalse(type.Validate(cfg).IsValid);
        cfg.RepoRoot = @"C:\repo";
        Assert.IsTrue(type.Validate(cfg).IsValid);
    }

    [TestMethod]
    public void GitCommit_MigrateLegacy_MapsVersionFilePathAndMessage()
    {
        var cfg = (GitCommitNodeConfig)new GitCommitNodeType().MigrateLegacy(new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitCommit,
            RepoRoot = @"C:\repo",
            VersionFilePath = @"C:\repo\version.h",
            Message = "Release"
        })!;

        Assert.AreEqual(@"C:\repo", cfg.RepoRoot);
        Assert.AreEqual(@"C:\repo\version.h", cfg.FilePath);
        Assert.AreEqual("Release", cfg.Message);
    }

    [TestMethod]
    public void GitCommit_CreateNode_BlankFilePath_FallsBackToRepoRoot()
    {
        // 旧编辑器路径的行为：VersionFilePath 为空时提交整个仓库
        var type = new GitCommitNodeType();
        var cfg = (GitCommitNodeConfig)type.CreateDefaultConfig();
        cfg.RepoRoot = @"C:\repo";
        cfg.FilePath = "   ";

        var node = type.CreateNode(cfg, EmptyContext());

        Assert.AreEqual("repo", node.Name);
        Assert.AreEqual("GitCommit", ((IOperationTypeProvider)node).OperationType);
    }

    // ── GitTag ──────────────────────────────────────────────────────────────

    [TestMethod]
    public void GitTag_Validate_RequiresRepoRootAndTagName()
    {
        var type = new GitTagNodeType();
        var cfg = (GitTagNodeConfig)type.CreateDefaultConfig();

        Assert.IsFalse(type.Validate(cfg).IsValid, "两者都为空应失败。");

        cfg.RepoRoot = @"C:\repo";
        Assert.IsFalse(type.Validate(cfg).IsValid, "缺 TagName 应失败。");

        cfg.TagName = "v1.0.0";
        Assert.IsTrue(type.Validate(cfg).IsValid);
    }

    [TestMethod]
    public void GitTag_MigrateLegacy_UsesVersionTagName()
    {
        var cfg = (GitTagNodeConfig)new GitTagNodeType().MigrateLegacy(new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitTag,
            RepoRoot = @"C:\repo",
            VersionTagName = "v2.1.0",
            Message = "Release 2.1"
        })!;

        Assert.AreEqual("v2.1.0", cfg.TagName);
        Assert.AreEqual("Release 2.1", cfg.Message);
    }

    [TestMethod]
    public void GitTag_CreateNode_KeepsTagName()
    {
        var type = new GitTagNodeType();
        var cfg = (GitTagNodeConfig)type.CreateDefaultConfig();
        cfg.RepoRoot = @"C:\repo";
        cfg.TagName = "v1.0.0";

        var node = type.CreateNode(cfg, EmptyContext());

        Assert.AreEqual("GitTag", ((IOperationTypeProvider)node).OperationType);
    }

    // ── GitPush（D4-1：TagName 过去根本没进配置） ───────────────────────────

    [TestMethod]
    public void GitPush_MigrateLegacy_KeepsTagNameAndPushTags()
    {
        var cfg = (GitPushNodeConfig)new GitPushNodeType().MigrateLegacy(new PipelineNodeModel
        {
            Kind = PipelineNodeKind.GitPush,
            RepoRoot = @"C:\repo",
            VersionTagName = "v1.2.3"
        })!;

        Assert.AreEqual(@"C:\repo", cfg.RepoRoot);
        Assert.AreEqual("v1.2.3", cfg.TagName, "旧 VersionTagName 应迁移为 TagName（此前会丢失）。");
        Assert.IsTrue(cfg.PushTags);
    }

    [TestMethod]
    public void GitPush_TagNameIsExposedOnThePanel()
    {
        // D4-1 回归：GitPushNodeConfig 之前没有 TagName，push-tag 分支永远不执行
        var keys = new GitPushNodeType().ParameterGroups
            .SelectMany(g => g.Parameters).Select(p => p.Key).ToList();

        CollectionAssert.Contains(keys, nameof(GitPushNodeConfig.TagName));
        CollectionAssert.Contains(keys, nameof(GitPushNodeConfig.PushTags));
    }

    [TestMethod]
    public void GitPush_Validate_RequiresRepoRoot()
    {
        var type = new GitPushNodeType();
        var cfg = (GitPushNodeConfig)type.CreateDefaultConfig();

        Assert.IsFalse(type.Validate(cfg).IsValid);
        cfg.RepoRoot = @"C:\repo";
        Assert.IsTrue(type.Validate(cfg).IsValid);
    }
}
