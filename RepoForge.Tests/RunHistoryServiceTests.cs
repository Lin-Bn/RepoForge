using System.Diagnostics;
using System.IO;
using System.Text.Json;
using RepoForge.Services;

namespace RepoForge.Tests;

/// <summary>
/// P2-3「运行历史：内存 + 防抖后台写」的契约测试。
/// 覆盖：Append 只改内存、Load 返回快照、Flush 提供确定性落盘、
/// 防抖循环最终写盘（且 Flush 之后能重新启动）、MaxEntries 截断、并发 Append 不丢不重。
/// 每个用例使用独立的 %TEMP%\repoforge-tests\&lt;guid&gt; 目录，不触碰真实的历史文件。
/// </summary>
[TestClass]
public class RunHistoryServiceTests
{
    /// <summary>
    /// 等待防抖落盘的上限。刻意不引用 400ms：产品只承诺「最终」写盘，
    /// 测试不能因为机器慢或线程池排队就失败。
    /// </summary>
    private const int DebounceTimeoutMilliseconds = 6000;

    private const int PollIntervalMilliseconds = 25;

    // ── 临时文件 ────────────────────────────────────────────────────────────

    /// <summary>新建 <c>%TEMP%\repoforge-tests\&lt;guid&gt;\run-history.json</c> 并返回其路径。</summary>
    private static string NewHistoryPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "run-history.json");
    }

    /// <summary>删除测试文件所在目录；清不掉不影响结论（后台写可能还持有句柄一瞬间）。</summary>
    private static void DeleteTempDirectoryOf(string filePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // 清理尽力而为：残留目录只是临时垃圾，不应遮住测试本身的结论。
        }
    }

    /// <summary>让可能还在跑的防抖循环落定，避免清理目录后它又把目录建回来。</summary>
    private static void TryFlushQuietly(RunHistoryService service)
    {
        try
        {
            service.Flush();
        }
        catch
        {
            // 清理阶段的异常不该遮住真正的失败原因。
        }
    }

    // ── 构造工具 ────────────────────────────────────────────────────────────

    private static RunHistoryEntry NewEntry(
        string operation,
        DateTime? startedAt = null,
        string elapsed = "00:00:01",
        string status = "成功",
        params string[] projectNames) => new()
    {
        Operation = operation,
        StartedAt = startedAt ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        Elapsed = elapsed,
        Status = status,
        ProjectNames = [.. projectNames]
    };

    // ── 读盘 / 等待：容忍后台写与读取并发 ───────────────────────────────────

    /// <summary>
    /// 读磁盘上的历史文件。用 <c>FileShare.ReadWrite | FileShare.Delete</c> 打开：
    /// 测试的读句柄不能挡住后台「临时文件 + 改名」的写盘，否则会人为制造一次写失败。
    /// 文件还不存在、或读的瞬间被后台写顶掉（IOException）时返回 false，由调用方重试。
    /// </summary>
    private static bool TryReadEntriesFromDisk(string filePath, out List<RunHistoryEntry> entries)
    {
        entries = [];
        try
        {
            if (!File.Exists(filePath)) return false;

            string json;
            using (var stream = new FileStream(
                       filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
            {
                json = reader.ReadToEnd();
            }

            var parsed = JsonSerializer.Deserialize<List<RunHistoryEntry>>(json);
            if (parsed is null) return false;

            entries = parsed;
            return true;
        }
        catch (IOException)
        {
            // 后台写与读取撞上（文件被替换 / 句柄争用）：重试即可。
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (JsonException)
        {
            // 极端情况下读到不完整的 JSON：同样重试，而不是把半截内容当结论。
            return false;
        }
    }

    /// <summary>
    /// 自旋等待磁盘上出现恰好 <paramref name="expectedCount"/> 条记录（上限 3 秒）。
    /// 不断言精确的防抖时长，只断言「最终」写成；超时用断言失败暴露实际状态。
    /// </summary>
    private static List<RunHistoryEntry> WaitForDiskEntries(string filePath, int expectedCount, string reason)
    {
        var stopwatch = Stopwatch.StartNew();
        List<RunHistoryEntry>? last = null;

        while (stopwatch.ElapsedMilliseconds < DebounceTimeoutMilliseconds)
        {
            if (TryReadEntriesFromDisk(filePath, out var entries))
            {
                last = entries;
                if (entries.Count == expectedCount) return entries;
            }

            Thread.Sleep(PollIntervalMilliseconds);
        }

        Assert.Fail(
            $"等待 {DebounceTimeoutMilliseconds}ms 后仍未满足预期：{reason}。" +
            $"期望磁盘上有 {expectedCount} 条，实际读到 {(last is null ? "无法读取该文件" : $"{last.Count} 条")}。" +
            "防抖循环应当在 Append 之后最终写盘，不需要调用 Flush。");
        return last ?? new List<RunHistoryEntry>();
    }

    /// <summary>
    /// 用**新实例**读同一路径（证明数据真的落盘，而不是只存在于旧实例的内存里），带重试：
    /// 后台防抖写可能恰好与读取撞上，产品内部的 Read 失败会返回空列表，
    /// 所以这里换新实例重试，只对最终结果做断言。
    /// </summary>
    private static List<RunHistoryEntry> LoadFromNewInstanceEventually(string filePath, int expectedCount, string reason)
    {
        var stopwatch = Stopwatch.StartNew();
        List<RunHistoryEntry> last = [];

        while (stopwatch.ElapsedMilliseconds < DebounceTimeoutMilliseconds)
        {
            last = new RunHistoryService(filePath).Load();
            if (last.Count == expectedCount) return last;
            Thread.Sleep(PollIntervalMilliseconds);
        }

        Assert.Fail(
            $"等待 {DebounceTimeoutMilliseconds}ms 后，新实例读到的条数仍不符合预期：{reason}。" +
            $"期望 {expectedCount} 条，实际 {last.Count} 条。");
        return last;
    }

    // ── 1. 内存路径 ────────────────────────────────────────────────────────

    [TestMethod]
    public void Append_ThenLoad_ReturnsEntryImmediatelyWithoutFlush()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            service.Append(NewEntry(
                "立即可见",
                new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc),
                "00:00:02",
                "成功",
                "项目A"));

            var loaded = service.Load();

            Assert.AreEqual(1, loaded.Count,
                "Append 只改内存并调度防抖写盘，Load 必须立刻看到新条目——不能依赖 Flush 或 400ms 后台写是否已完成。");
            Assert.AreEqual("立即可见", loaded[0].Operation,
                "Load 返回的第一条应是最新追加的条目（历史按最新在前排列）。");

            // 快照语义：拿到列表之后再追加，不得改动调用方手里的那份列表。
            service.Append(NewEntry("第二条"));
            Assert.AreEqual(1, loaded.Count,
                "Load 必须返回内存列表的副本；再 Append 不得改动已经返回的列表，否则 UI 绑定的集合会被后续写入悄悄改掉。");
            Assert.AreEqual(2, service.Load().Count,
                "第二次 Load 应看到两条——内存里确实累积了两条，只是第一份快照保持不变。");

            // 刻意不断言 File.Exists：本用例只证明内存路径生效，写盘时机由防抖循环决定。
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }

    // ── 2. Flush 的确定性落盘 ──────────────────────────────────────────────

    [TestMethod]
    public void Flush_PersistsEntriesAndNewInstanceReadsThem()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            Assert.AreEqual(filePath, service.FilePath,
                "FilePath 应原样返回构造函数传入的路径；工作区模式靠它把各工作区的历史分开。");

            var earlier = NewEntry(
                "先运行",
                new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc),
                "00:01:30",
                "成功",
                "项目A",
                "项目B");
            var later = NewEntry(
                "后运行",
                new DateTime(2026, 2, 3, 4, 5, 6, 789, DateTimeKind.Utc),
                "00:00:45",
                "失败",
                "项目C");

            service.Append(earlier);
            service.Append(later);
            service.Flush();

            var reloaded = LoadFromNewInstanceEventually(filePath, 2, "Flush 必须把内存里的两条记录同步写盘");

            Assert.AreEqual(2, reloaded.Count,
                "Flush 之后新实例应从文件读回两条记录，证明数据真的落盘了，而不是只留在旧实例的内存里。");
            Assert.AreEqual("后运行", reloaded[0].Operation,
                "持久化顺序应保持「最新在前」：后追加的条目在下标 0。");
            Assert.AreEqual("先运行", reloaded[1].Operation,
                "先追加的条目应排在下标 1，顺序不能颠倒。");

            Assert.AreEqual(later.StartedAt, reloaded[0].StartedAt,
                "StartedAt 必须原样往返（序列化不得丢毫秒精度），否则历史里的时间列会显示错。");
            Assert.AreEqual("00:00:45", reloaded[0].Elapsed, "Elapsed 是纯展示文本，应原样保存。");
            Assert.AreEqual("失败", reloaded[0].Status, "Status 必须原样保存，否则界面的成功/失败着色会错。");
            CollectionAssert.AreEqual(
                new[] { "项目C" },
                reloaded[0].ProjectNames,
                "ProjectNames 列表必须原样往返，不能丢工程名。");

            Assert.AreEqual(earlier.StartedAt, reloaded[1].StartedAt,
                "较早那条的 StartedAt 也必须原样往返。");
            Assert.AreEqual("00:01:30", reloaded[1].Elapsed, "较早那条的 Elapsed 应原样保存。");
            Assert.AreEqual("成功", reloaded[1].Status, "较早那条的 Status 应原样保存。");
            CollectionAssert.AreEqual(
                new[] { "项目A", "项目B" },
                reloaded[1].ProjectNames,
                "多工程名的顺序与内容都必须完整往返。");
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }

    // ── 3. 容量上限 ────────────────────────────────────────────────────────

    [TestMethod]
    public void Append_IsCappedAtMaxEntries()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            var total = RunHistoryService.MaxEntries + 5;
            for (var i = 0; i < total; i++)
                service.Append(NewEntry($"操作-{i}"));

            // 期望的 200 条：操作-204 … 操作-5，最新在前。
            var expectedOperations = Enumerable
                .Range(0, RunHistoryService.MaxEntries)
                .Select(offset => $"操作-{total - 1 - offset}")
                .ToList();

            var loaded = service.Load();
            var operations = loaded.Select(e => e.Operation).ToList();

            Assert.AreEqual(RunHistoryService.MaxEntries, loaded.Count,
                $"内存列表必须截断到 MaxEntries（{RunHistoryService.MaxEntries}）：Append 无上限会让长跑进程的内存持续增长。");
            CollectionAssert.AreEqual(expectedOperations, operations,
                "截断应裁掉最旧（位于尾部）的记录，只保留最新在前的 200 条，且中间不能出现空缺。");

            foreach (var index in Enumerable.Range(0, total - RunHistoryService.MaxEntries))
            {
                CollectionAssert.DoesNotContain(operations, $"操作-{index}",
                    $"最旧的记录（操作-{index}）必须被裁掉；超出 MaxEntries 的内容不应留在内存里。");
            }

            service.Flush();

            var persisted = LoadFromNewInstanceEventually(
                filePath, RunHistoryService.MaxEntries, "Flush 应把截断后的 200 条写盘");
            var persistedOperations = persisted.Select(e => e.Operation).ToList();

            Assert.AreEqual(RunHistoryService.MaxEntries, persisted.Count,
                "落盘内容也必须只有 200 条，不能把内存里已经裁掉的旧记录又写回文件。");
            CollectionAssert.AreEqual(expectedOperations, persistedOperations,
                "新实例读到的顺序也必须是最新在前、只含最近 200 条。");
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }

    // ── 4. 并发追加 ────────────────────────────────────────────────────────

    [TestMethod]
    public void ConcurrentAppends_AreAllPreserved()
    {
        const int total = 100;
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            // 只要求全部保留：并发下 Insert 的先后顺序由线程调度决定，断言顺序会引入 flaky。
            Parallel.For(0, total, i => service.Append(NewEntry($"并行-{i}")));

            service.Flush();

            var expectedOperations = Enumerable.Range(0, total).Select(i => $"并行-{i}").ToList();

            var loaded = service.Load();
            var operations = loaded.Select(e => e.Operation).ToList();

            Assert.AreEqual(total, loaded.Count,
                "100 个并发 Append 必须全部生效：Append 内部的锁要保证没有条目被覆盖丢失。");
            CollectionAssert.AreEquivalent(expectedOperations, operations,
                "并发 Append 不允许重复或丢失；这里只比较最终集合，不依赖线程调度顺序。");

            var persisted = LoadFromNewInstanceEventually(filePath, total, "并发 Append 的结果也必须全部落盘");
            Assert.AreEqual(total, persisted.Count,
                "Flush 应把并发写入的 100 条一次性写盘，文件里不能少条。");
            CollectionAssert.AreEquivalent(
                expectedOperations,
                persisted.Select(e => e.Operation).ToList(),
                "落盘后的集合同样不能重复或丢失。");
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }

    // ── 5. 防抖自动写盘（不调用 Flush） ─────────────────────────────────────

    [TestMethod]
    public void DebouncedSave_EventuallyWritesFileWithoutFlush()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            service.Append(NewEntry(
                "防抖写入",
                new DateTime(2026, 6, 7, 8, 9, 10, DateTimeKind.Utc),
                "00:00:03",
                "成功",
                "项目X",
                "项目Y"));

            // 关键：这里不调用 Flush，只等防抖后台循环把快照写出来。
            var entries = WaitForDiskEntries(
                filePath, 1, "Append 之后不调用 Flush，防抖后台循环也应当把记录写到磁盘");

            Assert.AreEqual("防抖写入", entries[0].Operation,
                "磁盘上的条目必须就是 Append 进来的那一条。");
            Assert.AreEqual("项目X, 项目Y", entries[0].ProjectNamesDisplay,
                "ProjectNames 也应完整往返，否则历史明细里会看不到工程名。");
            Assert.AreEqual("00:00:03", entries[0].Elapsed,
                "兜底写盘用的也是同一份快照，字段不能变。");
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }

    // ── 6. 空操作安全 ──────────────────────────────────────────────────────

    [TestMethod]
    public void Flush_WhenNothingPending_IsSafeNoOp()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            service.Flush();
            service.Flush();

            Assert.AreEqual(0, service.Load().Count,
                "没有任何 Append 时，Load 应返回空列表（文件不存在也要安全）。");
            Assert.IsFalse(File.Exists(filePath),
                "不 dirty 时 Flush 必须是纯空操作：既不写、也不创建文件，否则「退出前 Flush」会凭空生成一个空历史文件。");
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }

    // ── 7. 先 Flush 再追加 ─────────────────────────────────────────────────

    [TestMethod]
    public void Flush_ThenAppend_WritesBothEntries()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            service.Append(NewEntry("A"));
            service.Flush();                // 先把 A 确定性地落盘
            service.Append(NewEntry("B"));  // 再追加 B
            service.Flush();                // 第二次 Flush 必须把 B 也写上，且不丢 A

            var persisted = LoadFromNewInstanceEventually(
                filePath, 2, "两次 Append + 两次 Flush 之后，A、B 都应落盘");

            Assert.AreEqual(2, persisted.Count,
                "第二次 Flush 应把 A 和 B 一起写盘：只写 B 会丢历史，只写 A 会丢新记录。");
            CollectionAssert.AreEqual(
                new[] { "B", "A" },
                persisted.Select(e => e.Operation).ToList(),
                "顺序必须是最新在前：B 在下标 0、A 在下标 1。");
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }

    // ── 8. Flush 之后防抖循环仍会重新启动 ──────────────────────────────────

    [TestMethod]
    public void Append_AfterFlush_IsPersistedByDebounce()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            service.Append(NewEntry("A"));
            service.Flush();                // 第一次 Flush 会把 dirty 清掉

            service.Append(NewEntry("B"));

            // 关键：这里不 Flush，只等后台循环。验证 Flush 之后防抖循环还能再次启动，
            // 而不是在「没有新改动就退出」之后再也不写盘。
            var entries = WaitForDiskEntries(
                filePath, 2, "Flush 之后再次 Append 的条目，防抖循环也必须写盘");

            Assert.AreEqual(2, entries.Count,
                "文件里应同时有 A、B 两条：Flush 写下的 A 不能被后续 B 的写盘覆盖掉。");
            CollectionAssert.AreEquivalent(
                new[] { "A", "B" },
                entries.Select(e => e.Operation).ToList(),
                "A、B 都应存在——防抖写的是完整快照，不是单条增量。");
            CollectionAssert.AreEqual(
                new[] { "B", "A" },
                entries.Select(e => e.Operation).ToList(),
                "快照顺序应是最新在前：B 先于 A。");

            var reloaded = LoadFromNewInstanceEventually(filePath, 2, "防抖写盘后新实例也应读到两条");
            CollectionAssert.AreEqual(
                new[] { "B", "A" },
                reloaded.Select(e => e.Operation).ToList(),
                "产品自身的读取路径也应看到同样的顺序（B 在前）。");
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }

    // ── 9. 写失败后 Flush 必须重试 ─────────────────────────────────────────

    [TestMethod]
    public void Flush_RetriesAfterFailedWrite()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            service.Append(NewEntry("A"));

            // 占住目标文件（独占句柄）：后台「临时文件 + 改名」会失败。
            // 产品的 WriteSnapshot 会吞异常并把 dirty 置回，Flush 应再次尝试。
            using (new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                Thread.Sleep(RunHistoryService.SaveDebounceMilliseconds + 300);

            service.Flush();   // 锁已释放：这次必须成功

            Assert.IsTrue(TryReadEntriesFromDisk(filePath, out var entries),
                "写失败后 Flush 应重新写盘，而不是永久丢失记录。");
            CollectionAssert.Contains(entries.Select(e => e.Operation).ToList(), "A");
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }

    // ── 10. 并发 Append + Flush：磁盘内容 = 内存内容 ────────────────────────

    [TestMethod]
    public void ConcurrentAppendAndFlush_FileMatchesMemory()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            var flusher = Task.Run(() =>
            {
                for (var i = 0; i < 20; i++)
                {
                    service.Flush();
                    Thread.Sleep(10);
                }
            });

            Parallel.For(0, 100, i => service.Append(NewEntry($"op-{i}")));
            flusher.Wait();
            service.Flush();   // 收尾：确保最终状态落盘

            var memory = service.Load();
            Assert.AreEqual(100, memory.Count, "并发的 Append 不能丢记录。");

            Assert.IsTrue(TryReadEntriesFromDisk(filePath, out var disk),
                "收尾 Flush 之后应能读到历史文件。");
            Assert.AreEqual(memory.Count, disk.Count,
                "并发 Flush 后磁盘条数应与内存一致（旧快照不能覆盖新快照）。");
            CollectionAssert.AreEquivalent(
                memory.Select(e => e.Operation).ToList(),
                disk.Select(e => e.Operation).ToList(),
                "磁盘上的记录集合应与内存完全一致。");
        }
        finally
        {
            TryFlushQuietly(service);
            DeleteTempDirectoryOf(filePath);
        }
    }
}
