using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>
/// 内联 Inspector 完整编辑的回归：依赖增删与循环检测、脚本增删/路径浏览注入/参数编辑、
/// 版本模板加载/脏→保存/取消/无改动不写、切换工程脏保护、保存回调与失败回滚，
/// 以及 <see cref="ProjectInspectorEditorView"/> 的 STA 真渲染与可访问性名称。
/// </summary>
[TestClass]
public class ProjectInspectorEditorTests
{
    private const int DefaultTimeoutSeconds = 30;

    // ── 基础设施 ────────────────────────────────────────────────────────────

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
            $"Inspector 编辑视图渲染未在 {timeoutSeconds}s 内完成——疑似 UI 线程被阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        // 固定 ProfileRoot 为临时目录（否则会向上找到用户目录里的 .git，模板路径不可控）。
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        return dir;
    }

    private static ProjectItem NewProject(string dir, string name)
    {
        var file = Path.Combine(dir, $"{name}.csproj");
        if (!File.Exists(file)) File.WriteAllText(file, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        return new ProjectItem { Name = name, FilePath = file };
    }

    private static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 临时目录清理尽力而为，不影响测试结论。 */ }
    }

    private static void WriteProfile(string root, string templatePath, string output = "")
        => TemplateProfileService.Save(root, new TemplateProfile { FilePath = templatePath, OutputFile = output });

    private static Window ShowInWindow(FrameworkElement content, double width = 400, double height = 780)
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

    // ── 依赖 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void AvailableDependencies_ExcludeSelfDuplicateNamesAndAlreadyAdded()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            var core = NewProject(dir, "Core");
            var infra = NewProject(dir, "Infra");
            app.DependencyNames.Add("Core");

            var vm = new ProjectInspectorViewModel(app, [app, core, infra]);

            CollectionAssert.AreEquivalent(new[] { "Infra" }, vm.AvailableDependencies.ToList(),
                "可选依赖不能包含自身，也不能包含已经添加过的依赖；同名工程只出现一次。");

            vm.SelectedAvailableDependency = "Infra";
            vm.AddDependencyCommand.Execute(null);
            CollectionAssert.AreEquivalent(new[] { "Core", "Infra" }, vm.Dependencies.ToList());
            Assert.AreEqual(0, vm.AvailableDependencies.Count,
                "添加后候选列表应立即刷新，不重复显示已添加依赖。");
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void AddDependencyCommand_StagesEditAndSaveAppliesToProject()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            var core = NewProject(dir, "Core");
            var saved = new List<ProjectInspectorViewModel>();
            var vm = new ProjectInspectorViewModel(app, [app, core],
                new ProjectInspectorEditorOptions { SaveCallback = saved.Add });

            Assert.IsFalse(vm.IsDirty, "新建编辑器不应凭空变脏。");

            vm.SelectedAvailableDependency = "Core";
            Assert.IsTrue(vm.AddDependencyCommand.CanExecute(null));
            vm.AddDependencyCommand.Execute(null);

            Assert.IsTrue(vm.IsDirty, "依赖修改后应进入脏状态。");
            Assert.AreEqual(0, app.DependencyNames.Count,
                "依赖修改在保存前只存在于编辑工作副本，不应提前改模型。");
            Assert.IsFalse(vm.CanSwitchProject(), "脏状态下不允许直接切换工程。");

            Assert.IsTrue(vm.Save(), vm.LastError);
            CollectionAssert.Contains(app.DependencyNames.ToList(), "Core",
                "保存后依赖应写回 ProjectItem。");
            Assert.AreEqual(1, saved.Count, "保存成功后应调用注入的保存回调。");
            Assert.AreSame(vm, saved[0], "回调参数应是当前 VM，root 可从 Project 取回模型。");
            Assert.IsFalse(vm.IsDirty);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void RemoveDependencyCommand_RemovesAndPersists()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            app.DependencyNames.Add("Core");
            var core = NewProject(dir, "Core");

            var vm = new ProjectInspectorViewModel(app, [app, core]);
            Assert.AreEqual(1, vm.Dependencies.Count);
            Assert.IsFalse(vm.IsDirty);

            vm.SelectedDependency = "Core";
            Assert.IsTrue(vm.RemoveDependencyCommand.CanExecute(null));
            vm.RemoveDependencyCommand.Execute(null);

            Assert.AreEqual(0, vm.Dependencies.Count);
            Assert.IsTrue(vm.IsDirty);
            Assert.IsTrue(vm.Save(), vm.LastError);
            Assert.AreEqual(0, app.DependencyNames.Count, "保存后应移除模型上的依赖。");
            CollectionAssert.Contains(vm.AvailableDependencies.ToList(), "Core",
                "移除后该工程应重新出现在可选依赖里。");
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void AddDependency_RejectsCycleAndReportsError()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            var lib = NewProject(dir, "Lib");
            // App 添加 Lib 后：Lib -> App 已经存在，形成 App -> Lib -> App 环。
            lib.DependencyNames.Add("App");

            var vm = new ProjectInspectorViewModel(app, [app, lib]);
            vm.SelectedAvailableDependency = "Lib";
            vm.AddDependencyCommand.Execute(null);

            Assert.AreEqual(0, vm.Dependencies.Count, "检测到循环依赖时不能添加。");
            Assert.AreEqual(0, app.DependencyNames.Count);
            Assert.IsFalse(vm.IsDirty, "被拒绝的依赖修改不应留下脏状态。");
            Assert.IsNotNull(vm.LastError);
            StringAssert.Contains(vm.LastError!, "循环依赖");
            Assert.IsTrue(vm.WouldCreateCycle("App", "Lib"),
                "公共循环检测方法应能直接被 root/测试复用。");
        }
        finally
        {
            Cleanup(dir);
        }
    }

    // ── 脚本 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void Scripts_AddAllowsEmptyPath_RemovePersists()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            var vm = new ProjectInspectorViewModel(app, [app]);

            vm.AddScriptCommand.Execute(null);

            Assert.AreEqual(1, vm.Scripts.Count);
            Assert.IsNotNull(vm.SelectedScript);
            Assert.AreEqual(string.Empty, vm.SelectedScript!.ScriptPath,
                "新增脚本不应默认指向工程目录（目录会被当成可执行文件启动）。");
            Assert.AreEqual(0, app.Scripts.Count, "保存前不应改模型。");
            Assert.IsTrue(vm.IsDirty);

            Assert.IsTrue(vm.Save(), vm.LastError);
            Assert.AreEqual(1, app.Scripts.Count);
            Assert.AreEqual(string.Empty, app.Scripts[0].ScriptPath);

            vm.RemoveScriptCommand.Execute(null);
            Assert.AreEqual(0, vm.Scripts.Count);
            Assert.IsTrue(vm.Save(), vm.LastError);
            Assert.AreEqual(0, app.Scripts.Count);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void BrowseScriptPath_UsesInjectedPickerAndPersists()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            var scriptFile = Path.Combine(dir, "after-build.ps1");
            File.WriteAllText(scriptFile, "Write-Host ok");

            var vm = new ProjectInspectorViewModel(app, [app],
                new ProjectInspectorEditorOptions { ScriptPathPicker = () => scriptFile });

            vm.AddScriptCommand.Execute(null);
            Assert.IsTrue(vm.BrowseScriptPathCommand.CanExecute(null));
            vm.BrowseScriptPathCommand.Execute(null);

            Assert.AreEqual(scriptFile, vm.SelectedScript!.ScriptPath,
                "路径浏览应通过注入的选择委托写入所选脚本。");
            Assert.IsTrue(vm.Save(), vm.LastError);
            Assert.AreEqual(scriptFile, app.Scripts[0].ScriptPath);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void BrowseScriptPath_CancelledPickerKeepsExistingPath()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            app.Scripts.Add(new ScriptEntry
            {
                Name = "existing",
                ScriptPath = Path.Combine(dir, "existing.ps1")
            });

            var vm = new ProjectInspectorViewModel(app, [app],
                new ProjectInspectorEditorOptions { ScriptPathPicker = () => null });

            vm.SelectedScript = vm.Scripts[0];
            var before = vm.SelectedScript.ScriptPath;
            vm.BrowseScriptPathCommand.Execute(null);

            Assert.AreEqual(before, vm.SelectedScript.ScriptPath,
                "用户取消文件选择时应保持原路径不变。");
            Assert.IsFalse(vm.IsDirty);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void ScriptConfigurationArguments_EditAndPersist()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            app.Scripts.Add(new ScriptEntry
            {
                Name = "publish",
                ScriptPath = Path.Combine(dir, "publish.ps1"),
                Arguments = new Dictionary<string, string> { ["Debug|Any CPU"] = "--old" }
            });

            var vm = new ProjectInspectorViewModel(app, [app]);
            Assert.IsFalse(vm.IsDirty, "从模型加载的脚本参数不应被误判为脏。");

            var entry = vm.Scripts[0].ConfigurationArguments
                .First(a => a.Configuration == "Debug|Any CPU");
            entry.Arguments = "--new --verbose";

            Assert.IsTrue(vm.IsDirty, "修改脚本参数应进入脏状态。");
            Assert.AreEqual("--old", app.Scripts[0].Arguments["Debug|Any CPU"],
                "保存前不应提前修改模型。");

            Assert.IsTrue(vm.Save(), vm.LastError);
            Assert.AreEqual("--new --verbose", app.Scripts[0].Arguments["Debug|Any CPU"],
                "保存后参数应写回对应配置。");
        }
        finally
        {
            Cleanup(dir);
        }
    }

    // ── 版本模板 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void Template_LoadsExistingProfileAndContent()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            File.WriteAllText(Path.Combine(dir, "version.h.j2"), "release ?= v1");
            WriteProfile(dir, "version.h.j2", "version.h");

            var vm = new ProjectInspectorViewModel(app, [app]);

            Assert.AreEqual("version.h.j2", vm.TemplateFilePath);
            Assert.AreEqual("version.h", vm.TemplateOutputFile);
            Assert.AreEqual("release ?= v1", vm.TemplateContent);
            Assert.IsFalse(vm.IsDirty, "刚加载的模板不应视为已修改。");
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void Template_NoEditSaveDoesNotTouchFileOrCreateMissingTemplate()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            File.WriteAllText(Path.Combine(dir, "version.h.j2"), "original");
            WriteProfile(dir, "version.h.j2");

            var vm = new ProjectInspectorViewModel(app, [app]);
            Assert.IsTrue(vm.Save(), vm.LastError);
            Assert.AreEqual("original", File.ReadAllText(Path.Combine(dir, "version.h.j2")),
                "未编辑内容时保存不能重写模板文件。");
            Assert.IsFalse(vm.SaveTemplate(),
                "未编辑时 SaveTemplate 应明确报告没有写盘。");

            // 模板文件不存在 + 未输入内容：不能凭空创建空模板。
            var missingDir = NewTempDir();
            try
            {
                var missingApp = NewProject(missingDir, "Missing");
                WriteProfile(missingDir, "missing.j2");
                var missingVm = new ProjectInspectorViewModel(missingApp, [missingApp]);

                Assert.IsFalse(File.Exists(Path.Combine(missingDir, "missing.j2")));
                Assert.IsTrue(missingVm.Save(), missingVm.LastError);
                Assert.IsFalse(File.Exists(Path.Combine(missingDir, "missing.j2")),
                    "路径不存在且内容为空时，保存不能创建空模板。");
            }
            finally
            {
                Cleanup(missingDir);
            }
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void Template_EditSaveWritesContentAndProfile()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            File.WriteAllText(Path.Combine(dir, "version.h.j2"), "v1");
            WriteProfile(dir, "version.h.j2");

            var vm = new ProjectInspectorViewModel(app, [app]);
            vm.TemplateContent = "version {{ version }}";
            vm.TemplateOutputFile = "generated/version.h";

            Assert.IsTrue(vm.IsDirty);
            Assert.IsTrue(vm.SaveTemplate(), "编辑过的模板内容应真的写盘。");
            Assert.AreEqual("version {{ version }}",
                File.ReadAllText(Path.Combine(dir, "version.h.j2")));
            Assert.IsFalse(vm.HasTemplateContentEdits);

            Assert.IsTrue(vm.Save(), vm.LastError);
            var profile = TemplateProfileService.Load(dir);
            Assert.AreEqual("generated/version.h", profile.OutputFile,
                "路径改动应写入 .repoforge-template.json。");
            Assert.AreEqual("version.h.j2", profile.FilePath);
            Assert.IsFalse(vm.IsDirty);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void Template_CancelRestoresContentAndProfile()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            File.WriteAllText(Path.Combine(dir, "version.h.j2"), "clean source");
            WriteProfile(dir, "version.h.j2", "out/version.h");

            var vm = new ProjectInspectorViewModel(app, [app]);
            vm.TemplateContent = "dirty edit";
            vm.TemplateFilePath = "other.j2";
            Assert.IsTrue(vm.IsDirty);

            vm.CancelCommand.Execute(null);

            Assert.AreEqual("version.h.j2", vm.TemplateFilePath,
                "取消应恢复初始模板路径。");
            Assert.AreEqual("out/version.h", vm.TemplateOutputFile);
            Assert.AreEqual("clean source", vm.TemplateContent,
                "取消应重新读取磁盘上的原始模板内容。");
            Assert.AreEqual("clean source", File.ReadAllText(Path.Combine(dir, "version.h.j2")),
                "取消不能写模板文件。");
            Assert.IsFalse(vm.IsDirty);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void BrowseTemplate_UsesInjectedPickersAndConvertsToRelativePaths()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            Directory.CreateDirectory(Path.Combine(dir, "templates"));
            var templatePath = Path.Combine(dir, "templates", "release.j2");
            var outputPath = Path.Combine(dir, "templates", "release.txt");
            File.WriteAllText(templatePath, "template body");
            File.WriteAllText(outputPath, "old output");

            var vm = new ProjectInspectorViewModel(app, [app], new ProjectInspectorEditorOptions
            {
                TemplateFilePathPicker = () => templatePath,
                TemplateOutputFilePathPicker = () => outputPath
            });

            vm.BrowseTemplateFileCommand.Execute(null);
            Assert.AreEqual("templates/release.j2", vm.TemplateFilePath,
                "仓库内文件应保存为相对路径（正斜杠）。");
            Assert.AreEqual("template body", vm.TemplateContent,
                "选择模板文件后应加载其内容。");

            vm.BrowseTemplateOutputCommand.Execute(null);
            Assert.AreEqual("templates/release.txt", vm.TemplateOutputFile);

            Assert.IsTrue(vm.Save(), vm.LastError);
            var profile = TemplateProfileService.Load(dir);
            Assert.AreEqual("templates/release.j2", profile.FilePath);
            Assert.AreEqual("templates/release.txt", profile.OutputFile);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    // ── 保存 / 取消 / 脏保护 ────────────────────────────────────────────────

    [TestMethod]
    public void DirtySwitchProtection_CanSwitchProjectAndRequestClose()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            var vm = new ProjectInspectorViewModel(app, [app]);

            Assert.IsTrue(vm.CanSwitchProject());
            Assert.IsTrue(vm.RequestClose(), "没有未保存修改时关闭应直接允许。");

            vm.SelectedConfiguration = "Release|Any CPU";
            Assert.IsTrue(vm.IsDirty);
            Assert.IsFalse(vm.CanSwitchProject());
            Assert.IsFalse(vm.RequestSwitchProject());
            Assert.IsFalse(vm.RequestClose());
            Assert.IsNotNull(vm.LastError);
            StringAssert.Contains(vm.LastError!, "未保存");

            vm.Cancel();
            Assert.IsTrue(vm.CanSwitchProject());
            Assert.IsTrue(vm.RequestClose());
            Assert.AreEqual("Debug|Any CPU", vm.SelectedConfiguration);
            Assert.IsFalse(vm.IsDirty);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void SaveCallbackFailure_RollsBackProjectAndKeepsDirty()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            var core = NewProject(dir, "Core");

            var vm = new ProjectInspectorViewModel(app, [app, core],
                new ProjectInspectorEditorOptions
                {
                    SaveCallback = _ => throw new IOException("projects.json 不可写")
                });

            vm.SelectedConfiguration = "Release|Any CPU";
            vm.SelectedAvailableDependency = "Core";
            vm.AddDependencyCommand.Execute(null);
            vm.AddScriptCommand.Execute(null);

            Assert.IsFalse(vm.Save(), "保存回调抛异常时 Save 应返回 false。");
            Assert.IsNotNull(vm.LastError);
            StringAssert.Contains(vm.LastError!, "保存工程");
            StringAssert.Contains(vm.LastError!, "projects.json 不可写");

            Assert.AreEqual("Debug|Any CPU", app.SelectedConfiguration,
                "回调失败应把模型配置回滚到保存前。");
            Assert.AreEqual(0, app.DependencyNames.Count);
            Assert.AreEqual(0, app.Scripts.Count);
            Assert.IsTrue(vm.IsDirty, "回滚后工作副本仍应与模型不同，保持脏状态供用户重试。");
            Assert.IsFalse(vm.CanSwitchProject());
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [TestMethod]
    public void Cancel_AfterDependencyAndScriptEdits_DiscardsEverything()
    {
        var dir = NewTempDir();
        try
        {
            var app = NewProject(dir, "App");
            app.Scripts.Add(new ScriptEntry { Name = "keep", ScriptPath = "keep.ps1" });
            var core = NewProject(dir, "Core");

            var vm = new ProjectInspectorViewModel(app, [app, core]);
            vm.SelectedAvailableDependency = "Core";
            vm.AddDependencyCommand.Execute(null);
            vm.SelectedScript = vm.Scripts[0];
            vm.SelectedScript.Name = "renamed";
            vm.AddScriptCommand.Execute(null);
            Assert.IsTrue(vm.IsDirty);

            vm.Cancel();

            Assert.AreEqual(0, vm.Dependencies.Count);
            Assert.AreEqual(1, vm.Scripts.Count);
            Assert.AreEqual("keep", vm.Scripts[0].Name,
                "取消应丢弃重命名，从模型重新建立脚本工作副本。");
            Assert.AreEqual("keep", app.Scripts[0].Name, "取消不能修改模型。");
            Assert.AreEqual(0, app.DependencyNames.Count);
            Assert.IsFalse(vm.IsDirty);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    // ── 视图渲染 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void EditorView_RendersSectionsBindingAndAutomationNames()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var app = NewProject(dir, "DemoApp");
                app.DependencyNames.Add("Core");
                app.DependencyNames.Add("Infra");
                app.Scripts.Add(new ScriptEntry
                {
                    Name = "after-build",
                    ScriptPath = Path.Combine(dir, "after-build.ps1")
                });
                File.WriteAllText(Path.Combine(dir, "version.h.j2"), "v1");
                WriteProfile(dir, "version.h.j2");

                var vm = new ProjectInspectorViewModel(app,
                    [app, NewProject(dir, "Core"), NewProject(dir, "Infra"), NewProject(dir, "Tools")]);
                var view = new ProjectInspectorEditorView { DataContext = vm };
                var window = ShowInWindow(view);
                try
                {
                    window.UpdateLayout();

                    Assert.AreEqual(360, view.MinWidth, "右侧 Inspector 至少应有 360px 可用宽度。");
                    Assert.AreEqual(420, view.MaxWidth, "右侧 Inspector 最宽不应超过 420px。");
                    Assert.AreEqual(Visibility.Collapsed, view.EmptyStateText.Visibility);
                    Assert.AreEqual(Visibility.Visible, view.EditorRoot.Visibility);
                    Assert.AreEqual(3, view.EditorTabs.Items.Count,
                        "编辑区应包含依赖 / 脚本 / 版本模板三个分区。");
                    Assert.AreSame(vm.SaveCommand, view.SaveButton.Command);
                    Assert.AreSame(vm.CancelCommand, view.CancelButton.Command);

                    // 依赖页。
                    view.EditorTabs.SelectedIndex = 0;
                    window.UpdateLayout();
                    Assert.AreEqual(2, view.DependenciesList.Items.Count);
                    Assert.AreEqual(1, view.AvailableDependenciesComboBox.Items.Count,
                        "候选依赖只应剩未添加的工程。");

                    // 脚本页。
                    view.EditorTabs.SelectedIndex = 1;
                    window.UpdateLayout();
                    Assert.AreEqual(1, view.ScriptsList.Items.Count);
                    Assert.AreEqual("after-build", view.ScriptNameTextBox.Text);
                    Assert.IsTrue(view.RunAfterBuildCheckBox.IsChecked);
                    Assert.AreEqual(Visibility.Visible, view.ScriptEditorPanel.Visibility);
                    Assert.AreEqual(Visibility.Collapsed, view.NoScriptSelectedText.Visibility);

                    // 版本模板页。
                    view.EditorTabs.SelectedIndex = 2;
                    window.UpdateLayout();
                    Assert.AreEqual("version.h.j2", view.TemplateFileTextBox.Text);
                    Assert.AreEqual("v1", view.TemplateContentTextBox.Text);

                    // 所有输入/按钮都必须有可访问性名称（逐页扫描，TabControl 只实例化当前页）。
                    for (var index = 0; index < view.EditorTabs.Items.Count; index++)
                    {
                        view.EditorTabs.SelectedIndex = index;
                        window.UpdateLayout();

                        var inputs = Descendants(view)
                            .OfType<FrameworkElement>()
                            .Where(e => e is Button or TextBox or ComboBox or CheckBox);
                        foreach (var input in inputs)
                        {
                            var name = AutomationProperties.GetName(input);
                            Assert.IsFalse(string.IsNullOrWhiteSpace(name),
                                $"第 {index} 页的 {input.GetType().Name} 缺少 AutomationProperties.Name。");
                        }
                    }

                    // 脏状态可见性。
                    view.EditorTabs.SelectedIndex = 0;
                    vm.SelectedConfiguration = "Release|Any CPU";
                    window.UpdateLayout();
                    Assert.AreEqual(Visibility.Visible, view.DirtyBadge.Visibility,
                        "有未保存修改时应显示「未保存」徽标。");
                    Assert.AreEqual(Visibility.Visible, view.DirtyText.Visibility);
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
    public void EditorView_NullDataContext_ShowsEmptyState()
    {
        RunOnSta(() =>
        {
            var view = new ProjectInspectorEditorView { DataContext = null };
            var window = ShowInWindow(view);
            try
            {
                window.UpdateLayout();

                Assert.AreEqual(Visibility.Visible, view.EmptyStateText.Visibility);
                Assert.AreEqual("未选择工程", view.EmptyStateText.Text);
                Assert.AreEqual(Visibility.Collapsed, view.EditorRoot.Visibility,
                    "DataContext 不是 ProjectInspectorViewModel 时应整体收起编辑区。");
            }
            finally
            {
                window.Close();
            }
        });
    }
}
