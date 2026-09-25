using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 属性面板下拉框的**选中项保持**回归测试。
/// 覆盖缺陷：选定 Project Path 后，动态刷新 Configuration / Platform 选项时
/// ComboBox 变为空白，必须手动再点一次。
/// </summary>
[TestClass]
public class PanelSelectionTests
{
    private const string StandardCsproj = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <Configurations>Debug;Release;Profile</Configurations>
            <Platforms>AnyCPU;x64</Platforms>
          </PropertyGroup>
        </Project>
        """;

    private const string ProfileOnlyCsproj = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <Configurations>Profile</Configurations>
            <Platforms>AnyCPU</Platforms>
          </PropertyGroup>
        </Project>
        """;

    private static string CreateProjectFile(string content)
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-sel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "Sample.csproj");
        File.WriteAllText(path, content);
        return path;
    }

    private static void Cleanup(string projectPath)
    {
        try { Directory.Delete(Path.GetDirectoryName(projectPath)!, recursive: true); }
        catch { /* 清理失败不影响断言 */ }
    }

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
            $"渲染未在 {timeoutSeconds}s 内完成——疑似死循环。");
        Assert.IsNull(error, error?.ToString());
    }

    /// <summary>本回合在 STA 线程上创建一个挂载了面板的窗口，并把画布交给断言回调。</summary>
    private static void WithPanel(Action<PipelineCanvasViewModel, MSBuildNodeConfig, Window> body)
    {
        var canvas = new PipelineCanvasViewModel();
        canvas.SetNodeTypes(new NodeTypeCatalog(new INodeType[]
        {
            new MSBuildNodeType(new BuildService())
        }));

        var node = canvas.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        var config = (MSBuildNodeConfig)node.Config!;

        var panel = new RepoForge.Views.Pipeline.NodePropertiesPanel { DataContext = canvas };
        var host = new Window
        {
            Content = panel,
            Width = 320,
            Height = 720,
            ShowActivated = false
        };

        host.Show();
        host.UpdateLayout();
        Pump();

        body(canvas, config, host);

        host.Close();
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static ComboBox? FindComboBox(DependencyObject root, string parameterKey)
    {
        if (root is ComboBox combo
            && combo.DataContext is ParameterItemViewModel p
            && p.Key == parameterKey)
            return combo;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindComboBox(VisualTreeHelper.GetChild(root, i), parameterKey);
            if (found != null) return found;
        }
        return null;
    }

    private static void SelectProject(PipelineCanvasViewModel canvas, string projectPath)
    {
        canvas.SelectedParameterGroups
            .SelectMany(g => g.Parameters)
            .Single(p => p.Key == nameof(MSBuildNodeConfig.ProjectPath))
            .Value = projectPath;      // 触发同组参数的动态选项刷新
        Pump();
    }

    // ── 缺陷回归 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void SelectingProject_KeepsConfigurationAndPlatformSelected()
    {
        RunOnSta(() =>
        {
            var path = CreateProjectFile(StandardCsproj);
            try
            {
                WithPanel((canvas, config, host) =>
                {
                    var configuration = FindComboBox(host, nameof(MSBuildNodeConfig.Configuration));
                    var platform = FindComboBox(host, nameof(MSBuildNodeConfig.Platform));
                    Assert.IsNotNull(configuration, "未找到 Configuration 下拉框。");
                    Assert.IsNotNull(platform, "未找到 Platform 下拉框。");
                    Assert.IsNotNull(configuration!.SelectedItem, "初始应有选中项。");

                    SelectProject(canvas, path);
                    host.UpdateLayout();

                    Assert.IsNotNull(configuration.SelectedItem,
                        "选定工程后 Configuration 下拉不应变空。");
                    Assert.AreEqual(config.Configuration,
                        ((SelectOption)configuration.SelectedItem).Value,
                        "下拉选中项应与配置值一致。");

                    Assert.IsNotNull(platform.SelectedItem,
                        "选定工程后 Platform 下拉不应变空。");
                    Assert.AreEqual(config.Platform,
                        ((SelectOption)platform.SelectedItem).Value);
                });
            }
            finally { Cleanup(path); }
        });
    }

    [TestMethod]
    public void SelectingProject_WhenCurrentValueNotInProject_ReselectsFirstOption()
    {
        RunOnSta(() =>
        {
            var path = CreateProjectFile(ProfileOnlyCsproj);
            try
            {
                WithPanel((canvas, config, host) =>
                {
                    config.Configuration = "Debug";   // 该工程不存在 Debug
                    var configuration = FindComboBox(host, nameof(MSBuildNodeConfig.Configuration))!;

                    SelectProject(canvas, path);
                    host.UpdateLayout();
                    Pump();

                    Assert.AreEqual("Profile", config.Configuration,
                        "非法取值应被纠正为动态选项首项。");
                    Assert.IsNotNull(configuration.SelectedItem,
                        "纠正后下拉仍应有选中项。");
                    Assert.AreEqual("Profile", ((SelectOption)configuration.SelectedItem).Value);
                });
            }
            finally { Cleanup(path); }
        });
    }

    [TestMethod]
    public void SelectingProject_WhileTypingPath_DoesNotClearOtherParameters()
    {
        RunOnSta(() =>
        {
            var path = CreateProjectFile(StandardCsproj);
            try
            {
                WithPanel((canvas, config, host) =>
                {
                    var items = canvas.SelectedParameterGroups.SelectMany(g => g.Parameters).ToList();

                    items.Single(p => p.Key == nameof(MSBuildNodeConfig.ProjectPath)).Value = path;
                    items.Single(p => p.Key == nameof(MSBuildNodeConfig.Target)).Value = "Rebuild";
                    Pump();

                    Assert.AreEqual(path, config.ProjectPath, "ProjectPath 不应被写回清空。");
                    Assert.AreEqual("Rebuild", config.Target);
                    Assert.AreEqual("Debug", config.Configuration, "合法取值不应被改写。");
                });
            }
            finally { Cleanup(path); }
        });
    }
}
