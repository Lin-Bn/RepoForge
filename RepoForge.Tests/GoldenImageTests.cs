using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;
using ThemeMode = RepoForge.Models.ThemeMode;

namespace RepoForge.Tests;

/// <summary>
/// B7 Golden image 视觉回归：把 5 个关键界面真实渲染成 PNG，与仓库里的基线逐像素对比。
/// <list type="bullet">
///   <item>基线：<c>RepoForge.Tests/Assets/golden/&lt;name&gt;.png</c>（构建时按 PreserveNewest 复制到输出目录，
///         测试从 <see cref="AppContext.BaseDirectory"/> 读取，不依赖当前工作目录）；</item>
///   <item>渲染：窗口尺寸固定，<see cref="RenderTargetBitmap"/> 固定 96 DPI / Pbgra32；
///         文本用 Ideal 排版 + 无 hinting 的灰度抗锯齿，避免显示器 DPI / ClearType 设置影响像素；
///         渲染前禁用命中测试并清除键盘焦点，避免鼠标悬停色 / 焦点框 / TextBox 插入符闪烁造成抖动；</item>
///   <item>数据：固定工程名/脚本/依赖；工程文件写在 <c>%TEMP%\repoforge-golden\&lt;场景&gt;</c> 固定结构里
///         （真实存在，才能渲染普通「可构建」工程而非 Git-only 状态），脚本路径用固定假路径
///         <c>C:\RepoForgeGolden\...</c>；运行历史用固定日期；每次运行前清空工作区，
///         不读写真实 <c>%LocalAppData%\RepoForge</c>、不含 GUID / 当前时间 / 真实用户数据；</item>
///   <item>判定：逐像素比较（允许 ±<see cref="ChannelTolerance"/>/通道的编码/抗锯齿舍入噪声），
///         差异像素比例必须 ≤ <see cref="DiffRatioThreshold"/>（0.5%），且单通道最大差异必须
///         ≤ <see cref="MaxChannelDelta"/>（用于抓住「只改一个像素/一小块颜色」的局部篡改）；</item>
///   <item>更新：设置环境变量 <c>REPOFORGE_UPDATE_GOLDEN=1</c> 后重跑本测试即可把当前渲染写回
///         <c>RepoForge.Tests/Assets/golden</c> 源目录（不是 bin 输出）；缺失基线在普通模式下直接失败并给出命令。</item>
/// </list>
/// <para>
/// 稳定性边界：基线与「生成它的机器 + Windows 字体版本」绑定。同机重复运行完全稳定；
/// 换机器（字体光栅化/字体版本不同）会用更新命令重新生成基线，这是 golden 测试的固有代价。
/// </para>
/// </summary>
[TestClass]
public class GoldenImageTests
{
    // ── 可调参数 ────────────────────────────────────────────────────────────

    /// <summary>差异像素占比上限：0.5%。只容忍极小的抗锯齿/编码舍入差异，超过即视为视觉回归。</summary>
    private const double DiffRatioThreshold = 0.005;

    /// <summary>逐通道容差：PNG 编码（预乘 → 直通 → 预乘）与抗锯齿舍入可能产生 ≤2 的抖动。</summary>
    private const int ChannelTolerance = 4;

    /// <summary>单像素最大通道差异上限：防止「只改一个像素/一小块颜色」被 0.5% 的比例阈值放过。</summary>
    private const int MaxChannelDelta = 64;

    /// <summary>更新基线：设为 <c>1</c>（或 <c>true</c>）时把本次渲染写回源仓库基线目录。</summary>
    private const string UpdateEnvVar = "REPOFORGE_UPDATE_GOLDEN";

    // 固定窗口尺寸（DIP；位图按 96 DPI 光栅化，像素尺寸相同）。
    private const int MainWindowWidth = 1200;
    private const int MainWindowHeight = 750;
    private const int InspectorWidth = 420;
    private const int InspectorHeight = 780;
    private const int RunHistoryWidth = 820;
    private const int RunHistoryHeight = 500;
    private const int PaletteWidth = 680;
    private const int PaletteHeight = 480;

    private const int DefaultTimeoutSeconds = 90;

    // ── 基线路径 ────────────────────────────────────────────────────────────

