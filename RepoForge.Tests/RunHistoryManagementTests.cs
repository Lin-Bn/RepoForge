using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>
/// B1「运行历史管理」的契约测试：
/// <list type="bullet">
///   <item>Service：<c>Clear()</c>（内存清空 + Flush 落空数组 + 之后 Append 正常）、
///         <c>Export</c> 的 JSON / CSV 往返、按扩展名推断格式、原子写（不留 .tmp、失败抛明确异常）；</item>
///   <item>ViewModel：搜索（Operation/Status/ProjectNames、大小写不敏感、空格 AND）、
///         状态筛选与搜索组合、空态属性、清空确认取消/确认、导出（过滤后视图 / 取消 / 失败）；</item>
///   <item>Window：搜索框/筛选下拉/清空与导出按钮的绑定、无匹配空态的真实渲染。</item>
/// </list>
/// 每个用例使用独立的 %TEMP%\repoforge-tests\&lt;guid&gt; 目录，不触碰真实的历史文件。
/// </summary>
[TestClass]
public class RunHistoryManagementTests
{
    // ── 临时目录 / STA ──────────────────────────────────────────────────────

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string NewHistoryPath() => Path.Combine(NewTempDir(), "run-history.json");

    /// <summary>清空目录；后台防抖写可能还持有句柄一瞬间，清不掉不影响结论。</summary>
    private static void TryDeleteDirectory(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 临时目录残留不应遮住测试结论，系统会回收。 */ }
    }

    private static void TryDeleteDirectoryOfFile(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) TryDeleteDirectory(dir);
    }

    private static void TryFlushQuietly(RunHistoryService service)
    {
        try { service.Flush(); }
        catch { /* 清理阶段异常不遮住真正失败原因。 */ }
    }

    private static void RunOnSta(Action action, int timeoutSeconds = 30)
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
            $"窗口操作未在 {timeoutSeconds}s 内完成——疑似 BAML 加载死循环或 UI 线程被阻塞。");
        Assert.IsNull(error, error?.ToString());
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

    // ── 数据构造 ────────────────────────────────────────────────────────────

    private static RunHistoryEntry NewEntry(
        string operation,
        string status = "Success",
        DateTime? startedAt = null,
        string elapsed = "1s",
        params string[] projectNames) => new()
    {
        Operation = operation,
        StartedAt = startedAt ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        Elapsed = elapsed,
        Status = status,
        ProjectNames = [.. projectNames]
    };

    /// <summary>最小 CSV 解析器：支持双引号包裹、内部引号翻倍，返回「行 → 字段」。</summary>
    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c != '"')
                {
                    field.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }

    // ════════════════════════════════════════════════════════════════════════
    //  Service：Clear
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Clear_EmptiesMemoryPersistsEmptyArray_AndAppendStillWorks()
    {
        var filePath = NewHistoryPath();
        var service = new RunHistoryService(filePath);
        try
        {
            service.Append(NewEntry("A"));
            service.Append(NewEntry("B", "Failed"));
            service.Flush();
            Assert.AreEqual(2, service.Load().Count, "前置：两条记录应已写入内存。");

            service.Clear();

            Assert.AreEqual(0, service.Load().Count,
                "Clear 必须立刻清空内存：窗口确认清空后重新 Load 不应再看到旧记录。");

            service.Flush();

            Assert.IsTrue(File.Exists(filePath),
                "Clear + Flush 应把空数组落盘（文件存在），而不是只改内存。");
            Assert.AreEqual("[]", File.ReadAllText(filePath).Trim(),
                "落盘内容必须是空 JSON 数组，否则重新打开窗口会读回旧历史。");
            Assert.AreEqual(0, new RunHistoryService(filePath).Load().Count,
                "新实例从磁盘读到的也必须是 0 条，证明清空真的持久化了。");

            service.Append(NewEntry("C"));
            service.Flush();

            var reloaded = new RunHistoryService(filePath).Load();
            Assert.AreEqual(1, reloaded.Count,
                "Clear 之后 Append 必须正常工作，不能把服务置于「只读」或坏状态。");
            Assert.AreEqual("C", reloaded[0].Operation, "清空后追加的记录应原样保存。");
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectoryOfFile(filePath);
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  Service：Export JSON / CSV
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void ExportJson_RoundTripsAllFieldsAndOrder()
    {
        var dir = NewTempDir();
        var exportPath = Path.Combine(dir, "history.json");
        var service = new RunHistoryService(Path.Combine(dir, "run-history.json"));
        try
        {
            var newest = NewEntry(
                "Template: Release \"v2\"",
                "Partial",
                new DateTime(2026, 2, 3, 4, 5, 6, 789, DateTimeKind.Utc),
                "1m 2s",
                "Alpha",
                "Beta");
            var older = NewEntry(
                "Build",
                "Success",
                new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                "3s",
                "Alpha");
            // Append 是「最新在前」：先追加旧的，后追加新的，导出的第 1 行才是 newest。
            service.Append(older);
            service.Append(newest);

            service.Export(exportPath, RunHistoryExportFormat.Json);

            Assert.IsTrue(File.Exists(exportPath), "JSON 导出后目标文件应存在。");
            var json = File.ReadAllText(exportPath);
            StringAssert.StartsWith(json.TrimStart(), "[", "JSON 导出应是数组结构。");
            var jsonBytes = File.ReadAllBytes(exportPath);
            Assert.IsFalse(jsonBytes.Length >= 3
                           && jsonBytes[0] == 0xEF && jsonBytes[1] == 0xBB && jsonBytes[2] == 0xBF,
                "JSON 导出不应带 UTF-8 BOM（严格解析器会拒绝）。");

            var reloaded = JsonSerializer.Deserialize<List<RunHistoryEntry>>(json);
            Assert.IsNotNull(reloaded, "导出的 JSON 应能被反序列化（往返前提）。");
            Assert.AreEqual(2, reloaded!.Count, "导出应包含全部记录。");
            Assert.AreEqual("Template: Release \"v2\"", reloaded[0].Operation,
                "顺序应与历史一致：最新在前（后追加的 newest 在下标 0）。");
            Assert.AreEqual("Build", reloaded[1].Operation, "较旧的记录应排在下标 1。");
            Assert.AreEqual(newest.StartedAt, reloaded[0].StartedAt,
                "带毫秒的时间戳不能丢精度。");
            Assert.AreEqual(older.StartedAt, reloaded[1].StartedAt,
                "StartedAt 必须原样往返（含 Utc Kind）。");
            Assert.AreEqual("1m 2s", reloaded[0].Elapsed, "耗时文本应原样导出。");
            Assert.AreEqual("Partial", reloaded[0].Status, "状态应原样导出。");
            CollectionAssert.AreEqual(
                new[] { "Alpha", "Beta" },
                reloaded[0].ProjectNames,
                "工程名列表及顺序必须完整往返。");
            CollectionAssert.AreEqual(
                new[] { "Alpha" },
                reloaded[1].ProjectNames,
                "较旧记录的工程名也必须完整往返。");
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void ExportCsv_RoundTripsRowsAndEscapesCommasQuotesAndNewlines()
    {
        var dir = NewTempDir();
        var exportPath = Path.Combine(dir, "history.csv");
        var service = new RunHistoryService(Path.Combine(dir, "run-history.json"));
        try
        {
            var newest = NewEntry(
                "Build, step \"2\"\r\nsecond line",
                "Success",
                new DateTime(2026, 3, 4, 5, 6, 7, 890, DateTimeKind.Utc),
                "1s",
                "Alpha",
                "Beta");
            var older = NewEntry(
                "Git Pull",
                "Failed",
                new DateTime(2026, 3, 3, 4, 5, 6, DateTimeKind.Utc),
                "2s",
                "Gamma");
            // 先追加旧的：Append 是「最新在前」，所以 newest 会排在第 1 行。
            service.Append(older);
            service.Append(newest);

            service.Export(exportPath, RunHistoryExportFormat.Csv);

            var text = File.ReadAllText(exportPath);
            StringAssert.StartsWith(text, "操作,开始时间,耗时,状态,工程",
                "CSV 首行应是中文表头。");
            var csvBytes = File.ReadAllBytes(exportPath);
            Assert.IsTrue(csvBytes.Length >= 3
                          && csvBytes[0] == 0xEF && csvBytes[1] == 0xBB && csvBytes[2] == 0xBF,
                "CSV 应带 UTF-8 BOM，Excel 直接打开时中文才不乱码。");

            var rows = ParseCsv(text);
            Assert.AreEqual(3, rows.Count, "CSV 应是表头 + 2 条记录。");
            Assert.AreEqual(5, rows[0].Count, "每条记录应有 5 个字段。");

            Assert.AreEqual(newest.Operation, rows[1][0],
                "含逗号、引号与换行的字段必须被正确转义并原样还原。");
            Assert.AreEqual(
                newest.StartedAt.ToString("O", CultureInfo.InvariantCulture),
                rows[1][1],
                "开始时间应使用可往返的 ISO-8601 格式。");
            Assert.AreEqual("1s", rows[1][2], "耗时字段应原样导出。");
            Assert.AreEqual("Success", rows[1][3], "状态应使用原始值导出。");
            Assert.AreEqual("Alpha; Beta", rows[1][4], "多个工程名以 '; ' 连接。");

            Assert.AreEqual("Git Pull", rows[2][0], "第二条记录也应按历史顺序导出。");
            Assert.AreEqual("Failed", rows[2][3]);
            Assert.AreEqual("Gamma", rows[2][4]);
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void Export_InfersFormatFromExtension()
    {
        var dir = NewTempDir();
        var service = new RunHistoryService(Path.Combine(dir, "run-history.json"));
        try
        {
            service.Append(NewEntry("Build"));

            var jsonPath = Path.Combine(dir, "inferred.json");
            var csvPath = Path.Combine(dir, "inferred.CSV");

            service.Export(jsonPath);
            service.Export(csvPath);

            StringAssert.StartsWith(File.ReadAllText(jsonPath).TrimStart(), "[",
                "单参数 Export 对 .json 应导出 JSON。");
            StringAssert.StartsWith(File.ReadAllText(csvPath), "操作,开始时间,耗时,状态,工程",
                "单参数 Export 对 .CSV（大小写不敏感）应导出 CSV。");
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void Export_ReplacesExistingFileAtomicallyWithoutLeavingTempFile()
    {
        var dir = NewTempDir();
        var exportPath = Path.Combine(dir, "history.json");
        var service = new RunHistoryService(Path.Combine(dir, "run-history.json"));
        try
        {
            File.WriteAllText(exportPath, "旧内容");
            service.Append(NewEntry("Build"));

            service.Export(exportPath, RunHistoryExportFormat.Json);

            Assert.AreNotEqual("旧内容", File.ReadAllText(exportPath),
                "导出应覆盖已有目标文件。");
            Assert.IsFalse(File.Exists(exportPath + ".tmp"),
                "原子写完成后不能残留 .tmp 临时文件。");
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void Export_WhenTargetIsDirectory_ThrowsClearExceptionAndCleansUpTempFile()
    {
        var dir = NewTempDir();
        var targetDirectory = Path.Combine(dir, "a-directory");
        var service = new RunHistoryService(Path.Combine(dir, "run-history.json"));
        try
        {
            Directory.CreateDirectory(targetDirectory);
            service.Append(NewEntry("Build"));

            var ex = Assert.ThrowsExactly<RunHistoryExportException>(
                () => service.Export(targetDirectory, RunHistoryExportFormat.Json));

            Assert.AreEqual(targetDirectory, ex.Path, "异常应带上用户选择的目标路径。");
            StringAssert.Contains(ex.Message, "导出运行历史失败",
                "失败信息必须明确说明是导出失败，便于界面直接展示。");
            Assert.IsNotNull(ex.InnerException, "应保留底层原因（IOException / 权限等）。");
            Assert.IsTrue(Directory.Exists(targetDirectory),
                "失败的目标目录不能被导出过程破坏。");
            Assert.IsFalse(File.Exists(targetDirectory + ".tmp"),
                "失败时不能留下 .tmp 临时文件。");

            Assert.ThrowsExactly<ArgumentException>(
                () => service.Export("   ", RunHistoryExportFormat.Json));
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectory(dir);
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  ViewModel：搜索 / 筛选
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>构造一个带固定历史文件的 ViewModel（记录先落盘，再让 VM Load）。</summary>
    private static RunHistoryViewModel NewLoadedViewModel(
        out RunHistoryService service,
        out string filePath,
        Func<bool>? confirmClear = null,
        Func<string?>? chooseExportPath = null)
    {
        filePath = NewHistoryPath();
        service = new RunHistoryService(filePath);
        var vm = new RunHistoryViewModel(service, confirmClear, chooseExportPath);
        return vm;
    }

    [TestMethod]
    public void SearchText_MatchesOperationStatusAndProjectNames_CaseInsensitiveWithAndTokens()
    {
        var vm = NewLoadedViewModel(out var service, out var filePath);
        try
        {
            service.Append(NewEntry("Build", "Success", null, "1s", "Alpha", "Beta"));
            service.Append(NewEntry("Git Pull", "Failed", null, "2s", "Gamma"));
            service.Append(NewEntry("Script Run", "Partial", null, "3s", "Alpha"));
            service.Append(NewEntry("Template: Release", "Success", null, "4s", "Delta"));
            service.Flush();
            vm.Load();

            Assert.AreEqual(4, vm.TotalCount, "前置：应加载 4 条记录。");
            Assert.AreEqual(4, vm.FilteredEntries.Count, "默认（无筛选）应全部可见。");
            Assert.IsFalse(vm.HasNoMatches);
            Assert.IsFalse(vm.IsEmpty);

            vm.SearchText = "build";
            Assert.AreEqual(1, vm.FilteredEntries.Count, "操作名应参与搜索且大小写不敏感。");
            Assert.AreEqual("Build", vm.FilteredEntries[0].Operation);

            vm.SearchText = "BUILD step";
            Assert.AreEqual(0, vm.FilteredEntries.Count,
                "空格分隔的关键词必须全部命中（AND）——'step' 不存在于任何字段。");

            vm.SearchText = "ALPHA";
            Assert.AreEqual(2, vm.FilteredEntries.Count, "工程名应参与搜索且大小写不敏感。");

            vm.SearchText = "alpha beta";
            Assert.AreEqual(1, vm.FilteredEntries.Count,
                "多个关键词跨同一记录的工程名应按 AND 收窄到 1 条。");
            Assert.AreEqual("Build", vm.FilteredEntries[0].Operation);

            vm.SearchText = "git failed";
            Assert.AreEqual(1, vm.FilteredEntries.Count,
                "关键词可以跨字段匹配（操作名 + 状态）。");
            Assert.AreEqual("Git Pull", vm.FilteredEntries[0].Operation);

            vm.SearchText = "构建";
            Assert.AreEqual(1, vm.FilteredEntries.Count,
                "中文展示文案也应参与搜索（Build → 构建）。");

            vm.SearchText = "成功";
            Assert.AreEqual(3, vm.FilteredEntries.Count,
                "状态展示文案也应参与搜索：两条 Success → 成功，且「部分成功」是「成功」的子串（子串匹配语义）。");
            Assert.IsTrue(vm.FilteredEntries.Any(e => e.Status == "Partial"),
                "「部分成功」应能被「成功」命中——搜索是子串匹配而不是整词相等。");

            vm.SearchText = "   ";
            Assert.AreEqual(4, vm.FilteredEntries.Count, "纯空白搜索词等同于不过滤。");

            vm.SearchText = "zzz";
            Assert.AreEqual(0, vm.FilteredEntries.Count);
            Assert.AreEqual(4, vm.TotalCount, "过滤不能改变已加载的记录总数。");
            Assert.IsFalse(vm.IsEmpty, "有历史但无匹配不是「暂无历史」空态。");
            Assert.IsTrue(vm.HasNoMatches, "有历史但无匹配应触发「无匹配」空态。");
            Assert.IsTrue(vm.HasActiveFilter);
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectoryOfFile(filePath);
        }
    }

    [TestMethod]
    public void StatusFilter_CombinesWithSearch_AndMatchesRawStatusValues()
    {
        var vm = NewLoadedViewModel(out var service, out var filePath);
        try
        {
            service.Append(NewEntry("Build", "Success", null, "1s", "Alpha"));
            service.Append(NewEntry("Git Pull", "Failed", null, "2s", "Gamma"));
            service.Append(NewEntry("Script Run", "Partial", null, "3s", "Alpha"));
            service.Append(NewEntry("Git Fetch", "Cancelled", null, "4s", "Alpha"));
            // 旧历史文件里可能直接存了中文状态：筛选应按原始值命中。
            service.Append(NewEntry("旧记录", "成功", null, "5s", "Alpha"));
            service.Flush();
            vm.Load();

            Assert.AreEqual(5, vm.TotalCount, "前置：应加载 5 条记录。");
            Assert.AreEqual(5, vm.StatusFilters.Count, "筛选项应为「全部 + 四种状态」。");
            Assert.AreEqual("全部", vm.SelectedStatusFilter.Name, "默认应选中「全部」。");
            Assert.IsNull(vm.SelectedStatusFilter.Status);

            vm.SelectedStatusFilter = vm.StatusFilters.Single(f => f.Status == "Failed");
            Assert.AreEqual(1, vm.FilteredEntries.Count, "失败筛选应只剩 1 条。");
            Assert.AreEqual("Git Pull", vm.FilteredEntries[0].Operation);

            vm.SearchText = "alpha";
            Assert.AreEqual(0, vm.FilteredEntries.Count,
                "搜索与状态筛选必须同时生效（AND）：失败记录不含 Alpha。");

            vm.SelectedStatusFilter = vm.StatusFilters.Single(f => f.Status == null);
            Assert.AreEqual(4, vm.FilteredEntries.Count,
                "取消状态筛选后，搜索 Alpha 应剩 4 条。");

            vm.SearchText = string.Empty;
            vm.SelectedStatusFilter = vm.StatusFilters.Single(f => f.Status == "Cancelled");
            Assert.AreEqual(1, vm.FilteredEntries.Count, "已取消筛选应只剩 1 条。");
            Assert.AreEqual("Git Fetch", vm.FilteredEntries[0].Operation);

            vm.SelectedStatusFilter = vm.StatusFilters.Single(f => f.Status == "Success");
            Assert.AreEqual(2, vm.FilteredEntries.Count,
                "成功筛选应同时命中英文 Success 与旧历史里的中文「成功」。");

            vm.SelectedStatusFilter = vm.StatusFilters.Single(f => f.Status == "Partial");
            Assert.AreEqual(1, vm.FilteredEntries.Count);
            Assert.AreEqual("Script Run", vm.FilteredEntries[0].Operation);

            vm.SelectedStatusFilter = vm.StatusFilters.Single(f => f.Status == null);
            Assert.AreEqual(5, vm.FilteredEntries.Count, "回到全部应恢复 5 条。");
            Assert.AreSame(vm.FilteredEntries, vm.Entries,
                "Entries 是可见集合的兼容别名，避免窗口里出现两份不同步的列表。");
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectoryOfFile(filePath);
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  ViewModel：清空命令
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void ClearCommand_WhenConfirmationDeclined_KeepsEntriesAndDisk()
    {
        var confirmCalls = 0;
        var vm = NewLoadedViewModel(
            out var service,
            out var filePath,
            confirmClear: () => { confirmCalls++; return false; });
        try
        {
            service.Append(NewEntry("A"));
            service.Append(NewEntry("B", "Failed"));
            service.Flush();
            vm.Load();

            vm.ClearCommand.Execute(null);

            Assert.AreEqual(1, confirmCalls, "清空必须先请求确认。");
            Assert.AreEqual(2, vm.TotalCount, "用户取消时内存记录不能变。");
            Assert.AreEqual(2, vm.FilteredEntries.Count);
            Assert.AreEqual(2, new RunHistoryService(filePath).Load().Count,
                "用户取消时磁盘历史也不能变。");
            Assert.IsNull(vm.LastError, "取消不是错误。");
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectoryOfFile(filePath);
        }
    }

    [TestMethod]
    public void ClearCommand_WhenConfirmed_ClearsMemoryAndDisk_ThenAccumulatesAgain()
    {
        var vm = NewLoadedViewModel(
            out var service,
            out var filePath,
            confirmClear: () => true);
        try
        {
            service.Append(NewEntry("A"));
            service.Append(NewEntry("B", "Failed"));
            service.Flush();
            vm.Load();

            Assert.IsTrue(vm.ClearCommand.CanExecute(null), "有记录时清空命令应可用。");
            vm.ClearCommand.Execute(null);

            Assert.AreEqual(0, vm.TotalCount, "确认后内存应立刻清空。");
            Assert.AreEqual(0, vm.FilteredEntries.Count);
            Assert.IsTrue(vm.IsEmpty, "清空后应进入「暂无历史」空态。");
            Assert.IsFalse(vm.HasNoMatches);
            Assert.IsFalse(vm.ClearCommand.CanExecute(null),
                "没有记录时清空命令应不可用，避免空确认框。");
            Assert.IsFalse(vm.ExportCommand.CanExecute(null),
                "没有可见记录时导出命令应不可用。");

            Assert.AreEqual(0, new RunHistoryService(filePath).Load().Count,
                "确认清空后必须立刻落盘空数组（VM 内部会 Flush）。");

            service.Append(NewEntry("C"));
            vm.Load();
            Assert.AreEqual(1, vm.TotalCount, "清空后再次运行，Load 应能加载新记录。");
            Assert.IsFalse(vm.IsEmpty);
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectoryOfFile(filePath);
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  ViewModel：导出命令
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void ExportCommand_ExportsOnlyVisibleEntriesToInjectedPath()
    {
        var dir = NewTempDir();
        var exportPath = Path.Combine(dir, "filtered.json");
        var vm = NewLoadedViewModel(
            out var service,
            out var filePath,
            chooseExportPath: () => exportPath);
        try
        {
            service.Append(NewEntry("Build", "Success", null, "1s", "Alpha"));
            service.Append(NewEntry("Git Pull", "Failed", null, "2s", "Gamma"));
            service.Append(NewEntry("Script Run", "Success", null, "3s", "Delta"));
            service.Flush();
            vm.Load();

            vm.SearchText = "git";
            Assert.AreEqual(1, vm.FilteredEntries.Count,
                "前置：搜索 git 应只剩 Git Pull。");
            Assert.IsTrue(vm.ExportCommand.CanExecute(null), "有可见记录时导出应可用。");

            vm.ExportCommand.Execute(null);

            Assert.AreEqual(exportPath, vm.LastExportedPath, "应记录导出目标路径。");
            Assert.IsNull(vm.LastError, "导出成功不应留下错误。");
            Assert.IsTrue(vm.HasExportResult);

            var exported = JsonSerializer.Deserialize<List<RunHistoryEntry>>(
                File.ReadAllText(exportPath));
            Assert.IsNotNull(exported, "导出的 JSON 应可解析。");
            Assert.AreEqual(1, exported!.Count, "导出应是「所见即所得」：只导出当前可见记录。");
            Assert.AreEqual("Git Pull", exported[0].Operation);
            Assert.AreEqual("Failed", exported[0].Status);
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectoryOfFile(filePath);
            TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void ExportCommand_WhenPathSelectionCancelled_DoesNothing_AndFailureSetsLastError()
    {
        var dir = NewTempDir();
        var vm = NewLoadedViewModel(
            out var service,
            out var filePath,
            chooseExportPath: () => null);
        try
        {
            service.Append(NewEntry("Build"));
            service.Flush();
            vm.Load();

            vm.ExportCommand.Execute(null);

            Assert.IsNull(vm.LastExportedPath, "取消「另存为」不应产生导出结果。");
            Assert.IsNull(vm.LastError, "取消不是错误。");
            Assert.AreEqual(0, Directory.GetFiles(dir).Length, "取消时不应写出任何文件。");

            // 目标路径是目录 → Service 抛明确的 RunHistoryExportException，VM 转成 LastError。
            var failing = new RunHistoryViewModel(
                service,
                chooseExportPath: () => dir);
            failing.Load();
            failing.ExportCommand.Execute(null);

            Assert.IsNull(failing.LastExportedPath, "失败时不应记录成功路径。");
            Assert.IsTrue(failing.HasError, "失败应设置 HasError 让界面展示错误。");
            StringAssert.Contains(failing.LastError!, "导出运行历史失败",
                "LastError 应说明导出失败，而不是空白或截断的信息。");
            Assert.IsFalse(File.Exists(dir + ".tmp"), "失败路径也不能残留临时文件。");
        }
        finally
        {
            TryFlushQuietly(service);
            TryDeleteDirectoryOfFile(filePath);
            TryDeleteDirectory(dir);
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  Window：控件渲染 / 空态 / 命令接线
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void RunHistoryWindow_RendersSearchFilterActionsAndNoMatchEmptyState()
    {
        var dir = NewTempDir();
        var historyPath = Path.Combine(dir, "run-history.json");
        var seed = new RunHistoryService(historyPath);
        try
        {
            seed.Append(NewEntry("Build", "Success", null, "1s", "Alpha", "Beta"));
            seed.Append(NewEntry("Git Pull", "Failed", null, "2s", "Gamma"));
            seed.Flush();

            RunOnSta(() =>
            {
                var window = new RunHistoryWindow(new RunHistoryService(historyPath))
                {
                    ShowActivated = false
                };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    var vm = window.ViewModel;
                    Assert.AreEqual(2, vm.TotalCount, "窗口应加载 2 条记录。");
                    Assert.AreEqual(2, vm.FilteredEntries.Count, "默认无筛选时 2 条都可见。");
                    Assert.AreEqual("", window.SearchBox.Text, "搜索框初始为空。");

                    Assert.AreSame(vm.StatusFilters, window.StatusFilterBox.ItemsSource,
                        "状态下拉应绑定 StatusFilters。");
                    Assert.AreSame(vm.SelectedStatusFilter, window.StatusFilterBox.SelectedItem,
                        "下拉选中项应绑定 SelectedStatusFilter（默认「全部」）。");
                    Assert.AreEqual("全部", vm.SelectedStatusFilter.Name);

                    Assert.AreSame(vm.ClearCommand, window.ClearButton.Command,
                        "清空按钮应绑定 ClearCommand。");
                    Assert.AreSame(vm.ExportCommand, window.ExportButton.Command,
                        "导出按钮应绑定 ExportCommand。");

                    var listView = Descendants(window).OfType<ListView>()
                        .FirstOrDefault(lv => ReferenceEquals(lv.ItemsSource, vm.FilteredEntries));
                    Assert.IsNotNull(listView, "历史列表应绑定过滤后的集合。");
                    Assert.AreEqual(2, listView!.Items.Count, "默认应渲染 2 行。");

                    Assert.AreEqual(Visibility.Collapsed, window.EmptyHistoryText.Visibility,
                        "有历史时「暂无运行历史」空态应收起。");
                    Assert.AreEqual(Visibility.Collapsed, window.NoMatchText.Visibility,
                        "默认没有搜索时「无匹配」空态应收起。");

                    vm.SearchText = "zzz";
                    window.UpdateLayout();

                    Assert.AreEqual(0, listView.Items.Count, "无匹配时列表应为 0 行。");
                    Assert.AreEqual(Visibility.Visible, window.NoMatchText.Visibility,
                        "有历史但搜索无匹配应显示「无匹配」空态。");
                    Assert.AreEqual(Visibility.Collapsed, window.EmptyHistoryText.Visibility,
                        "有历史时不能同时显示「暂无历史」空态。");

                    vm.SearchText = string.Empty;
                    window.UpdateLayout();
                    Assert.AreEqual(2, listView.Items.Count, "清空搜索后应恢复 2 行。");
                    Assert.AreEqual(Visibility.Collapsed, window.NoMatchText.Visibility);
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        }
        finally
        {
            TryFlushQuietly(seed);
            TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void RunHistoryWindow_ClearButtonWithInjectedConfirmation_ClearsAndShowsEmptyState()
    {
        var dir = NewTempDir();
        var historyPath = Path.Combine(dir, "run-history.json");
        var seed = new RunHistoryService(historyPath);
        try
        {
            seed.Append(NewEntry("Build", "Success", null, "1s", "Alpha"));
            seed.Flush();

            RunOnSta(() =>
            {
                var window = new RunHistoryWindow(
                    new RunHistoryService(historyPath),
                    confirmClear: () => true,
                    chooseExportPath: () => null)
                {
                    ShowActivated = false
                };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    Assert.IsTrue(window.ClearButton.Command.CanExecute(null),
                        "有历史时清空按钮应可用。");
                    window.ClearButton.Command.Execute(null);
                    window.UpdateLayout();

                    Assert.AreEqual(0, window.ViewModel.TotalCount, "确认清空后不应再有记录。");
                    Assert.AreEqual(Visibility.Visible, window.EmptyHistoryText.Visibility,
                        "清空后应显示「暂无运行历史」空态。");
                    Assert.AreEqual(0, new RunHistoryService(historyPath).Load().Count,
                        "窗口里的清空也必须落盘（用新实例验证）。");
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        }
        finally
        {
            TryFlushQuietly(seed);
            TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void RunHistoryWindow_EmptyHistory_ShowsEmptyStateAndDisablesActions()
    {
        var dir = NewTempDir();
        var historyPath = Path.Combine(dir, "run-history.json");
        try
        {
            RunOnSta(() =>
            {
                var window = new RunHistoryWindow(new RunHistoryService(historyPath))
                {
                    ShowActivated = false
                };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    var vm = window.ViewModel;
                    Assert.IsTrue(vm.IsEmpty);
                    Assert.AreEqual(Visibility.Visible, window.EmptyHistoryText.Visibility,
                        "没有历史时应显示引导文案。");
                    Assert.AreEqual(Visibility.Collapsed, window.NoMatchText.Visibility,
                        "没有历史时不应显示「无匹配」。");
                    Assert.IsFalse(window.ClearButton.Command.CanExecute(null),
                        "没有历史时清空不可用。");
                    Assert.IsFalse(window.ExportButton.Command.CanExecute(null),
                        "没有历史时导出不可用。");
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }
}
