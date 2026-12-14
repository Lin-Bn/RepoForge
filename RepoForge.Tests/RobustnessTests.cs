using System.Diagnostics;
using System.IO;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 「兑现承诺」批次的回归用例：构建后脚本、Git 非交互、参数数值范围、持久化容错。
/// </summary>
[TestClass]
public class RobustnessTests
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
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
        _tempDirs.Clear();
    }

    // ── A1：构建后脚本 ──────────────────────────────────────────────────────

    private static ProjectItem ProjectWithScripts(string filePath, bool runAfterBuild = true)
    {
        var project = new ProjectItem { Name = "P", FilePath = filePath, DoBuild = true };
        project.Scripts.Add(new ScriptEntry
        {
            Name = "after",
            ScriptPath = @"C:\repo\tools\after.bat",
            RunAfterBuild = runAfterBuild
        });
        return project;
    }

    [TestMethod]
    public void ScriptProjectsFor_IncludesBuiltProjectsWithPostBuildScripts()
    {
        var dir = NewTempDir();
        var projectFile = Path.Combine(dir, "App.csproj");
        File.WriteAllText(projectFile, "<Project />");
        var built = ProjectWithScripts(projectFile);

        var selected = BuildPlanner.ScriptProjectsFor([built]);

        Assert.AreEqual(1, selected.Count,
            "既构建又配了 RunAfterBuild 脚本的项目必须执行脚本 —— 它此前只出现在确认框里。");
    }

    [TestMethod]
    public void ScriptProjectsFor_ExcludesGitOnlyProjectsAndDisabledScripts()
    {
        var dir = NewTempDir();
        var projectFile = Path.Combine(dir, "App.csproj");
        File.WriteAllText(projectFile, "<Project />");

        var gitOnly = new ProjectItem { FilePath = dir };        // 目录 → GitOnly
        var disabled = ProjectWithScripts(projectFile, runAfterBuild: false);
        var noPath = new ProjectItem { FilePath = projectFile };
        noPath.Scripts.Add(new ScriptEntry { Name = "blank", ScriptPath = "   ", RunAfterBuild = true });

        var selected = BuildPlanner.ScriptProjectsFor([gitOnly, disabled, noPath]);

        Assert.AreEqual(0, selected.Count);
    }

    [TestMethod]
    public void ApplyBuildStatus_MapsScriptStatusOntoProjectBadge()
    {
        var project = new ProjectItem { Name = "P", FilePath = @"C:\repo\App.csproj" };

        BuildPlanner.ApplyBuildStatus(project, OperationStatus.Succeeded);
        Assert.AreEqual(BuildStatus.Success, project.BuildStatus);

        BuildPlanner.ApplyBuildStatus(project, OperationStatus.Failed);
        Assert.AreEqual(BuildStatus.Failed, project.BuildStatus);

        BuildPlanner.ApplyBuildStatus(project, OperationStatus.Running);
        Assert.AreEqual(BuildStatus.Building, project.BuildStatus);
    }

    // ── A3：Git 非交互 ──────────────────────────────────────────────────────

    [TestMethod]
    public void ApplyNonInteractiveEnvironment_DisablesEveryPromptPath()
    {
        var psi = new ProcessStartInfo("git") { UseShellExecute = false };

        GitService.ApplyNonInteractiveEnvironment(psi);

        Assert.AreEqual("0", psi.Environment["GIT_TERMINAL_PROMPT"], "终端凭据提示必须关闭。");
        Assert.AreEqual("never", psi.Environment["GCM_INTERACTIVE"], "凭据管理器弹窗必须关闭。");
        Assert.AreEqual("cat", psi.Environment["GIT_PAGER"], "分页器会让进程停在等待输入。");
        Assert.AreEqual("0", psi.Environment["GIT_OPTIONAL_LOCKS"]);
    }

    // ── A4：参数数值范围 ────────────────────────────────────────────────────

    private static ParameterItemViewModel TimeoutParameter()
    {
        var type = new MSBuildNodeType(new BuildService());
        var def = type.ParameterGroups
            .SelectMany(g => g.Parameters)
            .Single(p => p.Key == nameof(MSBuildNodeConfig.TimeoutSeconds));
        var config = (MSBuildNodeConfig)type.CreateDefaultConfig();
        return new ParameterItemViewModel(def, config);
    }

    [TestMethod]
    public void ParameterPanel_TimeoutBelowMinimum_IsClampedUp()
    {
        var item = TimeoutParameter();

        item.Value = "-5";

        Assert.AreEqual("0", item.Value, "TimeoutSeconds 的下限是 0（0 = 不超时），越界值必须被夹紧。");
    }

    [TestMethod]
    public void ParameterPanel_TimeoutAboveMaximum_IsClampedDown()
    {
        var item = TimeoutParameter();

        item.Value = "99999";

        Assert.AreEqual("3600", item.Value, "TimeoutSeconds 的上限是 3600。");
    }

    [TestMethod]
    public void ParameterPanel_NonNumericInput_FallsBackToDefaultAndStaysInRange()
    {
        var item = TimeoutParameter();

        item.Value = "not-a-number";

        Assert.AreEqual("0", item.Value, "无法解析时应回退到 DefaultValue（0 = 不超时），且它本身在范围内。");
    }

    // ── A5：持久化容错 ──────────────────────────────────────────────────────

    [TestMethod]
    public void ProjectConfigService_CorruptFile_IsBackedUpAndReturnsEmptyConfig()
    {
        var dir = NewTempDir();
        var service = new ProjectConfigService(dir);
        File.WriteAllText(service.ConfigPath, "{ this is not json");

        var config = service.Load();

        Assert.AreEqual(0, config.Projects.Count, "损坏的配置不能阻止启动。");
        Assert.IsNotNull(service.LastError);
        Assert.AreEqual(1, Directory.GetFiles(dir, "projects.json.corrupt-*").Length,
            "损坏的文件应改名留存，而不是被删掉或覆盖。");
    }

    [TestMethod]
    public void ProjectConfigService_RoundTripsAndLeavesNoTempFile()
    {
        var dir = NewTempDir();
        var service = new ProjectConfigService(dir);

        Assert.IsTrue(service.Save(new ProjectConfig
        {
            Projects = [new ProjectEntry { Name = "App", FilePath = @"C:\repo\App.csproj" }]
        }));

        var loaded = service.Load();
        Assert.AreEqual(1, loaded.Projects.Count);
        Assert.AreEqual("App", loaded.Projects[0].Name);
        Assert.AreEqual(0, Directory.GetFiles(dir, "*.tmp").Length, "原子写不应留下临时文件。");
    }

    [TestMethod]
    public void ProjectConfigService_CorruptSettings_FallBackToDefaults()
    {
        var dir = NewTempDir();
        var service = new ProjectConfigService(dir);
        File.WriteAllText(service.SettingsPath, "garbage");

        var settings = service.LoadSettings();

        Assert.AreEqual("Debug", settings.GlobalConfiguration);
    }

    // ── 版本模板编辑：不再凭空创建空模板 ────────────────────────────────────

    private static ProjectManagerItemViewModel NewManagerItem(string repo)
    {
        var projectFile = Path.Combine(repo, "App.csproj");
        File.WriteAllText(projectFile, "<Project />");
        return new ProjectManagerItemViewModel(new ProjectItem { Name = "App", FilePath = projectFile });
    }

    [TestMethod]
    public void ProjectManager_MissingTemplate_IsNotCreatedAsEmptyFile()
    {
        var repo = NewTempDir();
        var item = NewManagerItem(repo);

        Assert.IsFalse(item.SaveTemplateContent(), "没有改动时不应写盘。");
        Assert.IsFalse(File.Exists(Path.Combine(repo, "CI", "version.h.j2")),
            "打开项目管理器点确定不应凭空创建一个空模板 —— 那会让版本节点把空文件当模板渲染。");
    }

    [TestMethod]
    public void ProjectManager_EditedTemplate_IsWrittenOnceAndThenClean()
    {
        var repo = NewTempDir();
        var ciDir = Path.Combine(repo, "CI");
        Directory.CreateDirectory(ciDir);
        var template = Path.Combine(ciDir, "version.h.j2");
        File.WriteAllText(template, "{{ version }}");

        var item = NewManagerItem(repo);
        Assert.IsFalse(item.SaveTemplateContent(), "未改动时不应写盘。");

        item.TemplateContent = "{{ '9.9.9' }}";

        Assert.IsTrue(item.SaveTemplateContent(), "改动后应写盘。");
        Assert.AreEqual("{{ '9.9.9' }}", File.ReadAllText(template));
        Assert.IsFalse(item.SaveTemplateContent(), "写盘后应清除脏标记，避免重复写。");
    }

    // ── P1-1：提交范围只限目标文件 ──────────────────────────────────────────

    private static bool Git(string repoRoot, string arguments)
        => GitService.RunGitAsync(repoRoot, arguments, _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();

    private static List<string> GitLines(string repoRoot, string arguments)
    {
        var lines = new List<string>();
        GitService.RunGitAsync(repoRoot, arguments, lines.Add, CancellationToken.None)
            .GetAwaiter().GetResult();
        return [.. lines.Select(l => l.Trim()).Where(l => l.Length > 0)];
    }

    [TestMethod]
    public void CommitAsync_DoesNotSweepOtherStagedFilesIntoTheCommit()
    {
        var dir = NewTempDir();
        if (!Git(dir, "init -q")) { Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。"); return; }

        var target = Path.Combine(dir, "version.h");
        var unrelated = Path.Combine(dir, "unrelated.txt");
        File.WriteAllText(target, "1.0.0");
        File.WriteAllText(unrelated, "a");
        Assert.IsTrue(Git(dir, "add version.h unrelated.txt"));
        Assert.IsTrue(Git(dir, "-c user.email=t@t.local -c user.name=t commit -q -m init"));

        // 无关文件先被用户自己 add 进暂存区；目标文件则只是工作区改动
        File.WriteAllText(unrelated, "b");
        Assert.IsTrue(Git(dir, "add unrelated.txt"));
        File.WriteAllText(target, "1.0.1");

        var output = new List<string>();
        var result = new GitService().CommitAsync(dir, target, "bump version", output.Add)
            .GetAwaiter().GetResult();

        Assert.AreEqual(GitCommitResult.Committed, result, string.Join(" | ", output));
        var committed = GitLines(dir, "show --name-only --format= HEAD");
        CollectionAssert.Contains(committed, "version.h");
        CollectionAssert.DoesNotContain(committed, "unrelated.txt",
            "提交只能包含版本文件，不能把用户先前暂存的无关文件卷进去。");
        CollectionAssert.Contains(GitLines(dir, "diff --cached --name-only"), "unrelated.txt",
            "无关文件的暂存状态应保持不变。");
    }
}
