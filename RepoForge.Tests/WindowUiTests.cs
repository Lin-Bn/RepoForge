using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using RepoForge.Models.Pipeline;
using RepoForge.Plugins;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 真实 WPF 窗口级测试：用**临时数据根**（环境变量覆盖）构造 <see cref="MainWindow"/>，
/// 验证工具栏工作区下拉的绑定、标题跟随与切换，全程不碰真实的 %LocalAppData% 与用户工程。
/// <para>
/// 覆盖的环境变量见 <see cref="WorkspaceService"/>：<c>REPOFORGE_DATA_ROOT</c> /
/// <c>REPOFORGE_LEGACY_ROOT</c>。
/// </para>
/// </summary>
[TestClass]
public class WindowUiTests
{
    private static void RunOnSta(Action action, int timeoutSeconds = 30)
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
            $"UI 操作未在 {timeoutSeconds}s 内完成——疑似死循环或界面阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public void MainWindow_BindsWorkspaceSelectorAndFollowsSwitch()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var previousRoot = Environment.GetEnvironmentVariable("REPOFORGE_DATA_ROOT");
        var previousLegacy = Environment.GetEnvironmentVariable("REPOFORGE_LEGACY_ROOT");

        // 关键：把数据根整体指向临时目录，测试不会读写真实的 %LocalAppData%\RepoForge
        Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", root);
        Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", legacy);
        try
        {
            RunOnSta(() =>
            {
                var service = new WorkspaceService();      // 走环境变量覆盖
                var vm = new MainViewModel(service);
                var window = new MainWindow(vm);
                window.ShowActivated = false;
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual("RepoForge — 默认工作区", window.Title, "标题应跟随当前工作区。");
                Assert.AreEqual(1, vm.Workspaces.Count);

                var selector = FindWorkspaceSelector(window, vm);
                Assert.IsNotNull(selector, "工具栏里应能找到绑定 Workspaces 的下拉框。");
                Assert.AreEqual(1, selector.Items.Count);
                Assert.AreSame(vm.CurrentWorkspace, selector.SelectedItem,
                    "下拉选中项应与当前工作区一致（绑定按 Id 匹配实例）。");

                // 新建并切换：标题、下拉选中项、列表项数都应同步
                var second = vm.AddWorkspace("第二个");
                window.UpdateLayout();

                Assert.AreEqual("RepoForge — 第二个", window.Title);
                Assert.AreEqual(2, selector.Items.Count);
                Assert.AreSame(second, selector.SelectedItem);

                // 切回默认工作区
                vm.CurrentWorkspace = vm.Workspaces.First(w =>
                    w.Id == WorkspaceService.DefaultWorkspaceId);
                window.UpdateLayout();

                Assert.AreEqual("RepoForge — 默认工作区", window.Title);
                Assert.AreSame(vm.CurrentWorkspace, selector.SelectedItem);

                // 临时数据根确实生效：工作区目录长在临时目录下
                StringAssert.StartsWith(vm.CurrentWorkspace!.Directory, root);

                window.Close();
                vm.Dispose();
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", previousRoot);
            Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", previousLegacy);
        }
    }

    [TestMethod]
    public void MainWindow_ShowsMigratedWorkspaceDataWithoutTouchingRealProfile()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var previousRoot = Environment.GetEnvironmentVariable("REPOFORGE_DATA_ROOT");
        var previousLegacy = Environment.GetEnvironmentVariable("REPOFORGE_LEGACY_ROOT");

        // 旧版配置放在"程序目录"（这里用临时 legacy 目录模拟），应被迁移进默认工作区
        File.WriteAllText(Path.Combine(legacy, "projects.json"),
            """{"Projects":[{"Name":"Demo","FilePath":"C:\\repo\\Demo.csproj"}]}""");
        Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", root);
        Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", legacy);
        try
        {
            RunOnSta(() =>
            {
                var vm = new MainViewModel(new WorkspaceService());
                var window = new MainWindow(vm);
                window.ShowActivated = false;
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual(1, vm.Projects.Count, "迁移过来的工程应出现在列表里。");
                Assert.AreEqual("Demo", vm.Projects[0].Name);

                var migrated = Path.Combine(root, "workspaces", WorkspaceService.DefaultWorkspaceId, "projects.json");
                Assert.IsTrue(File.Exists(migrated), "迁移目标应位于临时数据根下。");
                Assert.IsTrue(File.Exists(Path.Combine(legacy, "projects.json")), "旧文件应保留（复制而非移动）。");

                window.Close();
                vm.Dispose();
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", previousRoot);
            Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", previousLegacy);
        }
    }

    private static ComboBox? FindWorkspaceSelector(DependencyObject root, MainViewModel vm)
    {
        foreach (var child in Descendants(root))
            if (child is ComboBox combo && ReferenceEquals(combo.ItemsSource, vm.Workspaces))
                return combo;
        return null;
    }

    /// <summary>在临时数据根下执行一段窗口级断言；结束后恢复环境变量。</summary>
    private static void WithTempDataRoot(Action<string, string> body)
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var previousRoot = Environment.GetEnvironmentVariable("REPOFORGE_DATA_ROOT");
        var previousLegacy = Environment.GetEnvironmentVariable("REPOFORGE_LEGACY_ROOT");

        Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", root);
        Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", legacy);
        try
        {
            body(root, legacy);
        }
        finally
        {
            Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", previousRoot);
            Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", previousLegacy);
        }
    }

    [TestMethod]
    public void MainWindow_WorkspaceToolbarButtons_AreCommandBound()
    {
        WithTempDataRoot((_, _) => RunOnSta(() =>
        {
            var vm = new MainViewModel(new WorkspaceService());
            var window = new MainWindow(vm);
            window.ShowActivated = false;
            window.Show();
            window.UpdateLayout();

            var bound = Descendants(window).OfType<Button>()
                .Where(b => b.Command != null)
                .Select(b => b.Command)
                .Concat(LogicalDescendants(window).OfType<MenuItem>()
                    .Where(m => m.Command != null)
                    .Select(m => m.Command))
                .ToHashSet();

            Assert.IsTrue(bound.Contains(vm.NewWorkspaceCommand), "＋ 新建工作区按钮应绑定命令。");
            Assert.IsTrue(bound.Contains(vm.RenameWorkspaceCommand), "✎ 重命名按钮应绑定命令。");
            Assert.IsTrue(bound.Contains(vm.DeleteWorkspaceCommand), "🗑 删除按钮应绑定命令。");
            Assert.IsTrue(bound.Contains(vm.OpenWorkspaceFolderCommand), "📁 打开目录按钮应绑定命令。");
            Assert.IsTrue(bound.Contains(vm.RefreshWorkspacesCommand), "⟳ 刷新按钮应绑定命令。");

            window.Close();
            vm.Dispose();
        }));
    }

    [TestMethod]
    public void PipelineEditor_RunToolbarButtons_AreCommandBound()
    {
        RunOnSta(() =>
        {
            var window = new RepoForge.Views.Pipeline.PipelineWindow();
            window.ShowActivated = false;
            window.Show();
            window.UpdateLayout();

            var vm = (PipelineWindowViewModel)window.DataContext;
            var buttons = Descendants(window).OfType<Button>().ToList();

            Assert.IsTrue(buttons.Any(b => ReferenceEquals(b.Command, vm.ExecuteCommand)),
                "Run Pipeline 按钮应绑定 ExecuteCommand。");
            Assert.IsTrue(buttons.Any(b => ReferenceEquals(b.Command, vm.RunSelectedCommand)),
                "Selected 按钮应绑定 RunSelectedCommand。");
            Assert.IsTrue(buttons.Any(b => ReferenceEquals(b.Command, vm.StopCommand)),
                "Stop 按钮应绑定 StopCommand。");
            Assert.IsFalse(vm.StopCommand.CanExecute(null), "未运行时 Stop 应不可用。");

            window.Close();
        });
    }

    [TestMethod]
    public void MainWindow_GitTimeoutBox_BindsAndWritesBack()
    {
        WithTempDataRoot((_, _) => RunOnSta(() =>
        {
            var vm = new MainViewModel(new WorkspaceService());
            var window = new MainWindow(vm);
            window.ShowActivated = false;
            window.Show();
            window.UpdateLayout();

            var box = Descendants(window).OfType<TextBox>()
                .FirstOrDefault(t => BindingOperations.GetBinding(t, TextBox.TextProperty)?.Path?.Path
                    == nameof(MainViewModel.GitTimeoutSeconds));
            Assert.IsNotNull(box, "工具栏应有绑定 GitTimeoutSeconds 的超时输入框。");
            Assert.AreEqual("0", box.Text, "默认超时应为 0（不超时）。");

            vm.GitTimeoutSeconds = 120;
            window.UpdateLayout();
            Assert.AreEqual("120", box.Text, "设置变化应反映到输入框。");

            box.Text = "180";
            Assert.AreEqual(180, vm.GitTimeoutSeconds, "在输入框里修改应写回设置。");

            window.Close();
            vm.Dispose();
        }));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var grandChild in Descendants(child))
                yield return grandChild;
        }
    }

    /// <summary>逻辑树遍历：菜单项在未展开时不在可视树里，但仍在逻辑树中。</summary>
    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dependencyObject) continue;
            yield return dependencyObject;
            foreach (var grandChild in LogicalDescendants(dependencyObject))
                yield return grandChild;
        }
    }

    [TestMethod]
    public void PipelineEditor_LoadsLegacyNumericTemplate_AndSavesStringKinds()
    {
        RunOnSta(() =>
        {
            var window = new RepoForge.Views.Pipeline.PipelineWindow();
            window.ShowActivated = false;
            window.Show();
            window.UpdateLayout();

            var vm = (PipelineWindowViewModel)window.DataContext;

            // 旧模板：数字 Kind + 配置（模拟真实历史文件）
            vm.Canvas.DeserializeFromJson("""
                {
                  "Nodes": [
                    { "Id": "v1", "Kind": 8, "DisplayName": "Save", "X": 10, "Y": 20,
                      "Config": { "$type": "VersionSave", "VersionFilePath": "C:\\repo\\version.h", "Major": 1, "Minor": 2, "Patch": 3 } }
                  ],
                  "Edges": []
                }
                """);
            window.UpdateLayout();

            Assert.AreEqual(1, vm.Canvas.Nodes.Count);
            Assert.AreEqual(PipelineNodeKind.VersionSave, vm.Canvas.Nodes[0].Kind);
            Assert.IsTrue(vm.Canvas.Nodes[0].Config is VersionSaveNodeConfig,
                "旧模板的 Config 应被正确反序列化。");

            vm.Canvas.SelectedNode = vm.Canvas.Nodes[0];
            window.UpdateLayout();
            Assert.IsTrue(vm.Canvas.HasDataDrivenParams, "载入旧模板后属性面板应可渲染。");

            // 保存后升级成字符串 Kind
            var saved = vm.Canvas.SerializeToJson();
            StringAssert.Matches(saved, new Regex("\"Kind\": \"(VersionSave|Version)\""));

            window.Close();
        });
    }

    [TestMethod]
    public void PipelineEditor_LoadsExternalPluginConfigType()
    {
        RunOnSta(() =>
        {
            // 模拟外部插件：只注册它自己的节点类型（不注册内置类型）
            var loader = new PluginLoader();
            loader.Register(new TestExternalPlugin());

            var window = new RepoForge.Views.Pipeline.PipelineWindow(pluginLoader: loader);
            window.ShowActivated = false;
            window.Show();
            window.UpdateLayout();

            var vm = (PipelineWindowViewModel)window.DataContext;
            vm.Canvas.DeserializeFromJson("""
                {
                  "Nodes": [
                    { "Id": "e1", "Kind": "Script", "DisplayName": "External", "X": 0, "Y": 0,
                      "Config": { "$type": "Test.External", "NodeTypeId": "Test.External", "Payload": "hello" } }
                  ],
                  "Edges": []
                }
                """);
            window.UpdateLayout();

            Assert.AreEqual(1, vm.Canvas.Nodes.Count);
            var config = vm.Canvas.Nodes[0].Config as TestExternalNodeConfig;
            Assert.IsNotNull(config, "外部插件的配置类型应能被反序列化。");
            Assert.AreEqual("hello", config.Payload);

            vm.Canvas.SelectedNode = vm.Canvas.Nodes[0];
            window.UpdateLayout();
            Assert.IsTrue(vm.Canvas.HasDataDrivenParams, "外部插件的参数面板应可渲染。");

            using var doc = JsonDocument.Parse(vm.Canvas.SerializeToJson());
            var discriminator = doc.RootElement
                .GetProperty("Nodes")[0]
                .GetProperty("Config")
                .GetProperty("$type")
                .GetString();
            Assert.AreEqual(TestExternalNodeConfig.Discriminator, discriminator,
                "保存时应写出插件登记的判别符。");

            window.Close();
        });
    }

    [TestMethod]
    public void MainWindowAndEditor_ShareThePluginHost()
    {
        WithTempDataRoot((_, _) => RunOnSta(() =>
        {
            var vm = new MainViewModel(new WorkspaceService());
            var main = new MainWindow(vm);
            main.ShowActivated = false;
            main.Show();
            main.UpdateLayout();

            var editor = new RepoForge.Views.Pipeline.PipelineWindow();
            editor.ShowActivated = false;
            editor.Show();
            editor.UpdateLayout();

            var editorVm = (PipelineWindowViewModel)editor.DataContext;

            Assert.AreSame(PluginHost.Shared.NodeTypes, vm.NodeTypes,
                "主窗口应使用共享插件宿主。");
            Assert.AreSame(PluginHost.Shared.NodeTypes, editorVm.NodeTypes,
                "编辑器应使用共享插件宿主，而不是再建一套。");

            editor.Close();
            main.Close();
            vm.Dispose();
        }));
    }
}
