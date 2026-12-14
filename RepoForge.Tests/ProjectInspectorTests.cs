using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RepoForge.Models;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>
/// <see cref="ProjectInspectorView"/> 的 STA 真渲染回归：
/// 空 DataContext 空态、完整工程渲染、配置回写、构建方式三态、脚本勾选回写、
/// 路径裁剪/ToolTip、依赖列表，以及底部两个外部命令挂点。
/// </summary>
[TestClass]
public class ProjectInspectorTests
{
    private const int DefaultTimeoutSeconds = 30;

    // ── STA 线程 ────────────────────────────────────────────────────────────

    private static void RunOnSta(Action action, int timeoutSeconds = DefaultTimeoutSeconds)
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
            $"Inspector 渲染未在 {timeoutSeconds}s 内完成——疑似 UI 线程被阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    // ── 临时目录 / 工程文件 ─────────────────────────────────────────────────

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string NewProjectFile(string dir, string name = "Demo.csproj")
    {
        var file = Path.Combine(dir, name);
        File.WriteAllText(file, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        return file;
    }

    private static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 临时目录清理尽力而为，不影响测试结论。 */ }
    }

    // ── 宿主窗口 / 可视化树 / 交互 ──────────────────────────────────────────

    /// <summary>把控件放进真实窗口并 Show + 布局，确保 DataTemplate/Binding 真正实例化。</summary>
    private static Window ShowInWindow(FrameworkElement content, double width = 360, double height = 720)
    {
        var window = new Window
        {
            Content = content,
            Width = width,
            Height = height,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Left = -10000,
            Top = -10000
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    /// <summary>
    /// 触发真实按钮点击。ButtonAutomationPeer.Invoke 会把点击排到 Input 优先级，
    /// 因此在同一优先级压一个空操作把队列冲干净，保证命令已执行。
    /// </summary>
    private static void Click(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        var provider = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!;
        provider.Invoke();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Input, new Action(() => { }));
    }

    private sealed class RecordingCommand : ICommand
    {
        public int Executed { get; private set; }
        public object? LastParameter { get; private set; }

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            Executed++;
            LastParameter = parameter;
        }
    }

    // ── 用例 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void NullDataContext_ShowsEmptyStateAndHidesDetailPanel()
    {
        RunOnSta(() =>
        {
            var view = new ProjectInspectorView { DataContext = null };
            var window = ShowInWindow(view);
            try
            {
                window.UpdateLayout();

                Assert.AreEqual(Visibility.Visible, view.EmptyStateText.Visibility,
                    "DataContext 为 null 时应显示「未选择工程」空态。");
                Assert.AreEqual("未选择工程", view.EmptyStateText.Text,
                    "空态文案应明确提示未选择工程。");
                Assert.AreEqual(Visibility.Collapsed, view.DetailRoot.Visibility,
                    "DataContext 为 null 时详情区应整体收起，不能渲染一堆空字段。");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [TestMethod]
    public void FullProject_RendersHeaderConfigurationScriptsAndDependencies()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var file = NewProjectFile(dir);
                var scriptPath = Path.Combine(dir, "after-build.ps1");

                var project = new ProjectItem { Name = "DemoApp", FilePath = file };
                project.Scripts.Add(new ScriptEntry
                {
                    Name = "after-build",
                    ScriptPath = scriptPath,
                    RunAfterBuild = true
                });
                project.DependencyNames.Add("Core");
                project.DependencyNames.Add("Infra");

                var view = new ProjectInspectorView { DataContext = project };
                var window = ShowInWindow(view);
                try
                {
                    window.UpdateLayout();

                    Assert.AreEqual(Visibility.Collapsed, view.EmptyStateText.Visibility,
                        "有工程时不应再显示空态。");
                    Assert.AreEqual(Visibility.Visible, view.DetailRoot.Visibility);

                    Assert.AreEqual("DemoApp", view.ProjectNameText.Text, "顶部应显示工程名。");
                    Assert.AreEqual(file, view.ProjectPathText.Text, "顶部应显示完整路径。");
                    Assert.AreEqual(file, view.ProjectPathText.ToolTip, "路径 ToolTip 应是全路径。");
                    Assert.AreEqual(TextTrimming.CharacterEllipsis, view.ProjectPathText.TextTrimming,
                        "路径应裁剪显示，避免长路径撑破右侧面板。");
                    Assert.AreEqual("构建工程", view.ProjectKindText.Text,
                        "Project 文件存在时应显示「构建工程」徽标。");

                    Assert.AreEqual(project.AvailableConfigurations.Count, view.ConfigurationComboBox.Items.Count,
                        "配置 ComboBox 应绑定 AvailableConfigurations。");
                    Assert.AreEqual("Debug|Any CPU", view.ConfigurationComboBox.SelectedItem,
                        "配置 ComboBox 应反映 ProjectItem.SelectedConfiguration。");

                    Assert.AreEqual(1, view.ScriptsList.Items.Count,
                        "1 个 ScriptEntry 应渲染 1 行脚本。");
                    Assert.AreEqual(Visibility.Collapsed, view.NoScriptsText.Visibility,
                        "有脚本时「暂无脚本」应隐藏。");
                    Assert.AreEqual(2, view.DependenciesList.Items.Count,
                        "2 个依赖应渲染 2 行。");
                    Assert.AreEqual(Visibility.Collapsed, view.NoDependenciesText.Visibility,
                        "有依赖时「暂无依赖」应隐藏。");

                    // 脚本行：CheckBox 勾选 + 名称 + 路径（裁剪 + ToolTip 全路径）。
                    var scriptCheck = Descendants(view).OfType<CheckBox>()
                        .FirstOrDefault(cb => ReferenceEquals(cb.DataContext, project.Scripts[0]));
                    Assert.IsNotNull(scriptCheck, "脚本行应渲染 RunAfterBuild 勾选框。");
                    Assert.IsTrue(scriptCheck!.IsChecked, "RunAfterBuild=true 时勾选框应被勾选。");
                    Assert.IsTrue(Descendants(scriptCheck).OfType<TextBlock>().Any(t => t.Text == "after-build"),
                        "脚本勾选框内应显示脚本名称。");

                    var scriptPathText = Descendants(view).OfType<TextBlock>()
                        .FirstOrDefault(t => t.Text == scriptPath);
                    Assert.IsNotNull(scriptPathText, "脚本行应显示脚本路径。");
                    Assert.AreEqual(scriptPath, scriptPathText!.ToolTip, "脚本路径 ToolTip 应是全路径。");
                    Assert.AreEqual(TextTrimming.CharacterEllipsis, scriptPathText.TextTrimming,
                        "脚本路径应裁剪显示。");

                    // 依赖行只读渲染。
                    Assert.IsTrue(Descendants(view).OfType<TextBlock>().Any(t => t.Text == "Core"),
                        "依赖列表应渲染 Core。");
                    Assert.IsTrue(Descendants(view).OfType<TextBlock>().Any(t => t.Text == "Infra"),
                        "依赖列表应渲染 Infra。");
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void ProjectWithoutScriptsOrDependencies_ShowsPlaceholders()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var project = new ProjectItem { Name = "Empty", FilePath = NewProjectFile(dir) };
                var view = new ProjectInspectorView { DataContext = project };
                var window = ShowInWindow(view);
                try
                {
                    window.UpdateLayout();

                    Assert.AreEqual(Visibility.Visible, view.NoScriptsText.Visibility,
                        "没有脚本时应显示「暂无脚本」。");
                    Assert.AreEqual(Visibility.Visible, view.NoDependenciesText.Visibility,
                        "没有依赖时应显示「暂无依赖」。");
                    Assert.AreEqual(0, view.ScriptsList.Items.Count);
                    Assert.AreEqual(0, view.DependenciesList.Items.Count);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void ConfigurationComboBox_ReadsAndWritesSelectedConfiguration()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var project = new ProjectItem { Name = "Config", FilePath = NewProjectFile(dir) };
                var view = new ProjectInspectorView { DataContext = project };
                var window = ShowInWindow(view);
                try
                {
                    window.UpdateLayout();
                    Assert.AreEqual("Debug|Any CPU", view.ConfigurationComboBox.SelectedItem);

                    view.ConfigurationComboBox.SelectedItem = "Release|Any CPU";
                    window.UpdateLayout();
                    Assert.AreEqual("Release|Any CPU", project.SelectedConfiguration,
                        "通过 ComboBox 选择配置应回写到 ProjectItem.SelectedConfiguration。");

                    project.SelectedConfiguration = "Debug|Any CPU";
                    window.UpdateLayout();
                    Assert.AreEqual("Debug|Any CPU", view.ConfigurationComboBox.SelectedItem,
                        "模型侧修改配置后 ComboBox 应同步。");
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void BuildModeRadioButtons_AreExclusiveAndWriteBackToProject()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var project = new ProjectItem { Name = "Mode", FilePath = NewProjectFile(dir) };
                var view = new ProjectInspectorView { DataContext = project };
                var window = ShowInWindow(view);
                try
                {
                    window.UpdateLayout();

                    // 默认 DoBuild=true。
                    Assert.IsTrue(view.BuildRadioButton.IsChecked, "默认应选中「构建」。");
                    Assert.IsFalse(view.RebuildRadioButton.IsChecked);
                    Assert.IsFalse(view.SkipRadioButton.IsChecked);

                    // 构建 → 重新构建。
                    view.RebuildRadioButton.IsChecked = true;
                    window.UpdateLayout();
                    Assert.IsTrue(project.DoRebuild, "选「重新构建」应回写 DoRebuild=true。");
                    Assert.IsFalse(project.DoBuild, "选「重新构建」应清掉 DoBuild。");
                    Assert.IsFalse(project.IsSkipped);
                    Assert.IsFalse(view.BuildRadioButton.IsChecked, "三态互斥：构建应被取消。");
                    Assert.IsTrue(view.RebuildRadioButton.IsChecked);
                    Assert.IsFalse(view.SkipRadioButton.IsChecked);

                    // 重新构建 → 跳过。
                    view.SkipRadioButton.IsChecked = true;
                    window.UpdateLayout();
                    Assert.IsTrue(project.IsSkipped, "选「跳过」应回写 IsSkipped=true。");
                    Assert.IsFalse(project.DoBuild);
                    Assert.IsFalse(project.DoRebuild);
                    Assert.IsFalse(view.BuildRadioButton.IsChecked);
                    Assert.IsFalse(view.RebuildRadioButton.IsChecked);
                    Assert.IsTrue(view.SkipRadioButton.IsChecked);

                    // 跳过 → 构建。
                    view.BuildRadioButton.IsChecked = true;
                    window.UpdateLayout();
                    Assert.IsTrue(project.DoBuild, "选「构建」应回写 DoBuild=true。");
                    Assert.IsFalse(project.DoRebuild);
                    Assert.IsFalse(project.IsSkipped);
                    Assert.IsTrue(view.BuildRadioButton.IsChecked);
                    Assert.IsFalse(view.RebuildRadioButton.IsChecked);
                    Assert.IsFalse(view.SkipRadioButton.IsChecked);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void ScriptCheckBox_IsLeftAlignedAndWritesRunAfterBuild()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var project = new ProjectItem { Name = "Scripts", FilePath = NewProjectFile(dir) };
                var script = new ScriptEntry
                {
                    Name = "after-build",
                    ScriptPath = Path.Combine(dir, "after-build.ps1"),
                    RunAfterBuild = true
                };
                project.Scripts.Add(script);

                var view = new ProjectInspectorView { DataContext = project };
                var window = ShowInWindow(view);
                try
                {
                    window.UpdateLayout();

                    var checkBox = Descendants(view).OfType<CheckBox>()
                        .FirstOrDefault(cb => ReferenceEquals(cb.DataContext, script));
                    Assert.IsNotNull(checkBox, "脚本行应渲染 CheckBox。");
                    Assert.AreEqual(HorizontalAlignment.Left, checkBox!.HorizontalAlignment,
                        "脚本 CheckBox 必须左对齐，不能拉伸到整行。");
                    Assert.IsTrue(checkBox.ActualWidth < view.ScriptsList.ActualWidth,
                        "脚本 CheckBox 点击区不应铺满整行宽度。");

                    checkBox.IsChecked = false;
                    window.UpdateLayout();
                    Assert.IsFalse(script.RunAfterBuild,
                        "取消勾选应回写 ScriptEntry.RunAfterBuild=false。");

                    script.RunAfterBuild = true;
                    window.UpdateLayout();
                    Assert.IsTrue(checkBox.IsChecked,
                        "模型侧修改 RunAfterBuild 后勾选框应同步。");
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void HookButtons_ExecuteInjectedCommands_AndTolerateNullCommands()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var project = new ProjectItem { Name = "Hooks", FilePath = NewProjectFile(dir) };
                var edit = new RecordingCommand();
                var close = new RecordingCommand();

                var view = new ProjectInspectorView
                {
                    DataContext = project,
                    EditProjectCommand = edit,
                    CloseCommand = close
                };
                var window = ShowInWindow(view);
                try
                {
                    window.UpdateLayout();

                    Assert.AreSame(edit, view.EditProjectButton.Command,
                        "「编辑完整工程…」按钮应绑定控件的 EditProjectCommand 挂点。");
                    Assert.AreSame(close, view.CloseButton.Command,
                        "「关闭」按钮应绑定控件的 CloseCommand 挂点。");
                    Assert.AreEqual("编辑完整工程…", view.EditProjectButton.Content);
                    Assert.AreEqual("关闭", view.CloseButton.Content);

                    Click(view.EditProjectButton);
                    Assert.AreEqual(1, edit.Executed, "点击「编辑完整工程…」应执行注入的命令。");
                    Assert.AreSame(project, edit.LastParameter,
                        "编辑命令应以当前 ProjectItem（控件 DataContext）作为参数。");

                    Click(view.CloseButton);
                    Assert.AreEqual(1, close.Executed, "点击「关闭」应执行注入的命令。");
                }
                finally
                {
                    window.Close();
                }
            });

            // 未注入命令时点击不应抛异常（挂点可空）。
            RunOnSta(() =>
            {
                var view = new ProjectInspectorView { DataContext = null };
                var window = ShowInWindow(view);
                try
                {
                    window.UpdateLayout();
                    Assert.IsNull(view.EditProjectButton.Command);
                    Click(view.EditProjectButton);
                    Click(view.CloseButton);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void GitOnlyProject_ShowsHintHidesBuildModeAndReflectsStatus()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                // 目录（而非工程文件）→ ProjectItem.GitOnly == true。
                var project = new ProjectItem { Name = "RepoOnly", FilePath = dir };
                Assert.IsTrue(project.GitOnly, "目录路径应被识别为仅 Git。");

                var view = new ProjectInspectorView { DataContext = project };
                var window = ShowInWindow(view);
                try
                {
                    window.UpdateLayout();

                    StringAssert.Contains(view.ProjectKindText.Text, "仅 Git",
                        "仅 Git 工程应显示明确的类型提示。");
                    Assert.AreEqual("仅 Git", view.BuildPlanText.Text,
                        "仅 Git 工程不应显示构建计划。");
                    Assert.AreEqual(Visibility.Collapsed, view.BuildModePanel.Visibility,
                        "仅 Git 工程没有构建方式，三态单选应隐藏。");

                    Assert.AreEqual("空闲", view.BuildStatusText.Text);
                    project.BuildStatus = BuildStatus.Building;
                    window.UpdateLayout();
                    Assert.AreEqual("构建中", view.BuildStatusText.Text,
                        "构建状态提示应跟随 BuildStatus 变化。");
                    project.BuildStatus = BuildStatus.Failed;
                    window.UpdateLayout();
                    Assert.AreEqual("构建失败", view.BuildStatusText.Text,
                        "失败状态应有明确文案。");
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            Cleanup(dir);
        }
    }
}
