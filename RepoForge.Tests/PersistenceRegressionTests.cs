using System.IO;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// 独立审计发现的两类「静默丢数据 / 记性差」回归：
/// <list type="bullet">
///   <item>同一仓库多个工程时，只有第一个工程的模板编辑被保存（其余被跳过）；</item>
///   <item>只切换勾选或单工程配置时，projects.json 不落盘，重启后回退。</item>
/// </list>
/// </summary>
[TestClass]
public class PersistenceRegressionTests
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

    private const string CsprojWithConfigurations = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <Configurations>Debug;Release</Configurations>
            <Platforms>AnyCPU</Platforms>
          </PropertyGroup>
        </Project>
        """;

    // ── 同一仓库多个工程：模板编辑不能被跳过 ────────────────────────────────

    [TestMethod]
    public void SharedRepository_TemplateEditOnSecondProject_IsPersisted()
    {
        var repo = NewTempDir();
        var app = Path.Combine(repo, "App.csproj");
        var lib = Path.Combine(repo, "Lib.csproj");
        File.WriteAllText(app, CsprojWithConfigurations);
        File.WriteAllText(lib, CsprojWithConfigurations);

        var ci = Path.Combine(repo, "CI");
        Directory.CreateDirectory(ci);
        var template = Path.Combine(ci, "version.h.j2");
        File.WriteAllText(template, "{{ version }}");

        var vm = new ProjectManagerViewModel(
        [
            new ProjectItem { Name = "App", FilePath = app },
            new ProjectItem { Name = "Lib", FilePath = lib }
        ]);

        Assert.AreEqual(2, vm.Projects.Count);
        Assert.AreEqual(vm.Projects[0].ProfileRoot, vm.Projects[1].ProfileRoot,
            "两个工程的工程文件在同一目录，应共享同一个模板配置根。");

        // 用户编辑的是**第二个**工程（旧实现会因为它不是该仓库的首个工程而整体跳过）
        vm.Projects[1].TemplateContent = "{{ '9.9.9' }}";
        vm.SaveProfiles();

        Assert.AreEqual("{{ '9.9.9' }}", File.ReadAllText(template),
            "同仓库非首个工程里的模板编辑必须被写盘（否则用户编辑会静默丢失）。");
    }

    [TestMethod]
    public void SaveProfiles_WithoutAnyEdit_DoesNotCreateProfileFile()
    {
        var repo = NewTempDir();
        var project = Path.Combine(repo, "App.csproj");
        File.WriteAllText(project, CsprojWithConfigurations);

        var vm = new ProjectManagerViewModel([new ProjectItem { Name = "App", FilePath = project }]);
        vm.SaveProfiles();   // 什么都没改

        Assert.IsFalse(File.Exists(Path.Combine(repo, ".repoforge-template.json")),
            "没改过配置时不应往仓库里写 .repoforge-template.json（会把 git 工作区弄脏）。");
    }

    // ── 新增脚本不再默认指向工程目录 ────────────────────────────────────────

    [TestMethod]
    public void AddScript_DefaultsToEmptyPath()
    {
        var repo = NewTempDir();
        var project = Path.Combine(repo, "App.csproj");
        File.WriteAllText(project, CsprojWithConfigurations);

        var item = new ProjectManagerItemViewModel(new ProjectItem { Name = "App", FilePath = project });
        item.AddScriptCommand.Execute(null);

        Assert.AreEqual(1, item.Scripts.Count);
        Assert.AreEqual(string.Empty, item.Scripts[0].ScriptPath,
            "默认把工程目录当脚本路径会必然启动失败；应留空让用户选择。");
    }

    // ── 勾选 / 单工程配置需要落盘 ───────────────────────────────────────────

    [TestMethod]
    public void MainViewModel_SelectionAndConfiguration_PersistAcrossRestart()
    {
        var root = NewTempDir();
        var legacy = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacy);

        var projectFile = Path.Combine(root, "App.csproj");
        File.WriteAllText(projectFile, CsprojWithConfigurations);

        var workspace = new WorkspaceService(root, legacy).ResolveStartupWorkspace();
        new ProjectConfigService(workspace.Directory).Save(new ProjectConfig
        {
            Projects =
            [
                new ProjectEntry
                {
                    Name = "App",
                    FilePath = projectFile,
                    IsSelected = true,
                    SelectedConfiguration = "Debug|Any CPU"
                }
            ]
        });

        using (var first = new MainViewModel(new WorkspaceService(root, legacy)))
        {
            first.Projects[0].IsSelected = false;
            first.Projects[0].SelectedConfiguration = "Release|Any CPU";
        }

        using var second = new MainViewModel(new WorkspaceService(root, legacy));

        Assert.IsFalse(second.Projects[0].IsSelected,
            "取消勾选必须落盘，否则重启后又被重新勾上。");
        Assert.AreEqual("Release|Any CPU", second.Projects[0].SelectedConfiguration,
            "单工程配置选择必须落盘，否则重启后回退。");
    }

    [TestMethod]
    public void WaitForIdle_WhenNothingIsRunning_ReturnsTrueImmediately()
    {
        var root = NewTempDir();
        using var vm = new MainViewModel(new WorkspaceService(root, Path.Combine(root, "legacy")));

        var started = Environment.TickCount64;
        Assert.IsTrue(vm.WaitForIdle(TimeSpan.FromSeconds(3)), "没有任务在跑时应立即返回 true。");
        Assert.IsTrue(Environment.TickCount64 - started < 1000,
            "空闲时 WaitForIdle 不应真的等待 3 秒。");
    }

    [TestMethod]
    public void ProjectManager_NewProjectsAndRepos_GetUniqueNames()
    {
        var root = NewTempDir();
        var dirA = Path.Combine(root, "a");
        var dirB = Path.Combine(root, "b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);
        var projA = Path.Combine(dirA, "Demo.csproj");
        var projB = Path.Combine(dirB, "Demo.csproj");
        File.WriteAllText(projA, CsprojWithConfigurations);
        File.WriteAllText(projB, CsprojWithConfigurations);

        var vm = new ProjectManagerViewModel([]);
        vm.AddProjectFiles([projA, projB]);

        Assert.AreEqual("Demo", vm.Projects[0].Name);
        Assert.AreEqual("Demo (2)", vm.Projects[1].Name,
            "不同目录的同名工程应自动加后缀，避免依赖/字典按名字串台。");

        var repoA = Path.Combine(root, "x", "SharedRepo");
        var repoB = Path.Combine(root, "y", "SharedRepo");
        Directory.CreateDirectory(repoA);
        Directory.CreateDirectory(repoB);
        vm.AddGitRepository(repoA);
        vm.AddGitRepository(repoB);

        Assert.AreEqual("SharedRepo", vm.Projects[2].Name);
        Assert.AreEqual("SharedRepo (2)", vm.Projects[3].Name,
            "不同目录的同名 git 仓库也应自动加后缀。");
    }
}
