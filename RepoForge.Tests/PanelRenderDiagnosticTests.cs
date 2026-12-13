using System.Threading;
using System.Windows;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Git;
using RepoForge.Plugins.Script;
using RepoForge.Plugins.Version;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 在 STA 线程上真实加载并布局 <c>NodePropertiesPanel</c>，
/// 以复现/防止「选中 MSBuild 节点时无限递归」这类 WPF 渲染期问题。
/// </summary>
[TestClass]
public class PanelRenderDiagnosticTests
{
    private static void RunOnSta(Action action, int timeoutSeconds = 20)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(timeoutSeconds)),
            $"渲染未在 {timeoutSeconds}s 内完成——疑似死循环/递归。");
        Assert.IsNull(error, error?.ToString());
    }

    [TestMethod]
    public void Panel_WithMsBuildNodeSelected_RendersWithoutRecursion()
    {
        RunOnSta(() =>
        {
            var canvas = new PipelineCanvasViewModel();
            canvas.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
            {
                new MSBuildNodeType(new BuildService())
            }));

            // 选中已迁移节点 → 参数分组非空 → 数据驱动面板首次渲染
            var node = canvas.AddNode(PipelineNodeKind.MSBuild, 0, 0);
            Assert.IsTrue(canvas.HasDataDrivenParams);
            Assert.IsTrue(canvas.SelectedParameterGroups.Count > 0);

            var cfg = (MSBuildNodeConfig)node.Config!;
            cfg.ProjectPath = @"C:\repo\App.csproj";
            cfg.Configuration = "Debug";
            cfg.TimeoutSeconds = 120;

            var panel = new RepoForge.Views.Pipeline.NodePropertiesPanel { DataContext = canvas };
            var host = new Window
            {
                Content = panel,
                Width = 300,
                Height = 700,
                ShowActivated = false
            };

            host.Show();
            host.UpdateLayout();
            panel.UpdateLayout();
            host.Close();

            // 渲染过程不得改写配置（防止绑定把 null / 默认值写回）
            Assert.AreEqual(@"C:\repo\App.csproj", cfg.ProjectPath, "ProjectPath 被绑定写回破坏。");
            Assert.AreEqual("Debug", cfg.Configuration, "Configuration 被绑定写回破坏。");
            Assert.AreEqual(120, cfg.TimeoutSeconds, "TimeoutSeconds 被绑定写回破坏。");
        });
    }

    [TestMethod]
    public void Panel_WithLegacyNodeSelected_RendersWithoutRecursion()
    {
        RunOnSta(() =>
        {
            var canvas = new PipelineCanvasViewModel();
            canvas.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
            {
                new MSBuildNodeType(new BuildService())
            }));
            canvas.AddNode(PipelineNodeKind.Git, 0, 0);   // 目录里无该类型 → 无 Config → 旧面板路径

            var panel = new RepoForge.Views.Pipeline.NodePropertiesPanel { DataContext = canvas };
            var host = new Window { Content = panel, Width = 300, Height = 700, ShowActivated = false };

            host.Show();
            host.UpdateLayout();
            panel.UpdateLayout();
            host.Close();
        });
    }

    [TestMethod]
    public void Panel_WithScriptNodeSelected_RendersWithoutRecursion()
    {
        RunOnSta(() =>
        {
            var canvas = new PipelineCanvasViewModel();
            canvas.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
            {
                new ScriptNodeType()
            }));

            // Script 已迁移 → 走数据驱动面板
            var node = canvas.AddNode(PipelineNodeKind.Script, 0, 0);
            Assert.IsTrue(canvas.HasDataDrivenParams);

            var cfg = (ScriptNodeConfig)node.Config!;
            cfg.ScriptPath = @"C:\repo\tools\build.ps1";
            cfg.Arguments = "--fast";

            var panel = new RepoForge.Views.Pipeline.NodePropertiesPanel { DataContext = canvas };
            var host = new Window
            {
                Content = panel,
                Width = 300,
                Height = 700,
                ShowActivated = false
            };

            host.Show();
            host.UpdateLayout();
            panel.UpdateLayout();
            host.Close();

            // 渲染过程不得改写配置（防止绑定把 null / 默认值写回）
            Assert.AreEqual(@"C:\repo\tools\build.ps1", cfg.ScriptPath,
                "ScriptPath 被绑定写回破坏。");
            Assert.AreEqual("--fast", cfg.Arguments, "Arguments 被绑定写回破坏。");
        });
    }

    [TestMethod]
    public void Panel_WithGitNodeTypesSelected_RendersAndKeepsConfig()
    {
        RunOnSta(() =>
        {
            var canvas = new PipelineCanvasViewModel();
            canvas.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
            {
                new GitNodeType(),
                new GitCommitNodeType(),
                new GitTagNodeType(),
                new GitPushNodeType()
            }));

            var selected = new List<(PipelineNodeModel Node, NodeConfig Cfg)>();
            foreach (var kind in new[]
                     {
                         PipelineNodeKind.Git, PipelineNodeKind.GitCommit,
                         PipelineNodeKind.GitTag, PipelineNodeKind.GitPush
                     })
            {
                var node = canvas.AddNode(kind, 0, 0);
                Assert.IsTrue(canvas.HasDataDrivenParams, $"{kind} 应走数据驱动面板。");
                selected.Add((node, node.Config!));
            }

            var git = (GitNodeConfig)selected[0].Cfg;
            git.RepoRoot = @"C:\repo\MyRepo";
            git.Operation = "fetch";
            git.TimeoutSeconds = 600;

            var tag = (GitTagNodeConfig)selected[2].Cfg;
            tag.TagName = "v9.9.9";

            // 逐个选中并渲染，确保 4 个类型的面板都能实例化
            var panel = new RepoForge.Views.Pipeline.NodePropertiesPanel { DataContext = canvas };
            var host = new Window { Content = panel, Width = 300, Height = 700, ShowActivated = false };
            host.Show();

            foreach (var (node, _) in selected)
            {
                canvas.SelectedNode = node;
                host.UpdateLayout();
                panel.UpdateLayout();
            }

            host.Close();

            Assert.AreEqual(@"C:\repo\MyRepo", git.RepoRoot, "RepoRoot 被绑定写回破坏。");
            Assert.AreEqual("fetch", git.Operation, "Operation 被绑定写回破坏。");
            Assert.AreEqual(600, git.TimeoutSeconds, "TimeoutSeconds 被绑定写回破坏。");
            Assert.AreEqual("v9.9.9", tag.TagName, "TagName 被绑定写回破坏。");
        });
    }

    [TestMethod]
    public void Panel_WithVersionNodeTypesSelected_RendersAndKeepsConfig()
    {
        RunOnSta(() =>
        {
            var canvas = new PipelineCanvasViewModel();
            canvas.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
            {
                new VersionSaveNodeType(),
                new VersionReadNodeType(),
                new VersionBumpNodeType()
            }));

            var selected = new List<(PipelineNodeModel Node, NodeConfig Cfg)>();
            foreach (var kind in new[]
                     {
                         PipelineNodeKind.VersionSave, PipelineNodeKind.VersionRead,
                         PipelineNodeKind.VersionBump
                     })
            {
                var node = canvas.AddNode(kind, 0, 0);
                Assert.IsTrue(canvas.HasDataDrivenParams, $"{kind} 应走数据驱动面板。");
                selected.Add((node, node.Config!));
            }

            var save = (VersionSaveNodeConfig)selected[0].Cfg;
            save.VersionFilePath = @"C:\repo\version.h";
            save.Patch = 7;

            var read = (VersionReadNodeConfig)selected[1].Cfg;
            read.FilePath = @"C:\repo\version.h";

            var bump = (VersionBumpNodeConfig)selected[2].Cfg;
            bump.Strategy = "minor";

            var panel = new RepoForge.Views.Pipeline.NodePropertiesPanel { DataContext = canvas };
            var host = new Window { Content = panel, Width = 300, Height = 700, ShowActivated = false };
            host.Show();

            foreach (var (node, _) in selected)
            {
                canvas.SelectedNode = node;
                host.UpdateLayout();
                panel.UpdateLayout();
            }

            host.Close();

            Assert.AreEqual(@"C:\repo\version.h", save.VersionFilePath, "VersionFilePath 被绑定写回破坏。");
            Assert.AreEqual(7, save.Patch, "可空版本号字段被绑定写回破坏。");
            Assert.AreEqual(@"C:\repo\version.h", read.FilePath, "FilePath 被绑定写回破坏。");
            Assert.AreEqual("minor", bump.Strategy, "Strategy 被绑定写回破坏。");
        });
    }

    [TestMethod]
    public void PipelineEditorWindow_RendersWithRunSettingsAndSummaryTab()
    {
        // 编辑器窗口的 XAML 只在打开窗口时才会被解析 —— 这里真实加载一次，
        // 防止工具栏新控件 / Summary 标签页里的绑定或资源键把窗口打不开。
        RunOnSta(() =>
        {
            var window = new RepoForge.Views.Pipeline.PipelineWindow();
            window.ShowActivated = false;
            window.Show();
            window.UpdateLayout();
            window.Close();
        });
    }

    [TestMethod]
    public void WorkspaceNameWindow_RendersWithoutXamlErrors()
    {
        RunOnSta(() =>
        {
            var window = new RepoForge.Views.WorkspaceNameWindow("新建工作区", "默认工作区");
            window.ShowActivated = false;
            window.Show();
            window.UpdateLayout();
            window.Close();
        });
    }
}
