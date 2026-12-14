using System.Threading;
using System.Windows;
using System.Windows.Shell;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// <see cref="TaskbarProgressService"/> 的契约：挂接幂等、运行状态映射（Indeterminate / Normal / None）、
/// <see cref="TaskbarProgressService.Dispose"/> 后恢复 None、未挂接与跨线程调用安全，
/// 以及多个真实窗口之间不共享 <see cref="TaskbarItemInfo"/>。
/// </summary>
[TestClass]
public class TaskbarProgressServiceTests
{
    private const int DefaultTimeoutSeconds = 60;

    // ── 基础设施 ────────────────────────────────────────────────────────────

    /// <summary>在独立 STA 线程上执行窗口操作（WPF 控件必须 STA），并回抛断言/渲染异常。</summary>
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
            $"任务栏进度测试未在 {timeoutSeconds}s 内完成——疑似死锁或 UI 线程被阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    /// <summary>创建一个真实显示的窗口，让任务栏按钮真正存在。</summary>
    private static Window ShowWindow(string title = "TaskbarProgressTest")
    {
        var window = new Window
        {
            Title = title,
            Width = 240,
            Height = 160,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 40,
            Top = 40
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static void CloseWindow(Window window)
    {
        try
        {
            if (window.IsLoaded)
                window.Close();
        }
        catch
        {
            // 清理失败不影响断言结论
        }
    }

    private static void RunOnBackgroundThread(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.MTA);
        thread.IsBackground = true;
        thread.Start();

        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(10)),
            "跨线程调用不应阻塞调用线程等待窗口线程。");
        Assert.IsNull(error, error?.ToString());
    }

    // ── 挂接 / 解绑 ─────────────────────────────────────────────────────────

    [TestMethod]
    public void Attach_CreatesTaskbarItemInfo_AndReportsAttached()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var service = new TaskbarProgressService();
            try
            {
                Assert.IsFalse(service.IsAttached, "新建服务不应处于挂接状态。");
                Assert.IsNull(window.TaskbarItemInfo, "测试窗口初始不应有 TaskbarItemInfo。");

                service.Attach(window);

                Assert.IsTrue(service.IsAttached);
                Assert.IsNotNull(window.TaskbarItemInfo, "Attach 后窗口应拥有 TaskbarItemInfo。");
                Assert.AreEqual(TaskbarItemProgressState.None, window.TaskbarItemInfo!.ProgressState,
                    "刚挂接时进度状态应为 None。");
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    [TestMethod]
    public void Attach_ReusesExistingTaskbarItemInfo_WithoutReplacingIt()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var existing = new TaskbarItemInfo
            {
                ProgressState = TaskbarItemProgressState.Normal,
                ProgressValue = 0.25
            };
            window.TaskbarItemInfo = existing;
            var service = new TaskbarProgressService();
            try
            {
                service.Attach(window);

                Assert.AreSame(existing, window.TaskbarItemInfo,
                    "窗口已有 TaskbarItemInfo 时必须复用，不能替换成新对象。");
                Assert.AreEqual(0.25, existing.ProgressValue,
                    "挂接本身不应改写窗口已有的进度值。");

                service.Detach();
                Assert.AreEqual(TaskbarItemProgressState.None, existing.ProgressState,
                    "Detach 应把复用对象恢复为 None。");
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    [TestMethod]
    public void RepeatedAttach_IsIdempotent_AndKeepsSameTaskbarItemInfo()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var service = new TaskbarProgressService();
            try
            {
                service.Attach(window);
                var info = window.TaskbarItemInfo;
                Assert.IsNotNull(info);

                service.Attach(window);
                service.Attach(window);

                Assert.IsTrue(service.IsAttached);
                Assert.AreSame(info, window.TaskbarItemInfo,
                    "重复 Attach 同一窗口不应替换已存在的 TaskbarItemInfo。");

                service.SetRunning(true);
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate, info!.ProgressState,
                    "重复挂接后 SetRunning 仍应作用于同一个任务栏对象。");
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    [TestMethod]
    public void Attach_AfterDetach_ReattachesAndReusesWindowObject()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var service = new TaskbarProgressService();
            try
            {
                service.Attach(window);
                var info = window.TaskbarItemInfo;

                service.Detach();
                Assert.IsFalse(service.IsAttached);
                service.SetRunning(true);   // 未挂接：安全空操作
                Assert.AreEqual(TaskbarItemProgressState.None, info!.ProgressState,
                    "解绑后的状态更新不应再作用于窗口。");

                service.Attach(window);
                Assert.IsTrue(service.IsAttached);
                Assert.AreSame(info, window.TaskbarItemInfo,
                    "重新挂接应复用窗口上保留的 TaskbarItemInfo。");

                service.SetRunning(true);
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate, info.ProgressState);
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    [TestMethod]
    public void Attach_ToAnotherWindow_MovesAttachmentAndRestoresPreviousWindow()
    {
        RunOnSta(() =>
        {
            var first = ShowWindow("First");
            var second = ShowWindow("Second");
            var service = new TaskbarProgressService();
            try
            {
                service.Attach(first);
                var firstInfo = first.TaskbarItemInfo!;
                service.SetRunning(true);
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate, firstInfo.ProgressState);

                service.Attach(second);

                Assert.IsTrue(service.IsAttached);
                Assert.AreEqual(TaskbarItemProgressState.None, firstInfo.ProgressState,
                    "换绑到新窗口时，旧窗口的进度应恢复为 None。");
                Assert.IsNotNull(second.TaskbarItemInfo);
                Assert.AreNotSame(firstInfo, second.TaskbarItemInfo,
                    "两个窗口不应共享同一个 TaskbarItemInfo。");

                service.SetRunning(true);
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate, second.TaskbarItemInfo!.ProgressState);
                Assert.AreEqual(TaskbarItemProgressState.None, firstInfo.ProgressState,
                    "新窗口的进度不应回写到旧窗口。");
            }
            finally
            {
                service.Dispose();
                CloseWindow(first);
                CloseWindow(second);
            }
        });
    }

    [TestMethod]
    public void Attach_NullWindow_Throws()
    {
        var service = new TaskbarProgressService();
        try
        {
            Assert.ThrowsException<ArgumentNullException>(() => service.Attach(null!));
            Assert.IsFalse(service.IsAttached);
        }
        finally
        {
            service.Dispose();
        }
    }

    // ── 状态映射 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void SetRunning_TogglesIndeterminateAndNone()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var service = new TaskbarProgressService();
            try
            {
                service.Attach(window);
                var info = window.TaskbarItemInfo!;

                service.SetRunning(true);
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate, info.ProgressState);

                service.SetRunning(false);
                Assert.AreEqual(TaskbarItemProgressState.None, info.ProgressState);
                Assert.AreEqual(0d, info.ProgressValue);

                service.SetRunning(false);   // 重复清除：幂等
                Assert.AreEqual(TaskbarItemProgressState.None, info.ProgressState);
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    [TestMethod]
    public void SetErrorAndSetCompleted_UseDistinctTaskbarStates()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var service = new TaskbarProgressService();
            try
            {
                service.Attach(window);
                var info = window.TaskbarItemInfo!;

                service.SetError();
                Assert.AreEqual(TaskbarItemProgressState.Error, info.ProgressState,
                    "SetError 应使用 Error 状态。");
                Assert.AreEqual(1d, info.ProgressValue, "SetError 应显示满格红色进度条。");

                service.SetCompleted();
                Assert.AreEqual(TaskbarItemProgressState.Normal, info.ProgressState,
                    "SetCompleted 应使用 Normal 状态。");
                Assert.AreEqual(1d, info.ProgressValue, "SetCompleted 应显示满格进度条。");

                service.SetRunning(false);
                Assert.AreEqual(TaskbarItemProgressState.None, info.ProgressState,
                    "SetRunning(false) 应清除完成标记。");
                Assert.AreEqual(0d, info.ProgressValue);
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    // ── 清理 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void Detach_RestoresNone_AndIsIdempotent()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var service = new TaskbarProgressService();
            try
            {
                service.Attach(window);
                var info = window.TaskbarItemInfo!;
                service.SetCompleted();

                service.Detach();

                Assert.IsFalse(service.IsAttached);
                Assert.AreEqual(TaskbarItemProgressState.None, info.ProgressState,
                    "Detach 后任务栏状态应恢复为 None。");
                Assert.AreEqual(0d, info.ProgressValue);
                Assert.IsNotNull(window.TaskbarItemInfo,
                    "Detach 只恢复状态，不移除窗口上的 TaskbarItemInfo（便于再次挂接复用）。");

                service.Detach();             // 重复：不抛
                service.SetRunning(false);    // 未挂接：不抛
                Assert.IsFalse(service.IsAttached);
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    [TestMethod]
    public void Dispose_RestoresNone_AndRepeatedDisposeIsSafe()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var service = new TaskbarProgressService();
            try
            {
                service.Attach(window);
                var info = window.TaskbarItemInfo!;
                service.SetError();
                Assert.AreEqual(TaskbarItemProgressState.Error, info.ProgressState);

                service.Dispose();
                Assert.IsFalse(service.IsAttached);
                Assert.AreEqual(TaskbarItemProgressState.None, info.ProgressState,
                    "Dispose 后任务栏状态应恢复为 None。");

                service.Dispose();   // 重复：不抛
                service.Dispose();
                Assert.IsFalse(service.IsAttached);
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    [TestMethod]
    public void Unattached_Calls_AreSafeNoOps()
    {
        var service = new TaskbarProgressService();
        try
        {
            Assert.IsFalse(service.IsAttached);

            service.SetRunning(true);
            service.SetRunning(false);
            service.SetError();
            service.SetCompleted();
            service.Detach();
            service.Dispose();
            service.Dispose();

            Assert.IsFalse(service.IsAttached);
        }
        finally
        {
            service.Dispose();
        }
    }

    // ── 跨线程 ──────────────────────────────────────────────────────────────

    [TestMethod]
    public void CrossThreadCalls_DoNotThrowOrBlock()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var service = new TaskbarProgressService();
            try
            {
                service.Attach(window);
                var info = window.TaskbarItemInfo!;

                RunOnBackgroundThread(() =>
                {
                    service.SetRunning(true);
                    service.SetError();
                    service.SetCompleted();
                    service.SetRunning(false);
                });

                // 跨线程更新被安全接受（可能排队），服务仍保持挂接。
                Assert.IsTrue(service.IsAttached);

                RunOnBackgroundThread(service.Detach);
                Assert.IsFalse(service.IsAttached, "跨线程 Detach 应立刻解除挂接。");

                service.SetRunning(true);
                Assert.AreEqual(TaskbarItemProgressState.None, info.ProgressState,
                    "解绑后的调用不应再修改任务栏状态。");
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    [TestMethod]
    public void Attach_FromBackgroundThread_DoesNotThrowOrAttach()
    {
        RunOnSta(() =>
        {
            var window = ShowWindow();
            var service = new TaskbarProgressService();
            try
            {
                RunOnBackgroundThread(() => service.Attach(window));

                Assert.IsFalse(service.IsAttached,
                    "窗口对象有线程亲和性，跨线程 Attach 应被安全忽略。");
                Assert.IsNull(window.TaskbarItemInfo);

                // 回到窗口线程后仍可正常挂接。
                service.Attach(window);
                Assert.IsTrue(service.IsAttached);
            }
            finally
            {
                service.Dispose();
                CloseWindow(window);
            }
        });
    }

    // ── 多窗口隔离 ──────────────────────────────────────────────────────────

    [TestMethod]
    public void TwoRealWindows_DoNotShareOrPolluteTaskbarItems()
    {
        RunOnSta(() =>
        {
            var first = ShowWindow("First");
            var second = ShowWindow("Second");
            var firstService = new TaskbarProgressService();
            var secondService = new TaskbarProgressService();
            try
            {
                firstService.Attach(first);
                secondService.Attach(second);

                Assert.IsNotNull(first.TaskbarItemInfo);
                Assert.IsNotNull(second.TaskbarItemInfo);
                Assert.AreNotSame(first.TaskbarItemInfo, second.TaskbarItemInfo,
                    "每个窗口必须拥有自己的 TaskbarItemInfo。");

                firstService.SetRunning(true);
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate, first.TaskbarItemInfo!.ProgressState);
                Assert.AreEqual(TaskbarItemProgressState.None, second.TaskbarItemInfo!.ProgressState,
                    "一个窗口的进度不应污染另一个窗口。");

                firstService.Dispose();
                Assert.AreEqual(TaskbarItemProgressState.None, first.TaskbarItemInfo!.ProgressState);
                Assert.AreEqual(TaskbarItemProgressState.None, second.TaskbarItemInfo!.ProgressState,
                    "释放第一个窗口的服务不应影响第二个窗口。");

                secondService.SetRunning(true);
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate, second.TaskbarItemInfo!.ProgressState);
            }
            finally
            {
                firstService.Dispose();
                secondService.Dispose();
                CloseWindow(first);
                CloseWindow(second);
            }
        });
    }
}
