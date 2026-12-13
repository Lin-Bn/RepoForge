using System.Diagnostics;
using System.IO;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// 退出兜底：登记的子进程必须能被统一终止，避免 msbuild/git/脚本成为孤儿。
/// </summary>
[TestClass]
public class ChildProcessRegistryTests
{
    private static Process StartSleeper()
    {
        var psi = new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        return Process.Start(psi)!;
    }

    private static void KillQuietly(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        finally { try { process.Dispose(); } catch { } }
    }

    [TestMethod]
    public void KillAll_TerminatesTrackedProcess()
    {
        var process = StartSleeper();
        try
        {
            ChildProcessRegistry.Track(process);
            Assert.IsFalse(process.HasExited, "测试用的 ping 进程应仍在运行。");

            var killed = ChildProcessRegistry.KillAll();

            Assert.IsTrue(killed >= 1, "至少应尝试终止刚登记的那个进程。");
            Assert.IsTrue(process.WaitForExit(5000), "KillAll 后进程应在 5 秒内退出。");
        }
        finally
        {
            KillQuietly(process);
        }
    }

    [TestMethod]
    public void Untrack_RemovesProcess_SoKillAllDoesNotTouchIt()
    {
        var process = StartSleeper();
        try
        {
            ChildProcessRegistry.Track(process);
            ChildProcessRegistry.Untrack(process);

            ChildProcessRegistry.KillAll();

            // 已解除登记的进程不应被 KillAll 终止
            Assert.IsFalse(process.HasExited, "Untrack 之后不应再被退出兜底杀掉。");
        }
        finally
        {
            KillQuietly(process);
        }
    }

    [TestMethod]
    public void Track_ExitedProcess_IsIgnored()
    {
        var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;

        try
        {
            process.WaitForExit(5000);
            ChildProcessRegistry.Track(process);

            ChildProcessRegistry.KillAll();   // 不应抛异常

            Assert.IsTrue(process.HasExited);
        }
        finally
        {
            KillQuietly(process);
        }
    }
}
