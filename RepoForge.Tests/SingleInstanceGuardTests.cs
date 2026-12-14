using System.IO;
using System.Text.RegularExpressions;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// 单实例保护回归：<see cref="SingleInstanceGuard"/> 的互斥 / 释放 / 名称隔离语义，
/// 以及启动路径守护（App.xaml 不再用 StartupUri，第二实例在创建主窗口前退出）。
/// 互斥量名称全部用 guid 生成，避免与真实运行中的 RepoForge 或并行测试互相污染。
/// </summary>
[TestClass]
public class SingleInstanceGuardTests
{
    private static string UniqueName() => $@"Local\RepoForge.Tests.{Guid.NewGuid():N}";

    [TestMethod]
    public void SecondGuardWithSameName_CannotAcquire_UntilFirstIsDisposed()
    {
        var name = UniqueName();
        using var first = new SingleInstanceGuard(name);
        Assert.IsTrue(first.TryAcquire(), "第一个 Guard 应能获取唯一所有权。");

        using var second = new SingleInstanceGuard(name);
        Assert.IsFalse(second.TryAcquire(), "同进程的第二个 Guard 不应再获取同名互斥量。");
        Assert.IsFalse(second.TryAcquire(),
            "重复 TryAcquire 仍应为 false —— 不能因同线程 Mutex 可重入而误报成功。");
        Assert.IsFalse(second.IsAcquired);

        first.Dispose();
        Assert.IsTrue(second.TryAcquire(), "第一个 Guard 释放后，第二个 Guard 应能获取。");
        Assert.IsTrue(second.IsAcquired);
    }

    [TestMethod]
    public void GuardsWithDifferentNames_AreIndependent()
    {
        using var a = new SingleInstanceGuard(UniqueName());
        using var b = new SingleInstanceGuard(UniqueName());
        Assert.AreNotEqual(a.Name, b.Name);

        Assert.IsTrue(a.TryAcquire());
        Assert.IsTrue(b.TryAcquire(), "不同名称是两个独立互斥量，互不影响。");
    }

    [TestMethod]
    public void TryAcquire_OnSameGuard_IsIdempotent()
    {
        using var guard = new SingleInstanceGuard(UniqueName());

        Assert.IsTrue(guard.TryAcquire());
        Assert.IsTrue(guard.TryAcquire());
        Assert.IsTrue(guard.TryAcquire(), "同一 Guard 重复获取应返回 true 且不重复占用。");
    }

    [TestMethod]
    public void Dispose_IsIdempotent_AndAllowsNextGuardToAcquire()
    {
        var name = UniqueName();
        var guard = new SingleInstanceGuard(name);
        Assert.IsTrue(guard.TryAcquire());

        guard.Dispose();
        guard.Dispose(); // 第二次 Dispose 不应抛异常

        using var next = new SingleInstanceGuard(name);
        Assert.IsTrue(next.TryAcquire(), "释放后新 Guard 应能重新获取同一名称。");
    }

    [TestMethod]
    public void TryAcquire_AfterDispose_ThrowsObjectDisposedException()
    {
        var guard = new SingleInstanceGuard(UniqueName());
        guard.TryAcquire();
        guard.Dispose();

        Assert.ThrowsException<ObjectDisposedException>(() => guard.TryAcquire(),
            "已释放的 Guard 不应再被复用；调用方应新建实例。");
    }

    [TestMethod]
    public void DefaultName_StaysInCurrentSessionNamespace()
    {
        Assert.AreEqual(@"Local\RepoForge.SingleInstance", SingleInstanceGuard.DefaultName);
        StringAssert.StartsWith(SingleInstanceGuard.DefaultName, @"Local\");
        Assert.IsFalse(SingleInstanceGuard.DefaultName.StartsWith(@"Global\", StringComparison.Ordinal),
            "不要用 Global\\：终端服务 / 受限账户下可能因权限不足而创建失败。");
    }

    [TestMethod]
    public void AppStartup_RemovesStartupUri_AndCreatesMainWindowOnlyAfterGuard()
    {
        var root = RepoRoot();

        var appXaml = File.ReadAllText(Path.Combine(root, "RepoForge", "App.xaml"));
        Assert.IsFalse(appXaml.Contains("StartupUri", StringComparison.Ordinal),
            "App.xaml 不应再用 StartupUri：否则第二个实例会先闪出主窗口再退出。");

        var appCode = File.ReadAllText(Path.Combine(root, "RepoForge", "App.xaml.cs"));
        StringAssert.Contains(appCode, "new SingleInstanceGuard()", "OnStartup 应创建单实例 Guard。");
        StringAssert.Contains(appCode, "TryAcquire()", "OnStartup 应先尝试获取单实例所有权。");
        StringAssert.Contains(appCode, "AppMessageBox.Show", "第二实例提示应使用统一 Fluent 对话框。");
        StringAssert.Contains(appCode, "Shutdown(0)", "第二实例应在提示后以 0 退出。");
        Assert.IsTrue(
            Regex.IsMatch(appCode, @"OnExit\(ExitEventArgs e\)[\s\S]{0,400}?Dispose\(\)"),
            "OnExit 应释放单实例 Guard（即释放命名互斥量）。");

        // 顺序即行为：先拦截第二实例，再创建主窗口，避免「闪一下主窗口」。
        var guardGate = appCode.IndexOf("if (!TryAcquireSingleInstance())", StringComparison.Ordinal);
        var createWindow = appCode.IndexOf("var window = new MainWindow();", StringComparison.Ordinal);
        Assert.IsTrue(guardGate >= 0,
            "OnStartup 应在创建主窗口前用 if (!TryAcquireSingleInstance()) 拦截第二实例。");
        Assert.IsTrue(createWindow > guardGate, "主窗口只能在获取单实例所有权之后创建。");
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
