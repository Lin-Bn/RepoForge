using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RepoForge.ViewModels;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>
/// 命令面板 / 快捷键帮助的单元与真实渲染测试：
/// 视图模型负责过滤、选择、执行与关闭请求；窗口负责键盘/焦点/双击与渲染。
/// 所有窗口操作都在独立 STA 线程上完成，避免污染测试宿主线程。
/// </summary>
[TestClass]
public class CommandPaletteTests
{
    private const int DefaultTimeoutSeconds = 30;

    // ── STA / 派发 ──────────────────────────────────────────────────────────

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
            $"命令面板测试未在 {timeoutSeconds}s 内完成——疑似 BAML 加载死循环或 UI 线程被阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    /// <summary>把 Loaded 等更高优先级队列跑完，再断言 UI 状态。</summary>
    private static void Pump(DispatcherObject target)
        => target.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));

    private static void RaiseKey(Window window, Key key)
    {
        var source = PresentationSource.FromVisual(window);
        Assert.IsNotNull(source, "窗口显示后应存在 PresentationSource，才能派发键盘事件。");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        window.RaiseEvent(args);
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

    // ── 测试替身 ────────────────────────────────────────────────────────────

    private sealed class RecordingCommand(bool canExecute = true) : ICommand
    {
        public int Executions { get; private set; }

        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => canExecute;

        public void Execute(object? parameter) => Executions++;
    }

    private static PaletteCommand Cmd(
        string title,
        string category,
        string gesture,
        RecordingCommand? command = null,
        Func<bool>? canExecute = null)
        => new(title, category, gesture, command ?? new RecordingCommand(), canExecute);

    // ── 视图模型：过滤 / 排序 ───────────────────────────────────────────────

    [TestMethod]
    public void Search_FiltersByTitleCategoryAndGesture_IgnoringCase()
    {
        var vm = new CommandPaletteViewModel(new[]
        {
            Cmd("构建", "运行", "F5"),
            Cmd("Git 拉取", "Git", "Ctrl+Shift+G"),
            Cmd("打开命令面板", "视图", "Ctrl+K"),
            Cmd("保存", "文件", "Ctrl+S"),
        });

        Assert.AreEqual(4, vm.AllCommands.Count);
        Assert.AreEqual(4, vm.Results.Count, "空搜索应显示全部命令。");

        vm.SearchText = "git";
        Assert.AreEqual(1, vm.Results.Count);
        Assert.AreEqual("Git 拉取", vm.Results[0].Title, "标题匹配且忽略大小写。");

        vm.SearchText = "GIT";
        Assert.AreEqual(1, vm.Results.Count, "搜索应忽略大小写。");

        vm.SearchText = "视图";
        Assert.AreEqual(1, vm.Results.Count);
        Assert.AreEqual("打开命令面板", vm.Results[0].Title, "应能按分类过滤。");

        vm.SearchText = "运行";
        Assert.AreEqual(1, vm.Results.Count);
        Assert.AreEqual("构建", vm.Results[0].Title, "应能按分类过滤中文分类。");

        vm.SearchText = "ctrl+shift+g";
        Assert.AreEqual(1, vm.Results.Count);
        Assert.AreEqual("Git 拉取", vm.Results[0].Title, "应能按快捷键过滤且忽略大小写。");

        vm.SearchText = "f5";
        Assert.AreEqual(1, vm.Results.Count);
        Assert.AreEqual("构建", vm.Results[0].Title, "快捷键过滤应忽略大小写。");

        vm.SearchText = "  ";
        Assert.AreEqual(4, vm.Results.Count, "仅空白的搜索按空搜索处理。");

        vm.SearchText = "no-such-command";
        Assert.AreEqual(0, vm.Results.Count);
        Assert.IsTrue(vm.IsEmpty);
        Assert.IsFalse(vm.HasResults);
        Assert.IsNull(vm.SelectedCommand, "结果为空时不应保留选中项。");
    }

    [TestMethod]
    public void EmptySearch_SortsByCategoryThenTitle()
    {
        var vm = new CommandPaletteViewModel(new[]
        {
            Cmd("Bravo", "Zeta", ""),
            Cmd("Alpha", "Zeta", ""),
            Cmd("Charlie", "Alpha", ""),
            Cmd("Build", "Alpha", ""),
        });

        CollectionAssert.AreEqual(
            new[] { "Build", "Charlie", "Alpha", "Bravo" },
            vm.Results.Select(command => command.Title).ToArray(),
            "空搜索应稳定地按分类、再按标题排序。");
    }

    // ── 视图模型：选择 / 执行 ───────────────────────────────────────────────

    [TestMethod]
    public void MoveSelection_ClampsAtBothEnds_AndResetsWhenEmpty()
    {
        var vm = new CommandPaletteViewModel(new[]
        {
            Cmd("Alpha", "A", ""),
            Cmd("Bravo", "B", ""),
            Cmd("Charlie", "C", ""),
        });

        Assert.AreSame(vm.Results[0], vm.SelectedCommand, "打开时应选中首项。");

        vm.MoveSelection(-1);
        Assert.AreSame(vm.Results[0], vm.SelectedCommand, "向上越过首项时不应越界。");

        vm.MoveSelection(1);
        Assert.AreSame(vm.Results[1], vm.SelectedCommand);

        vm.MoveSelection(99);
        Assert.AreSame(vm.Results[2], vm.SelectedCommand, "向下越过末项时应停在末项。");

        vm.MoveSelection(1);
        Assert.AreSame(vm.Results[2], vm.SelectedCommand);

        vm.SearchText = "zzz";
        Assert.IsNull(vm.SelectedCommand);
        vm.MoveSelection(1);
        Assert.IsNull(vm.SelectedCommand, "空结果时移动选择不应产生选中项。");
    }

    [TestMethod]
    public void ExecuteSelected_RunsCommand_AndRaisesCloseRequested()
    {
        var command = new RecordingCommand();
        var vm = new CommandPaletteViewModel(new[] { Cmd("Alpha", "A", "", command) });
        var closeRequests = 0;
        vm.CloseRequested += (_, _) => closeRequests++;

        Assert.IsTrue(vm.ExecuteSelected(), "可执行命令应执行成功。");
        Assert.AreEqual(1, command.Executions);
        Assert.AreEqual(1, closeRequests, "执行成功后应触发一次关闭请求。");
    }

    [TestMethod]
    public void DisabledCommand_IsVisibleButNotExecutable()
    {
        var command = new RecordingCommand(canExecute: false);
        var vm = new CommandPaletteViewModel(new[] { Cmd("危险操作", "编辑", "Ctrl+Delete", command) });
        var closeRequests = 0;
        vm.CloseRequested += (_, _) => closeRequests++;

        Assert.AreEqual(1, vm.Results.Count, "不可执行的命令仍应可见（置灰）。");
        Assert.IsFalse(vm.Results[0].CanExecute);

        Assert.IsFalse(vm.ExecuteSelected(), "不可执行的命令不应执行。");
        Assert.AreEqual(0, command.Executions);
        Assert.AreEqual(0, closeRequests, "未执行时不应触发关闭请求。");
    }

    [TestMethod]
    public void CanExecute_SupportsFixedBoolAndLiveFunction()
    {
        var enabled = new RecordingCommand();
        var fixedEnabled = new PaletteCommand("Alpha", "A", "F1", enabled, true);
        var fixedDisabled = new PaletteCommand("Bravo", "B", "F2", new RecordingCommand(), false);

        Assert.IsTrue(fixedEnabled.CanExecute);
        Assert.IsFalse(fixedDisabled.CanExecute);

        var available = false;
        var dynamic = new PaletteCommand("Charlie", "C", "F3", new RecordingCommand(), () => available);
        Assert.IsFalse(dynamic.CanExecute);
        available = true;
        Assert.IsTrue(dynamic.CanExecute, "可执行函数应按当前状态实时求值。");

        var fromCommand = new PaletteCommand("Delta", "D", "F4", new RecordingCommand(canExecute: false));
        Assert.IsFalse(fromCommand.CanExecute, "未显式指定时应回退到 ICommand.CanExecute。");
    }

    // ── 命令面板窗口：真实渲染 / 键盘 / 焦点 ─────────────────────────────────

    [TestMethod]
    public void CommandPaletteWindow_RendersInjectedCommands_AndFocusesSearchBox()
    {
        RunOnSta(() =>
        {
            var window = new CommandPaletteWindow(new[]
            {
                Cmd("构建", "运行", "F5"),
                Cmd("Git 拉取", "Git", "Ctrl+Shift+G"),
                Cmd("保存", "文件", "Ctrl+S"),
            });

            try
            {
                window.Show();
                window.UpdateLayout();
                Pump(window);

                Assert.AreEqual("命令面板", window.Title);
                Assert.IsNotNull(window.Icon, "命令面板应使用统一的窗口图标。");
                Assert.AreEqual(WindowStyle.None, window.WindowStyle, "命令面板应使用自绘标题栏。");
                Assert.IsTrue(Descendants(window).OfType<RepoForge.Controls.WindowTitleBar>().Any(),
                    "命令面板应渲染公共标题栏。");
                Assert.AreSame(window.ViewModel, window.DataContext);

                Assert.AreEqual(3, window.ResultsList.Items.Count,
                    "结果列表应渲染注入的全部命令。");
                Assert.AreEqual(Visibility.Collapsed, window.EmptyHintText.Visibility,
                    "有结果时空结果提示应隐藏。");

                Assert.IsTrue(window.SearchBox.IsKeyboardFocusWithin || window.SearchBox.IsFocused,
                    "命令面板打开后应聚焦搜索框，用户可直接输入过滤。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    [TestMethod]
    public void CommandPaletteWindow_EmptySearchResult_ShowsHint()
    {
        RunOnSta(() =>
        {
            var window = new CommandPaletteWindow(new[]
            {
                Cmd("构建", "运行", "F5"),
                Cmd("保存", "文件", "Ctrl+S"),
            });

            try
            {
                window.Show();
                window.UpdateLayout();

                window.ViewModel.SearchText = "no-such-command";
                window.UpdateLayout();

                Assert.AreEqual(0, window.ResultsList.Items.Count, "搜索无匹配时列表应为空。");
                Assert.AreEqual(Visibility.Visible, window.EmptyHintText.Visibility,
                    "搜索无匹配时应显示空结果提示。");
                Assert.AreEqual("没有匹配的命令", window.EmptyHintText.Text);
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    [TestMethod]
    public void CommandPaletteWindow_ArrowKeysMoveAndEnterExecutesThenCloses()
    {
        RunOnSta(() =>
        {
            var first = new RecordingCommand();
            var second = new RecordingCommand();
            var window = new CommandPaletteWindow(new[]
            {
                Cmd("Alpha", "A", "", first),
                Cmd("Bravo", "B", "", second),
            })
            {
                ShowActivated = false
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                var vm = window.ViewModel;
                Assert.AreSame(vm.Results[0], vm.SelectedCommand);

                RaiseKey(window, Key.Down);
                Assert.AreSame(vm.Results[1], vm.SelectedCommand, "↓ 应向下移动选择。");

                RaiseKey(window, Key.Down);
                Assert.AreSame(vm.Results[1], vm.SelectedCommand, "↓ 在末项不应越界。");

                RaiseKey(window, Key.Up);
                Assert.AreSame(vm.Results[0], vm.SelectedCommand, "↑ 应向上移动选择。");

                RaiseKey(window, Key.Enter);
                Pump(window);

                Assert.AreEqual(1, first.Executions, "Enter 应执行当前选中命令。");
                Assert.AreEqual(0, second.Executions);
                Assert.IsFalse(window.IsVisible, "执行后应通过 CloseRequested 关闭窗口。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    [TestMethod]
    public void CommandPaletteWindow_EnterOnDisabledCommand_DoesNotExecuteOrClose()
    {
        RunOnSta(() =>
        {
            var command = new RecordingCommand(canExecute: false);
            var window = new CommandPaletteWindow(new[] { Cmd("危险操作", "编辑", "Ctrl+Delete", command) })
            {
                ShowActivated = false
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.IsFalse(window.ViewModel.SelectedCommand!.CanExecute);

                RaiseKey(window, Key.Enter);
                Pump(window);

                Assert.AreEqual(0, command.Executions, "不可执行的命令按 Enter 也不应执行。");
                Assert.IsTrue(window.IsVisible, "未执行命令时窗口应保持打开。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    [TestMethod]
    public void CommandPaletteWindow_EscapeClosesWithoutExecuting()
    {
        RunOnSta(() =>
        {
            var command = new RecordingCommand();
            var window = new CommandPaletteWindow(new[] { Cmd("Alpha", "A", "", command) })
            {
                ShowActivated = false
            };

            try
            {
                window.Show();
                window.UpdateLayout();

                RaiseKey(window, Key.Escape);
                Pump(window);

                Assert.AreEqual(0, command.Executions, "Esc 不应执行命令。");
                Assert.IsFalse(window.IsVisible, "Esc 应关闭命令面板。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    [TestMethod]
    public void CommandPaletteWindow_DoubleClickHitTest_ExecutesRow()
    {
        RunOnSta(() =>
        {
            var command = new RecordingCommand();
            var window = new CommandPaletteWindow(new[] { Cmd("Alpha", "A", "", command) })
            {
                ShowActivated = false
            };

            try
            {
                window.Show();
                window.UpdateLayout();

                var item = window.ResultsList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
                Assert.IsNotNull(item, "结果容器应已生成，双击命中测试才能落在真实行上。");

                // 直接点击列表空白处不应执行命令。
                Assert.IsFalse(window.TryExecuteCommandAt(window.ResultsList),
                    "命中列表空白处不应执行任何命令。");

                Assert.IsTrue(window.TryExecuteCommandAt(item), "双击命中命令行时应执行该命令。");
                Pump(window);

                Assert.AreEqual(1, command.Executions, "双击命令行应执行该命令。");
                Assert.IsFalse(window.IsVisible, "双击执行后应关闭窗口。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    // ── 快捷键帮助窗口 ──────────────────────────────────────────────────────

    [TestMethod]
    public void ShortcutHelpWindow_GroupsByCategory_AndRendersReadOnlyList()
    {
        RunOnSta(() =>
        {
            var window = new ShortcutHelpWindow(new[]
            {
                Cmd("构建", "运行", "F5"),
                Cmd("Git 拉取", "Git", "Ctrl+Shift+G"),
                Cmd("Git 获取", "Git", "Ctrl+Shift+F"),
                Cmd("无快捷键命令", "其他", ""),
            });

            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual("快捷键帮助", window.Title);
                Assert.IsNotNull(window.Icon);
                Assert.IsTrue(Descendants(window).OfType<RepoForge.Controls.WindowTitleBar>().Any(),
                    "快捷键帮助应使用公共窗口壳。");

                Assert.AreEqual(2, window.Groups.Count, "只应按配置了 Gesture 的命令分组。");
                var gitGroup = window.Groups.Single(group => group.Name == "Git");
                Assert.AreEqual(2, gitGroup.Commands.Count, "Git 分类下应有两个快捷键。");
                CollectionAssert.AreEqual(
                    new[] { "Git 拉取", "Git 获取" },
                    gitGroup.Commands.Select(command => command.Title).ToArray(),
                    "同一分类内应按标题排序。");

                Assert.AreEqual(2, window.GroupsList.Items.Count, "分组列表应渲染两组。");
                Assert.AreEqual(Visibility.Collapsed, window.EmptyHintText.Visibility);

                // 只读：帮助窗口不应出现任何可编辑文本框。
                Assert.AreEqual(0, Descendants(window).OfType<TextBox>().Count(),
                    "快捷键帮助应是只读的，不应包含 TextBox。");

                RaiseKey(window, Key.Escape);
                Pump(window);
                Assert.IsFalse(window.IsVisible, "Esc 应关闭快捷键帮助。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    [TestMethod]
    public void ShortcutHelpWindow_WithoutGestures_ShowsEmptyHint()
    {
        RunOnSta(() =>
        {
            var window = new ShortcutHelpWindow(new[]
            {
                Cmd("无快捷键命令", "其他", ""),
            });

            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual(0, window.Groups.Count);
                Assert.AreEqual(0, window.GroupsList.Items.Count);
                Assert.AreEqual(Visibility.Visible, window.EmptyHintText.Visibility,
                    "没有任何快捷键时应显示空提示。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }
}
