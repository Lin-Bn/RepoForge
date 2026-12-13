using System.Collections.Concurrent;
using System.Diagnostics;

namespace RepoForge.Services;

/// <summary>
/// 登记本进程启动的外部子进程（msbuild / git / 脚本），退出时可统一终止。
/// 正常完成时调用方必须 <see cref="Untrack"/>；这里只负责"兜底清理"，不接管生命周期。
/// </summary>
public static class ChildProcessRegistry
{
    private static readonly ConcurrentDictionary<int, Process> Tracked = new();

    public static int Count => Tracked.Count;

    /// <summary>登记一个刚启动的进程。已在字典里时忽略。</summary>
    public static void Track(Process process)
    {
        try
        {
            if (!process.HasExited) Tracked[process.Id] = process;
        }
        catch
        {
            // 进程可能已退出：无需登记
        }
    }

    /// <summary>进程正常结束/已被取消逻辑处理时调用。</summary>
    public static void Untrack(Process process)
    {
        try { Tracked.TryRemove(process.Id, out _); } catch { }
    }

    /// <summary>终止所有仍存活的登记进程（退出前的兜底）。返回实际尝试终止的数量。</summary>
    public static int KillAll()
    {
        var killed = 0;
        foreach (var (id, process) in Tracked)
        {
            try
            {
                if (process.HasExited) continue;

                // 脚本可能再拉子进程：能杀进程树就杀树
                try { process.Kill(entireProcessTree: true); }
                catch (NotSupportedException) { process.Kill(); }

                killed++;
            }
            catch
            {
                // 进程可能刚好退出/无权限：尽力而为
            }
            finally
            {
                Tracked.TryRemove(id, out _);
            }
        }

        return killed;
    }

}
