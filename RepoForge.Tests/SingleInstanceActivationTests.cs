using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// 单实例激活回归：命名管道服务端/客户端协作、快速失败、释放后复用、监听循环的健壮性，
/// 以及 App 启动路径的两条分支（第一实例监听、第二实例先激活后提示）。
/// 管道名称全部用 guid 生成，避免碰到真实运行的 RepoForge 或并行测试。
/// </summary>
[TestClass]
public class SingleInstanceActivationTests
{
    /// <summary>管道与事件等待上限；本地管道正常在毫秒级完成。</summary>
    private const int TimeoutMilliseconds = 3000;

    private static string UniquePipeName() => $"RepoForge.Tests.Activate.{Guid.NewGuid():N}";

    private static void WaitUntil(Func<bool> condition, string message, int timeoutMilliseconds = TimeoutMilliseconds)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (condition()) return;
            Thread.Sleep(10);
        }

        Assert.Fail(message);
    }

    /// <summary>
    /// 服务端是异步启动的：Start() 返回时管道可能还没建好，一次连接失败不代表服务不可用。
    /// 测试里在限定时间内重试，既覆盖真实握手，又避免把启动竞态误判成功能失败。
    /// </summary>
    private static bool TryActivateUntilConnected(string pipeName, int timeoutMilliseconds = TimeoutMilliseconds)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (SingleInstanceActivationClient.TryActivate(pipeName, connectTimeoutMilliseconds: 200))
                return true;
            Thread.Sleep(20);
        }

        return false;
    }

    [TestMethod]
    public void Server_InvokesCallback_AndClientReturnsTrue()
    {
        var pipeName = UniquePipeName();
        using var activated = new ManualResetEventSlim();
        var calls = 0;
        using var server = new SingleInstanceActivationServer(pipeName, () =>
        {
            Interlocked.Increment(ref calls);
            activated.Set();
        });

        server.Start();

        Assert.IsTrue(TryActivateUntilConnected(pipeName), "客户端应能连接正在监听的激活服务。");
        Assert.IsTrue(activated.Wait(TimeoutMilliseconds), "服务端收到 ACTIVATE 后应回调。");
        Assert.AreEqual(1, Volatile.Read(ref calls), "一次激活请求应只触发一次回调。");
    }

    [TestMethod]
    public void Client_WithoutServer_ReturnsFalseQuickly()
    {
        var pipeName = UniquePipeName();
        var stopwatch = Stopwatch.StartNew();

        var activated = SingleInstanceActivationClient.TryActivate(
            pipeName,
            connectTimeoutMilliseconds: SingleInstanceActivationClient.DefaultConnectTimeoutMilliseconds);

        stopwatch.Stop();

        Assert.IsFalse(activated, "没有服务端时客户端必须返回 false（由调用方回退到提示）。");
        Assert.IsTrue(stopwatch.ElapsedMilliseconds < 2000,
            $"无服务端时客户端应快速返回，实际耗时 {stopwatch.ElapsedMilliseconds}ms。");
    }

    [TestMethod]
    public void Server_AfterDispose_ReleasesPipe_AndCanListenAgain()
    {
        var pipeName = UniquePipeName();

        var first = new SingleInstanceActivationServer(pipeName, () => { });
        first.Start();
        WaitUntil(() => first.IsListening, "第一轮服务端应开始监听。");

        first.Dispose();
        first.Dispose(); // 幂等：重复 Dispose 不应抛异常

        Assert.IsFalse(first.IsListening, "Dispose 后服务端不应再处于监听状态。");

        using var activated = new ManualResetEventSlim();
        using var second = new SingleInstanceActivationServer(pipeName, activated.Set);
        second.Start();

        Assert.IsTrue(TryActivateUntilConnected(pipeName), "释放后同名管道应能重新监听并接受连接。");
        Assert.IsTrue(activated.Wait(TimeoutMilliseconds), "重新监听的服务端应收到激活请求。");
    }

    [TestMethod]
    public void Server_KeepsListening_AfterEachClientDisconnects()
    {
        var pipeName = UniquePipeName();
        var calls = 0;
        using var secondActivation = new ManualResetEventSlim();
        using var server = new SingleInstanceActivationServer(pipeName, () =>
        {
            if (Interlocked.Increment(ref calls) == 2)
                secondActivation.Set();
        });

        server.Start();

        Assert.IsTrue(TryActivateUntilConnected(pipeName), "第一次激活应成功。");
        WaitUntil(() => Volatile.Read(ref calls) == 1, "服务端应先处理第一次激活。");

        Assert.IsTrue(TryActivateUntilConnected(pipeName), "管道断开后服务端应继续监听下一次激活。");
        Assert.IsTrue(secondActivation.Wait(TimeoutMilliseconds), "服务端应收到第二次激活。");
        Assert.AreEqual(2, Volatile.Read(ref calls), "两次激活应各触发一次回调。");
    }

    [TestMethod]
    public void Server_CallbackException_DoesNotStopListening()
    {
        var pipeName = UniquePipeName();
        var calls = 0;
        using var secondActivation = new ManualResetEventSlim();
        using var server = new SingleInstanceActivationServer(pipeName, () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                throw new InvalidOperationException("模拟激活回调异常");

            secondActivation.Set();
        });

        server.Start();

        Assert.IsTrue(TryActivateUntilConnected(pipeName), "第一次激活应成功。");
        WaitUntil(() => Volatile.Read(ref calls) == 1, "第一次回调应已抛出异常并被服务端吞掉。");

        Assert.IsTrue(TryActivateUntilConnected(pipeName), "回调异常后服务端仍应接受下一次激活。");
        Assert.IsTrue(secondActivation.Wait(TimeoutMilliseconds), "第二次激活仍应触发回调。");
    }

    [TestMethod]
    public void AppStartup_SecondInstance_TriesActivationBeforeFallingBackToPrompt()
    {
        var appCode = ReadAppCode();

        var activationTry = appCode.IndexOf(
            "SingleInstanceActivationClient.TryActivate", StringComparison.Ordinal);
        var activationGate = appCode.IndexOf(
            "if (!TryActivateRunningInstance())", StringComparison.Ordinal);
        var notification = appCode.IndexOf("NotifyAlreadyRunning();", StringComparison.Ordinal);
        var shutdown = appCode.IndexOf("Shutdown(0);", StringComparison.Ordinal);

        Assert.IsTrue(activationTry >= 0, "第二实例应先尝试激活已有窗口。");
        Assert.IsTrue(activationGate >= 0, "第二实例应在 if (!TryActivateRunningInstance()) 里判断激活结果。");
        Assert.IsTrue(notification > activationGate, "只有在激活失败之后才应显示「已在运行」提示。");
        Assert.IsTrue(shutdown > notification, "第二实例提示后应以 0 退出。");
        Assert.IsTrue(
            Regex.IsMatch(appCode, @"if \(!TryActivateRunningInstance\(\)\)[\s\S]{0,200}?NotifyAlreadyRunning\(\)"),
            "激活失败必须作为提示的前提条件（if (!TryActivateRunningInstance()) NotifyAlreadyRunning()）。");
    }

    [TestMethod]
    public void AppStartup_FirstInstance_StartsActivationServerAfterShow_AndDisposesOnExit()
    {
        var appCode = ReadAppCode();

        var show = appCode.IndexOf("window.Show();", StringComparison.Ordinal);
        var startServer = appCode.IndexOf("StartActivationServer(window);", StringComparison.Ordinal);

        Assert.IsTrue(show >= 0, "第一实例应显式 Show 主窗口。");
        Assert.IsTrue(startServer > show, "激活监听应在主窗口 Show 之后启动，避免激活请求落空。");
        Assert.IsTrue(appCode.Contains("_activationServer?.Dispose();", StringComparison.Ordinal),
            "OnExit 应释放激活监听。");

        // 前置逻辑必须完整：Show / 还原 / 激活 / Win32 抢前台，缺一不可。
        StringAssert.Contains(appCode, "if (!window.IsVisible)", "窗口被隐藏时应先 Show。");
        StringAssert.Contains(appCode, "window.WindowState = WindowState.Normal", "最小化窗口应还原为 Normal。");
        StringAssert.Contains(appCode, "window.Activate()", "应先把窗口激活到 WPF 前台。");
        StringAssert.Contains(appCode, "SetForegroundWindow(handle)", "WPF Activate 之后还需 Win32 抢前台。");
        StringAssert.Contains(appCode, "dispatcher.BeginInvoke", "监听回调应切回 UI 线程，避免跨线程操作窗口。");

        // 退出顺序：先停监听，再释放单实例锁，避免新实例拿到锁时旧监听仍占着管道。
        var exit = appCode.IndexOf("protected override void OnExit", StringComparison.Ordinal);
        Assert.IsTrue(exit >= 0, "App 应重写 OnExit 做清理。");
        var serverDispose = appCode.IndexOf("_activationServer?.Dispose();", exit, StringComparison.Ordinal);
        var guardDispose = appCode.IndexOf("_singleInstanceGuard?.Dispose();", exit, StringComparison.Ordinal);
        Assert.IsTrue(serverDispose > exit, "OnExit 应释放激活监听。");
        Assert.IsTrue(guardDispose > serverDispose, "应先关闭激活监听，再释放单实例 Guard。");
    }

    [TestMethod]
    public void DefaultPipeName_MatchesBetweenServerAndClient()
    {
        Assert.AreEqual(SingleInstanceActivationServer.DefaultPipeName, SingleInstanceActivationClient.DefaultPipeName);
        Assert.AreEqual(SingleInstanceActivationServer.ActivateMessage, SingleInstanceActivationClient.ActivateMessage);
        Assert.AreEqual("RepoForge.Activate", SingleInstanceActivationClient.DefaultPipeName);
        Assert.AreEqual("ACTIVATE", SingleInstanceActivationClient.ActivateMessage);
    }

    private static string ReadAppCode()
    {
        var root = RepoRoot();
        return File.ReadAllText(Path.Combine(root, "RepoForge", "App.xaml.cs"));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "RepoForge.slnx")))
            dir = dir.Parent;

        Assert.IsNotNull(dir, "找不到 RepoForge.slnx，无法定位仓库根目录。");
        return dir!.FullName;
    }
}