    /// <summary>
    /// 写回源仓库的基线目录。输出目录形如
    /// <c>D:\Code\RepoForge\RepoForge.Tests\bin\Debug\net10.0-windows\</c>，
    /// 向上逐级查找 <c>RepoForge.Tests.csproj</c> 即可稳定定位测试项目，再拼 <c>Assets/golden</c>。
    /// 找不到项目文件时退回「向上找 RepoForge.slnx → RepoForge.Tests/Assets/golden」；
    /// 两条路径都找不到说明测试不是从仓库构建的，直接失败提示。
    /// </summary>
    private static string SourceGoldenDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "RepoForge.Tests.csproj")))
                return Path.Combine(dir.FullName, "Assets", "golden");
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "RepoForge.slnx")))
                return Path.Combine(dir.FullName, "RepoForge.Tests", "Assets", "golden");
        }

        throw new AssertFailedException(
            $"无法从测试输出目录（{AppContext.BaseDirectory}）向上定位 RepoForge.Tests.csproj / RepoForge.slnx，" +
            $"因此无法把基线写回源目录。请从仓库（RepoForge.slnx 所在目录）构建后再运行。");
    }

    private static string BaselineOutputPath(string name)
        => Path.Combine(AppContext.BaseDirectory, "Assets", "golden", name + ".png");

    private static bool IsUpdateMode()
    {
        var value = Environment.GetEnvironmentVariable(UpdateEnvVar)?.Trim();
        return string.Equals(value, "1", StringComparison.Ordinal)
               || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
               || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);
    }

    // ── STA / 渲染基础设施 ──────────────────────────────────────────────────

    /// <summary>在独立 STA 线程上渲染；异常（含断言失败）带回测试线程重新抛出。</summary>
    private static void RunOnSta(Action action, int timeoutSeconds = DefaultTimeoutSeconds)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                // 日期/数字格式固定为 Invariant，避免测试宿主的区域设置改变渲染文本（RunHistory 的日期列）。
                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(timeoutSeconds)),
            $"Golden 渲染未在 {timeoutSeconds}s 内完成——疑似 BAML 加载死循环或 UI 线程被阻塞。");
        if (error is AssertFailedException assertionFailure)
            throw new AssertFailedException(assertionFailure.Message, assertionFailure);
        if (error != null)
            throw new AssertFailedException($"Golden 渲染抛出异常：{error}", error);
    }

    private static void Pump(DispatcherObject target, DispatcherPriority priority)
        => target.Dispatcher.Invoke(priority, new Action(() => { }));

    /// <summary>
    /// 固定窗口的尺寸/位置与文字光栅化参数，然后在完成布局后渲染并与基线对比。
    /// <paramref name="afterShow"/> 用于「先 Show 再切主题」这类必须在真实窗口上执行的准备。
    /// </summary>
    private static void RunGolden(
        string name,
        int width,
        int height,
        Func<Window> createWindow,
        Action<Window>? afterShow = null,
        Action? afterClose = null)
    {
        RunOnSta(() =>
        {
            var window = createWindow();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                window.Width = width;
                window.Height = height;
                // 主显示器左上角：窗口 DPI 与显示器一致且固定，避免负坐标触发「不在任何显示器」的 DPI 兜底。
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = 0;
                window.Top = 0;
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                window.UseLayoutRounding = true;
                // 禁用命中测试：窗口出现在 (0,0)，若鼠标恰好停在其中某个按钮/行上会触发 IsMouseOver 悬停色，
                // 让渲染结果依赖用户鼠标位置。禁用后整棵子树都不参与命中测试，悬停态恒为 false。
                window.IsHitTestVisible = false;

                // 96 DPI 下的确定性文字光栅化：Ideal 排版不随显示器像素网格改变，灰度 = 不用 ClearType 子像素，
                // Fixed hinting = 不按显示器 DPI 微调字形。三者都会被子元素继承。
                TextOptions.SetTextFormattingMode(window, TextFormattingMode.Ideal);
                TextOptions.SetTextRenderingMode(window, TextRenderingMode.Grayscale);
                TextOptions.SetTextHintingMode(window, TextHintingMode.Fixed);

                window.Show();
                window.UpdateLayout();
                Pump(window, DispatcherPriority.Loaded);
                window.UpdateLayout();

                afterShow?.Invoke(window);
                window.UpdateLayout();

                // 焦点框与 TextBox 插入符依赖「窗口激活状态 + 插入符闪烁计时器」，不是稳定的静态视觉：
                // 渲染前清除键盘焦点，golden 只比较界面本身的静态像素（避免慢机器上插入符恰好在闪烁隐藏相位）。
                Keyboard.ClearFocus();
                window.UpdateLayout();
                Pump(window, DispatcherPriority.Render);
                window.UpdateLayout();

                Assert.AreEqual(width, window.ActualWidth, 0.5,
                    $"「{name}」窗口宽度未固定为 {width} DIP（实际 {window.ActualWidth:0.##}）。");
                Assert.AreEqual(height, window.ActualHeight, 0.5,
                    $"「{name}」窗口高度未固定为 {height} DIP（实际 {window.ActualHeight:0.##}）。");

                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                stopwatch.Stop();

                AssertGoldenImage(name, bitmap, width, height);
                Console.WriteLine($"[golden] {name}: {width}×{height}@96DPI 渲染 + 校验耗时 {stopwatch.ElapsedMilliseconds} ms");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
                afterClose?.Invoke();
            }
        });
    }

    // ── 基线对比 / 更新 ─────────────────────────────────────────────────────

    private static void AssertGoldenImage(string name, BitmapSource actual, int width, int height)
    {
        if (IsUpdateMode())
        {
            var sourceDirectory = SourceGoldenDirectory();
            Directory.CreateDirectory(sourceDirectory);
            var sourcePath = Path.Combine(sourceDirectory, name + ".png");
            var bytes = EncodePng(actual);
            File.WriteAllBytes(sourcePath, bytes);
            Console.WriteLine($"[golden] 已更新基线 {sourcePath}（{width}×{height}, {bytes.Length:N0} bytes）");
            return;
        }

        var baselinePath = BaselineOutputPath(name);
        if (!File.Exists(baselinePath))
        {
            string? sourcePath = null;
            try { sourcePath = Path.Combine(SourceGoldenDirectory(), name + ".png"); }
            catch (AssertFailedException) { /* 不在仓库内运行：只提示生成方式。 */ }

            var hint = sourcePath != null && File.Exists(sourcePath)
                ? $"源仓库里已有基线（{sourcePath}），但输出目录没有副本——请重新构建（dotnet test 会先构建），" +
                  "让 RepoForge.Tests.csproj 的 Assets\\golden\\*.png 复制到输出目录。"
                : $"首次运行或更新基线时，先设置环境变量 {UpdateEnvVar}=1 生成（会写回源目录 {sourcePath ?? "RepoForge.Tests/Assets/golden"}）。";

            Assert.Fail(
                $"缺少 Golden 基线：「{name}」。" + Environment.NewLine +
                $"读取路径：{baselinePath}" + Environment.NewLine +
                hint + Environment.NewLine + UpdateCommand());
        }

        var expected = DecodePng(baselinePath);
        if (expected.PixelWidth != width || expected.PixelHeight != height)
        {
            Assert.Fail(
                $"Golden 尺寸不一致：「{name}」基线 {expected.PixelWidth}×{expected.PixelHeight}，" +
                $"当前渲染 {width}×{height}（窗口尺寸或 DPI 设置被改动了？）。" + Environment.NewLine +
                $"基线文件：{baselinePath}" + Environment.NewLine + UpdateCommand());
        }

        var actualPixels = CopyPixels(actual);
        var expectedPixels = CopyPixels(expected);

        var totalPixels = width * height;
        var diffPixels = 0L;
        var maxChannelDelta = 0;

        for (var i = 0; i < actualPixels.Length; i += 4)
        {
            var pixelDelta = 0;
            for (var channel = 0; channel < 4; channel++)
            {
                var delta = Math.Abs(actualPixels[i + channel] - expectedPixels[i + channel]);
                if (delta > pixelDelta) pixelDelta = delta;
            }

            if (pixelDelta > maxChannelDelta) maxChannelDelta = pixelDelta;
            if (pixelDelta > ChannelTolerance) diffPixels++;
        }

        var diffRatio = diffPixels / (double)totalPixels;
        if (diffRatio <= DiffRatioThreshold && maxChannelDelta <= MaxChannelDelta) return;

        var summary = diffRatio > DiffRatioThreshold
            ? $"差异像素 {diffPixels:N0}/{totalPixels:N0} = {diffRatio * 100:0.###}%，超过阈值 {DiffRatioThreshold * 100:0.#}%"
            : $"单像素最大通道差异 {maxChannelDelta}，超过上限 {MaxChannelDelta}（疑似局部大幅改动，例如只改一块颜色/一个像素）";

        Assert.Fail(
            $"Golden 视觉回归失败：「{name}」与基线不一致。" + Environment.NewLine +
            $"原因：{summary}。" + Environment.NewLine +
            $"判定：逐通道容差 ±{ChannelTolerance}，差异比例 ≤ {DiffRatioThreshold * 100:0.#}% 且最大通道差异 ≤ {MaxChannelDelta}。" + Environment.NewLine +
            $"基线文件：{baselinePath}" + Environment.NewLine +
            $"当前渲染：{width}×{height} @96DPI（位图 {actual.PixelWidth}×{actual.PixelHeight}）。" + Environment.NewLine +
            "如果这是预期的 UI 变更，请更新基线后重跑：" + Environment.NewLine + UpdateCommand());
    }

    private static string UpdateCommand()
        => $"""
           $env:{UpdateEnvVar} = '1'
           dotnet test RepoForge.slnx --filter "FullyQualifiedName~GoldenImageTests"
           Remove-Item Env:{UpdateEnvVar}
           """;

    private static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static BitmapSource DecodePng(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        if (frame.Format != PixelFormats.Pbgra32)
        {
            frame = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            frame.Freeze();
        }

        return frame;
    }

    private static byte[] CopyPixels(BitmapSource source)
    {
        var stride = source.PixelWidth * 4;
        var pixels = new byte[stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    // ── 确定性测试数据 ──────────────────────────────────────────────────────

    /// <summary>固定的临时工作区根：%TEMP%\repoforge-golden\&lt;场景&gt;，每次运行前清空，不随机、不写真实用户目录。</summary>
    private static string PrepareGoldenWorkspace(string scenario)
    {
        var root = Path.Combine(Path.GetTempPath(), "repoforge-golden", scenario);
        TryDeleteDirectory(root);
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDeleteDirectory(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch { /* 清理尽力而为：残留的临时目录不应遮住测试结论。 */ }
    }

    /// <summary>在临时目录写一个真实存在的工程文件（让 ProjectItem.GitOnly=false，渲染普通「可构建」工程状态）。</summary>
    private static string CreateProjectFile(string projectsDirectory, string name)
    {
        var directory = Path.Combine(projectsDirectory, name);
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, name + ".csproj");
        File.WriteAllText(file, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        return file;
    }

    /// <summary>
    /// 固定 3 个工程：DemoApp（增量 + 1 个脚本 + 2 个依赖）、CoreLib（重建）、InfraLib（跳过）。
    /// 名称/顺序/标志全部写死，不使用随机数或当前时间。
    /// </summary>
    private static ProjectItem[] CreateGoldenProjects(string projectsDirectory)
    {
        var demo = new ProjectItem
        {
            Name = "DemoApp",
            FilePath = CreateProjectFile(projectsDirectory, "DemoApp"),
            SelectedConfiguration = "Release|Any CPU"
        };
        demo.DependencyNames.Add("CoreLib");
        demo.DependencyNames.Add("InfraLib");
        demo.Scripts.Add(new ScriptEntry
        {
            Name = "post-build",
            ScriptPath = @"C:\RepoForgeGolden\scripts\post-build.ps1",
            RunAfterBuild = true
        });

        var core = new ProjectItem
        {
            Name = "CoreLib",
            FilePath = CreateProjectFile(projectsDirectory, "CoreLib"),
            DoRebuild = true
        };

        var infra = new ProjectItem
        {
            Name = "InfraLib",
            FilePath = CreateProjectFile(projectsDirectory, "InfraLib")
        };
        infra.IsSkipped = true;

        return [demo, core, infra];
    }

    private static MainViewModel CreateGoldenMainViewModel(string workspaceRoot)
    {
        var legacy = Path.Combine(workspaceRoot, "legacy");
        Directory.CreateDirectory(legacy);

        var vm = new MainViewModel(new WorkspaceService(workspaceRoot, legacy));
        foreach (var project in CreateGoldenProjects(Path.Combine(workspaceRoot, "projects")))
            vm.Projects.Add(project);

        // 选中第一个工程：详情卡片显示固定工程名/配置/脚本/依赖，Inspector 保持收起（默认状态）。
        vm.SelectedProject = vm.Projects[0];
        return vm;
    }

    /// <summary>运行历史固定 3 条：固定日期（UTC）、固定耗时、固定工程集合。</summary>
    private static void SeedRunHistory(string historyPath)
    {
        var service = new RunHistoryService(historyPath);
        service.Append(new RunHistoryEntry
        {
            Operation = "Build",
            StartedAt = new DateTime(2026, 1, 5, 9, 30, 0, DateTimeKind.Utc),
            Elapsed = "12.4s",
            Status = "Success",
            ProjectNames = ["DemoApp", "CoreLib"]
        });
        service.Append(new RunHistoryEntry
        {
            Operation = "Git Pull",
            StartedAt = new DateTime(2026, 1, 4, 18, 5, 0, DateTimeKind.Utc),
            Elapsed = "3.1s",
            Status = "Failed",
            ProjectNames = ["DemoApp"]
        });
        service.Append(new RunHistoryEntry
        {
            Operation = "Template: Release",
            StartedAt = new DateTime(2026, 1, 3, 11, 45, 0, DateTimeKind.Utc),
            Elapsed = "48.0s",
            Status = "Partial",
            ProjectNames = ["DemoApp", "CoreLib", "InfraLib"]
        });
        service.Flush();
    }

    /// <summary>命令用固定替身：不执行任何事，保证渲染不依赖真实命令状态。</summary>
    private sealed class NoOpCommand : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) { }
    }

    private static Window CreateGoldenCommandPaletteWindow()
    {
        var commands = new PaletteCommand[]
        {
            new("构建所选工程", "运行", "F5", new NoOpCommand()),
            new("运行模板", "运行", "Ctrl+T", new NoOpCommand()),
            new("Git 拉取", "Git", "Ctrl+Shift+G", new NoOpCommand()),
            new("打开流水线编辑器", "视图", "Ctrl+E", new NoOpCommand()),
            new("切换工程详情侧栏", "视图", "Ctrl+I", new NoOpCommand()),
            new("清空输出", "编辑", "Ctrl+L", new NoOpCommand(), false)
        };

        return new CommandPaletteWindow(commands);
    }

    private static Window CreateGoldenInspectorWindow(string root)
    {
        var projects = CreateGoldenProjects(Path.Combine(root, "projects"));
        var viewModel = new ProjectInspectorViewModel(projects[0], projects);
        var view = new ProjectInspectorEditorView { DataContext = viewModel };

        // 宿主窗口只提供固定尺寸/无边框画布；界面本身完全由 UserControl 的资源与模板决定。
        return new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Content = view
        };
    }

    // ── 用例：5 张基线 ──────────────────────────────────────────────────────

    /// <summary>MainWindow（浅色，默认主题）：工具栏 + 3 个工程的列表 + 选中工程详情卡片。</summary>
    [TestMethod]
    public void MainWindow_Light_MatchesGolden()
    {
        var root = PrepareGoldenWorkspace("mainwindow-light");
        try
        {
            MainViewModel? viewModel = null;
            RunGolden("mainwindow-light", MainWindowWidth, MainWindowHeight,
                () =>
                {
                    viewModel = CreateGoldenMainViewModel(root);
                    return new MainWindow(viewModel);
                },
                afterClose: () => viewModel?.Dispose());
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>MainWindow（深色）：在真实窗口上调用 ThemeService.Apply(Dark) 后渲染（测试宿主没有 Application）。</summary>
    [TestMethod]
    public void MainWindow_Dark_MatchesGolden()
    {
        var root = PrepareGoldenWorkspace("mainwindow-dark");
        try
        {
            MainViewModel? viewModel = null;
            RunGolden("mainwindow-dark", MainWindowWidth, MainWindowHeight,
                () =>
                {
                    viewModel = CreateGoldenMainViewModel(root);
                    return new MainWindow(viewModel);
                },
                afterShow: window =>
                {
                    var theme = new ThemeService();
                    Assert.IsTrue(theme.Apply(ThemeMode.Dark, [window]),
                        $"切换深色主题失败：{theme.LastError}");
                },
                afterClose: () => viewModel?.Dispose());
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>ProjectInspectorEditorView：固定 ProjectItem（依赖 / 脚本 / 配置）的完整编辑面板。</summary>
    [TestMethod]
    public void ProjectInspectorEditor_MatchesGolden()
    {
        var root = PrepareGoldenWorkspace("project-inspector");
        try
        {
            RunGolden("project-inspector", InspectorWidth, InspectorHeight,
                () => CreateGoldenInspectorWindow(root));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>RunHistoryWindow：固定 3 条记录（固定日期/状态/耗时/工程名）。</summary>
    [TestMethod]
    public void RunHistoryWindow_MatchesGolden()
    {
        var root = PrepareGoldenWorkspace("run-history");
        try
        {
            var historyPath = Path.Combine(root, "run-history.json");
            SeedRunHistory(historyPath);

            RunGolden("run-history", RunHistoryWidth, RunHistoryHeight,
                () => new RunHistoryWindow(new RunHistoryService(historyPath)));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>CommandPaletteWindow：固定 6 个命令（含一个不可执行项），打开即选中首项。</summary>
    [TestMethod]
    public void CommandPaletteWindow_MatchesGolden()
    {
        RunGolden("command-palette", PaletteWidth, PaletteHeight, CreateGoldenCommandPaletteWindow);
    }
}
