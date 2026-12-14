using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// B3 可选系统通知：<see cref="RunNotificationService"/> 的开关 / 前台判定 / 文案 / 释放契约，
/// 主窗口订阅与设置抽屉开关，以及 <c>AppSettings.NotifyOnRunComplete</c> 的默认值和工作区持久化。
/// 全部测试使用假 sink（<see cref="FakeSink"/>），绝不创建真实托盘图标。
/// </summary>
[TestClass]
public class RunNotificationServiceTests
{
    // ── 文案与级别 ──────────────────────────────────────────────────────────

    [TestMethod]
    public void Notify_Succeeded_SendsInfoWithSuccessText()
    {
        var sink = new FakeSink();
        using var service = NewEnabledService(sink);

        var notified = service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Succeeded, SucceededCount: 2, FailedCount: 0, Cancelled: false));

        Assert.IsTrue(notified, "开启且窗口不在前台时应发出通知。");
        Assert.AreEqual(1, sink.Calls.Count);
        Assert.AreEqual("构建完成", sink.Calls[0].Title);
        Assert.AreEqual(RunNotificationLevel.Info, sink.Calls[0].Level, "成功使用信息级气泡。");
        StringAssert.Contains(sink.Calls[0].Message, "成功 2 个工程",
            "成功文案应带上成功计数。");
    }

    [TestMethod]
    public void Notify_Failed_SendsWarningWithFailureText()
    {
        var sink = new FakeSink();
        using var service = NewEnabledService(sink);

        var notified = service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Failed, SucceededCount: 1, FailedCount: 3, Cancelled: false));

        Assert.IsTrue(notified);
        Assert.AreEqual(1, sink.Calls.Count);
        Assert.AreEqual("构建失败", sink.Calls[0].Title);
        Assert.AreEqual(RunNotificationLevel.Warning, sink.Calls[0].Level, "失败使用警告级气泡。");
        StringAssert.Contains(sink.Calls[0].Message, "失败 3 个工程");
        StringAssert.Contains(sink.Calls[0].Message, "成功 1 个");
    }

    [TestMethod]
    public void Notify_Cancelled_SendsInfoWithCancelledText()
    {
        var sink = new FakeSink();
        using var service = NewEnabledService(sink);

        var notified = service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Cancelled, SucceededCount: 4, FailedCount: 0, Cancelled: true));

        Assert.IsTrue(notified);
        Assert.AreEqual(1, sink.Calls.Count);
        Assert.AreEqual("构建已取消", sink.Calls[0].Title);
        Assert.AreEqual(RunNotificationLevel.Info, sink.Calls[0].Level, "取消不是错误，使用信息级气泡。");
        StringAssert.Contains(sink.Calls[0].Message, "运行已取消");
        StringAssert.Contains(sink.Calls[0].Message, "完成 4 个");
    }

    [TestMethod]
    public void DefaultTexts_UseKindSpecificTitles()
    {
        Assert.AreEqual("Git 操作失败", RunNotificationService.BuildTitle(
            new RunFinishedResult(RunKind.Git, RunOutcome.Failed, 0, 1, false)));
        Assert.AreEqual("模板运行已取消", RunNotificationService.BuildTitle(
            new RunFinishedResult(RunKind.Template, RunOutcome.Cancelled, 1, 0, true)));
        Assert.AreEqual("模板运行完成", RunNotificationService.BuildTitle(
            new RunFinishedResult(RunKind.Template, RunOutcome.Succeeded, 1, 0, false)));
    }

    [TestMethod]
    public void Notify_CustomBuilders_AreUsed()
    {
        var sink = new FakeSink();
        using var service = new RunNotificationService(
            sink,
            isEnabled: () => true,
            shouldNotify: () => true,
            titleFactory: _ => "自定义标题",
            messageFactory: result => $"自定义 {result.Outcome}");

        Assert.IsTrue(service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Succeeded, 1, 0, false)));

        Assert.AreEqual("自定义标题", sink.Calls[0].Title);
        Assert.AreEqual("自定义 Succeeded", sink.Calls[0].Message);
    }

    // ── 开关 / 前台判定 ────────────────────────────────────────────────────

    [TestMethod]
    public void Notify_WhenDisabled_DoesNotCreateSinkOrNotify()
    {
        var sink = new FakeSink();
        var factoryCalls = 0;
        using var service = new RunNotificationService(
            () =>
            {
                factoryCalls++;
                return sink;
            },
            isEnabled: () => false,
            shouldNotify: () => true);

        var notified = service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Succeeded, 1, 0, false));

        Assert.IsFalse(notified, "通知关闭时不应通知。");
        Assert.AreEqual(0, sink.Calls.Count);
        Assert.AreEqual(0, factoryCalls, "通知关闭时不应创建托盘资源。");
        Assert.IsFalse(service.HasSink);
    }

    [TestMethod]
    public void Notify_WithNoInjectedFlags_DefaultsToOff()
    {
        var sink = new FakeSink();
        using var service = new RunNotificationService(sink);

        Assert.IsFalse(service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Succeeded, 1, 0, false)),
            "默认（未注入开关）必须视为关闭。");
        Assert.AreEqual(0, sink.Calls.Count);
        Assert.IsFalse(service.HasSink);
    }

    [TestMethod]
    public void Notify_WhenWindowIsActive_DoesNotCreateSinkOrNotify()
    {
        var sink = new FakeSink();
        var factoryCalls = 0;
        using var service = new RunNotificationService(
            () =>
            {
                factoryCalls++;
                return sink;
            },
            isEnabled: () => true,
            shouldNotify: () => false);   // 窗口在前台：不打扰

        Assert.IsFalse(service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Succeeded, 1, 0, false)));
        Assert.AreEqual(0, sink.Calls.Count);
        Assert.AreEqual(0, factoryCalls);
        Assert.IsFalse(service.HasSink);
    }

    [TestMethod]
    public void Notify_WhenWindowBecomesInactive_StartsNotifying()
    {
        var sink = new FakeSink();
        var inactiveOrMinimized = false;
        using var service = new RunNotificationService(
            sink, isEnabled: () => true, shouldNotify: () => inactiveOrMinimized);

        Assert.IsFalse(service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Succeeded, 1, 0, false)));
        Assert.AreEqual(0, sink.Calls.Count);

        inactiveOrMinimized = true;   // 窗口失焦 / 最小化
        Assert.IsTrue(service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Succeeded, 1, 0, false)));
        Assert.AreEqual(1, sink.Calls.Count);
    }

    // ── 健壮性 / 释放 ──────────────────────────────────────────────────────

    [TestMethod]
    public void Notify_WhenSinkThrows_DoesNotThrowAndRecordsError()
    {
        var sink = new FakeSink { ThrowOnNotify = true };
        using var service = NewEnabledService(sink);

        Assert.IsFalse(service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Failed, 0, 1, false)),
            "sink 异常不能把运行结束流程一起炸掉。");
        Assert.IsNotNull(service.LastError);
    }

    [TestMethod]
    public void Dispose_IsIdempotent_AndDisposesSinkOnce()
    {
        var sink = new FakeSink();
        var service = NewEnabledService(sink);
        Assert.IsTrue(service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Succeeded, 1, 0, false)));
        Assert.AreEqual(1, sink.Calls.Count);

        service.Dispose();
        service.Dispose();
        service.Dispose();

        Assert.IsTrue(service.IsDisposed);
        Assert.AreEqual(1, sink.DisposeCount, "sink 只应被释放一次。");
        Assert.IsFalse(service.Notify(new RunFinishedResult(
            RunKind.Build, RunOutcome.Succeeded, 1, 0, false)),
            "释放后不应再通知。");
        Assert.AreEqual(1, sink.Calls.Count);
    }

    // ── 设置持久化 ─────────────────────────────────────────────────────────

    [TestMethod]
    public void NotifyOnRunComplete_DefaultsFalse_AndPersistsPerWorkspace()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        try
        {
            using (var vm = new MainViewModel(new WorkspaceService(root, legacy)))
            {
                Assert.IsFalse(vm.NotifyOnRunComplete, "系统通知默认关闭。");

                vm.NotifyOnRunComplete = true;

                Assert.IsTrue(new ProjectConfigService(vm.CurrentWorkspace!.Directory)
                        .LoadSettings().NotifyOnRunComplete,
                    "开关应立即写入当前工作区的 settings.json。");
            }

            using (var vm = new MainViewModel(new WorkspaceService(root, legacy)))
            {
                Assert.IsTrue(vm.NotifyOnRunComplete, "重启后应从工作区设置恢复开关。");
                vm.NotifyOnRunComplete = false;
            }

            using (var vm = new MainViewModel(new WorkspaceService(root, legacy)))
                Assert.IsFalse(vm.NotifyOnRunComplete, "关闭后应持久化为 false。");
        }
        finally
        {
            Cleanup(root, legacy);
        }
    }

    // ── 主窗口接线 ─────────────────────────────────────────────────────────

    [TestMethod]
    public void MainWindow_SettingsDrawer_ShowsNotificationCheckBoxBoundToVm()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                var settings = window.FindName("SettingsToggle") as ToggleButton;
                Assert.IsNotNull(settings, "命令栏应有设置抽屉开关。");
                settings!.IsChecked = true;
                window.UpdateLayout();

                var box = Descendants(window).OfType<CheckBox>()
                    .FirstOrDefault(cb => cb.Content?.ToString() == "运行完成后系统通知");
                Assert.IsNotNull(box, "设置抽屉末尾应有「运行完成后系统通知」开关。");
                Assert.IsFalse(box!.IsChecked, "开关默认不勾选。");

                box.IsChecked = true;
                Assert.IsTrue(vm.NotifyOnRunComplete, "勾选后应回写 ViewModel 设置（并持久化）。");
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    [TestMethod]
    public void MainWindow_WhenEnabledAndInactive_NotifiesFakeSinkOnRunFinished()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                var sink = new FakeSink();
                window = new MainWindow(vm) { ShowActivated = false };
                window.RunNotificationSinkFactory = () => sink;   // 测试绝不创建真实托盘图标
                window.Show();
                window.UpdateLayout();

                // 默认关闭：跑完一次不应通知。
                vm.CompleteRunSummary(succeeded: 1, failed: 0, cancelled: false);
                Assert.AreEqual(0, sink.Calls.Count, "通知默认关闭时不应弹系统通知。");

                vm.NotifyOnRunComplete = true;
                window.WindowState = WindowState.Minimized;   // 最小化 = 不打扰
                vm.CompleteRunSummary(succeeded: 2, failed: 0, cancelled: false);

                Assert.AreEqual(1, sink.Calls.Count, "开启后窗口最小化时应弹一次系统通知。");
                Assert.AreEqual("构建完成", sink.Calls[0].Title);
                Assert.AreEqual(RunNotificationLevel.Info, sink.Calls[0].Level);
                StringAssert.Contains(sink.Calls[0].Message, "成功 2 个工程");

                // 失败：警告级；任务栏接线不受影响（仍由 MainWindow 自己处理）。
                vm.CompleteRunSummary(succeeded: 0, failed: 1, cancelled: false);
                Assert.AreEqual(2, sink.Calls.Count);
                Assert.AreEqual(RunNotificationLevel.Warning, sink.Calls[1].Level);
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    [TestMethod]
    public void MainWindow_WhenDisabled_DoesNotCreateSink()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                var sink = new FakeSink();
                var factoryCalls = 0;
                window = new MainWindow(vm) { ShowActivated = false };
                window.RunNotificationSinkFactory = () =>
                {
                    factoryCalls++;
                    return sink;
                };
                window.Show();
                window.UpdateLayout();

                vm.CompleteRunSummary(succeeded: 0, failed: 1, cancelled: false);

                Assert.AreEqual(0, factoryCalls, "通知关闭时不应创建任何 sink / 托盘资源。");
                Assert.AreEqual(0, sink.Calls.Count);
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    // ── 基础设施 ────────────────────────────────────────────────────────────

    private static RunNotificationService NewEnabledService(FakeSink sink) =>
        new(sink, isEnabled: () => true, shouldNotify: () => true);

    private sealed class FakeSink : IRunNotificationSink, IDisposable
    {
        public List<(string Title, string Message, RunNotificationLevel Level)> Calls { get; } = [];

        public int DisposeCount { get; private set; }

        public bool ThrowOnNotify { get; init; }

        public void Notify(string title, string message, RunNotificationLevel level)
        {
            if (ThrowOnNotify) throw new InvalidOperationException("sink 故意失败");
            Calls.Add((title, message, level));
        }

        public void Dispose() => DisposeCount++;
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "系统通知测试超时。");
        if (failure != null) throw new AssertFailedException(failure.ToString(), failure);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(params string[] dirs)
    {
        foreach (var dir in dirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }
}
