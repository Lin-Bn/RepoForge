using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Models;
using RepoForge.Plugins;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;
using ThemeMode = RepoForge.Models.ThemeMode;

namespace RepoForge.Tests;

/// <summary>
/// B5 深色 / 高对比度主题回归：
/// <list type="bullet">
///   <item>三套 token 字典键集合完全一致，颜色只允许出现在 Tokens.*，视图不得出现颜色/字体字面量；</item>
///   <item>Light/Dark 关键 Brush 颜色不同，字体/圆角等版式 token 保持一致；</item>
///   <item><see cref="ThemeService"/> 在真实 Window 上运行时切换（不重启），窗口/文本/按钮画刷立即变化；</item>
///   <item>高对比度关键前景/背景对比度满足 WCAG AA（≥4.5:1）；</item>
///   <item><see cref="AppSettings.ThemeMode"/> 持久化往返、默认 Light、未知值安全回退；</item>
///   <item>重复切换幂等、未知主题不抛异常、切换后新建窗口仍可被套用。</item>
/// </list>
/// </summary>
[TestClass]
public class ThemeModeTests
{
    private const int DefaultTimeoutSeconds = 60;

    private static readonly string[] ModeFiles =
    [
        "Tokens.Light.xaml",
        "Tokens.Dark.xaml",
        "Tokens.HighContrast.xaml"
    ];

    private static readonly string[] ExpectedKeys =
    [
        "AppBackgroundBrush", "SurfaceBrush", "SurfaceAltBrush", "BorderBrush", "InputBorderBrush",
        "TextPrimaryBrush", "TextSecondaryBrush", "AccentBrush", "AccentHoverBrush", "AccentSoftBrush",
        "AccentBorderBrush", "OnAccentBrush", "SuccessBrush", "WarningBrush", "ErrorBrush",
        "SuccessSoftBrush", "WarningSoftBrush", "ErrorSoftBrush", "DangerBrush",
        "ConsoleBackgroundBrush", "ConsoleSurfaceBrush", "ConsoleTextBrush",
        "InfoBrush", "InfoDeepBrush", "InfoSoftBrush", "SelectionFillBrush",
        "VersionPurpleBrush", "VersionPurpleDeepBrush", "VersionPurpleSoftBrush",
        "CloseHoverBrush", "CloseHoverForegroundBrush",
        "InfoColor",
        "AppFontFamily", "IconFontFamily", "MonospaceFontFamily",
        "CardCornerRadius", "ControlCornerRadius"
    ];

    // ── 基础工具 ────────────────────────────────────────────────────────────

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
            $"主题渲染用例未在 {timeoutSeconds}s 内完成——疑似 BAML 加载或 DynamicResource 更新死循环。");
        if (error != null) throw new AssertFailedException(error.Message, error);
    }

    private static ResourceDictionary LoadTokens(string fileName)
    {
        // 测试宿主没有 Application；WPF 的 pack:// 解析器在首次解析窗口 BAML 时才完成注册。
        // 先构造一个空 Window 做一次 WPF 初始化（生产环境由 App/MainWindow 启动完成）。
        _ = new Window();
        return new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/RepoForge;component/Themes/{fileName}")
        };
    }

    private static SolidColorBrush Brush(ResourceDictionary dictionary, string key) =>
        dictionary[key] as SolidColorBrush
        ?? throw new AssertFailedException($"Token '{key}' 应为 SolidColorBrush。");

    private static Color ColorOf(ResourceDictionary dictionary, string key) => Brush(dictionary, key).Color;

    private static Color ColorOf(Brush? brush, string description) =>
        (brush as SolidColorBrush)?.Color
        ?? throw new AssertFailedException($"{description} 应为 SolidColorBrush。");

    /// <summary>WCAG 2.x 相对亮度对比度。</summary>
    private static double ContrastRatio(Color foreground, Color background)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color color) =>
            0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);

        var a = Luminance(foreground);
        var b = Luminance(background);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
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

    private static void ShowAndLayout(Window window)
    {
        window.ShowActivated = false;
        window.Show();
        window.UpdateLayout();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "RepoForge.slnx")))
            dir = dir.Parent;

        Assert.IsNotNull(dir, "找不到 RepoForge.slnx，无法执行主题契约检查。");
        return dir!.FullName;
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* 清理尽力而为 */ }
    }

    // ── 1. 字典契约 ─────────────────────────────────────────────────────────

    [TestMethod]
    public void ModeDictionaries_HaveIdenticalKeySets()
    {
        RunOnSta(() =>
        {
            var dictionaries = ModeFiles.ToDictionary(file => file, LoadTokens);
            var expected = dictionaries[ModeFiles[0]].Keys.Cast<object>().Select(k => (string)k)
                .OrderBy(k => k, StringComparer.Ordinal).ToArray();

            CollectionAssert.AreEquivalent(ExpectedKeys, expected,
                "Tokens.Light.xaml 的键集合应与契约一致（新增 token 需要同步三套字典与测试）。");

            foreach (var (file, dictionary) in dictionaries)
            {
                var keys = dictionary.Keys.Cast<object>().Select(k => (string)k)
                    .OrderBy(k => k, StringComparer.Ordinal).ToArray();
                CollectionAssert.AreEqual(expected, keys,
                    $"{file} 的键集合必须与 Tokens.Light.xaml 完全一致（运行时按 key 就地换值）。");
            }
        });
    }

    [TestMethod]
    public void ModeDictionaries_KeepTypographyAndMetricsIdentical()
    {
        RunOnSta(() =>
        {
            var light = LoadTokens("Tokens.Light.xaml");
            foreach (var file in ModeFiles.Skip(1))
            {
                var other = LoadTokens(file);
                foreach (var key in new[]
                         {
                             "AppFontFamily", "IconFontFamily", "MonospaceFontFamily",
                             "CardCornerRadius", "ControlCornerRadius"
                         })
                {
                    Assert.AreEqual(light[key], other[key],
                        $"{file} 的 {key} 应与浅色一致；主题切换只允许改颜色。");
                }
            }
        });
    }

    [TestMethod]
    public void ModeDictionaries_DeclareOnlyTokens_NoStylesOrFontLiterals()
    {
        var root = RepoRoot();
        var forbidden = new Regex(@"<Style\b|<ControlTemplate\b|FontFamily=""", RegexOptions.IgnoreCase);
        var keyPattern = new Regex(@"x:Key=""(?<key>[^""]+)""");

        foreach (var file in ModeFiles)
        {
            var path = Path.Combine(root, "RepoForge", "Themes", file);
            var text = File.ReadAllText(path);

            Assert.IsFalse(forbidden.IsMatch(text),
                $"{file} 只能声明 token，不能包含 Style/ControlTemplate 或 FontFamily 属性字面量。");

            foreach (Match match in keyPattern.Matches(text))
            {
                var key = match.Groups["key"].Value;
                Assert.IsTrue(
                    key.EndsWith("Brush", StringComparison.Ordinal) ||
                    key.EndsWith("Color", StringComparison.Ordinal) ||
                    key.EndsWith("FontFamily", StringComparison.Ordinal) ||
                    key.EndsWith("CornerRadius", StringComparison.Ordinal),
                    $"{file} 出现非 token 键 '{key}'。");
            }
        }
    }

    [TestMethod]
    public void ViewsAndControls_StillContainNoColorOrFontLiterals()
    {
        var root = RepoRoot();
        var colorLiteral = new Regex(@"#[0-9A-Fa-f]{3,8}\b");
        var fontLiteral = new Regex(@"FontFamily=""(?!\{)");

        var files = new List<string> { Path.Combine(root, "RepoForge", "MainWindow.xaml") };
        files.AddRange(Directory.EnumerateFiles(Path.Combine(root, "RepoForge", "Views"), "*.xaml", SearchOption.AllDirectories));
        files.AddRange(Directory.EnumerateFiles(Path.Combine(root, "RepoForge", "Controls"), "*.xaml", SearchOption.AllDirectories));

        var violations = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var relative = Path.GetRelativePath(root, file);
            violations.AddRange(colorLiteral.Matches(text).Select(m => $"{relative}: 颜色字面量 {m.Value}"));
            if (fontLiteral.IsMatch(text))
                violations.Add($"{relative}: 字体字面量 FontFamily");
        }

        Assert.AreEqual(0, violations.Count,
            "颜色只允许定义在 Themes/Tokens.*.xaml，视图不得写死颜色或字体：" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    // ── 2. 调色板差异与对比度 ───────────────────────────────────────────────

    [TestMethod]
    public void LightAndDark_KeyBrushesDiffer()
    {
        RunOnSta(() =>
        {
            var light = LoadTokens("Tokens.Light.xaml");
            var dark = LoadTokens("Tokens.Dark.xaml");

            foreach (var key in new[]
                     {
                         "AppBackgroundBrush", "SurfaceBrush", "SurfaceAltBrush", "BorderBrush",
                         "InputBorderBrush", "TextPrimaryBrush", "TextSecondaryBrush", "AccentBrush",
                         "OnAccentBrush"
                     })
            {
                Assert.AreNotEqual(ColorOf(light, key), ColorOf(dark, key),
                    $"Light/Dark 的 {key} 必须不同，否则运行时切换不可见。");
            }
        });
    }

    [TestMethod]
    public void HighContrast_KeyTextBackgroundPairs_MeetWcagAa()
    {
        RunOnSta(() =>
        {
            var hc = LoadTokens("Tokens.HighContrast.xaml");
            var pairs = new (string Foreground, string Background)[]
            {
                ("TextPrimaryBrush", "AppBackgroundBrush"),
                ("TextPrimaryBrush", "SurfaceBrush"),
                ("TextPrimaryBrush", "SurfaceAltBrush"),
                ("TextPrimaryBrush", "AccentSoftBrush"),
                ("TextSecondaryBrush", "AppBackgroundBrush"),
                ("TextSecondaryBrush", "SurfaceBrush"),
                ("OnAccentBrush", "AccentBrush"),
                ("SuccessBrush", "AppBackgroundBrush"),
                ("WarningBrush", "AppBackgroundBrush"),
                ("ErrorBrush", "AppBackgroundBrush"),
                ("InfoBrush", "AppBackgroundBrush"),
                ("VersionPurpleBrush", "AppBackgroundBrush"),
                ("CloseHoverForegroundBrush", "CloseHoverBrush")
            };

            foreach (var (foreground, background) in pairs)
            {
                var ratio = ContrastRatio(ColorOf(hc, foreground), ColorOf(hc, background));
                Assert.IsTrue(ratio >= 4.5,
                    $"高对比度 {foreground} 对 {background} 的 WCAG 对比度为 {ratio:F2}:1，低于 4.5:1。");
            }
        });
    }

    // ── 3. 运行时切换（真实 Window，不重启） ───────────────────────────────

    [TestMethod]
    public void ThemeService_SwitchesLiveWindowBrushesWithoutRestart()
    {
        RunOnSta(() =>
        {
            var window = new AboutWindow(Array.Empty<IPlugin>());
            try
            {
                ShowAndLayout(window);

                var light = LoadTokens("Tokens.Light.xaml");
                var dark = LoadTokens("Tokens.Dark.xaml");
                var highContrast = LoadTokens("Tokens.HighContrast.xaml");

                var closeButton = Descendants(window).OfType<Button>()
                    .First(b => b.Content?.ToString() == "关闭");

                Assert.AreEqual(ColorOf(light, "AppBackgroundBrush"), ColorOf(window.Background, "window.Background"),
                    "切换前窗口应使用浅色 AppBackgroundBrush。");
                Assert.AreEqual(ColorOf(light, "SurfaceBrush"), ColorOf(closeButton.Background, "关闭按钮背景"),
                    "切换前按钮应使用浅色 SurfaceBrush。");

                var service = new ThemeService();
                var changes = new List<ThemeMode>();
                service.ThemeChanged += (_, e) => changes.Add(e.NewMode);

                // 不重建窗口：直接切换同一实例。
                Assert.IsTrue(service.Apply(ThemeMode.Dark, [window]), service.LastError);
                window.UpdateLayout();

                Assert.AreEqual(ColorOf(dark, "AppBackgroundBrush"), ColorOf(window.Background, "window.Background"),
                    "深色切换后窗口背景必须立即变化（不能保留旧画刷）。");
                Assert.AreEqual(ColorOf(dark, "TextPrimaryBrush"), ColorOf(window.DescriptionText.Foreground, "说明文字"),
                    "深色切换后文字前景必须来自深色字典。");
                Assert.AreEqual(ColorOf(dark, "TextSecondaryBrush"), ColorOf(window.VersionText.Foreground, "版本文字"),
                    "深色切换后次要文字必须来自深色字典。");
                Assert.AreEqual(ColorOf(dark, "SurfaceBrush"), ColorOf(closeButton.Background, "关闭按钮背景"),
                    "深色切换后按钮背景必须来自深色字典。");
                Assert.AreEqual(ColorOf(dark, "AppBackgroundBrush"),
                    ColorOf((Brush)window.FindResource("AppBackgroundBrush"), "Window.FindResource"),
                    "窗口自己的资源字典必须已就地换值，供后加载的模板/元素解析。");

                // 切到高对比度：黑底白字。
                Assert.IsTrue(service.Apply(ThemeMode.HighContrast, [window]), service.LastError);
                window.UpdateLayout();
                Assert.AreEqual(ColorOf(highContrast, "AppBackgroundBrush"),
                    ColorOf(window.Background, "window.Background"),
                    "高对比度切换后窗口应为黑底。");

                // 切回浅色：已验证反向切换也不会残留深色画刷。
                Assert.IsTrue(service.Apply(ThemeMode.Light, [window]), service.LastError);
                window.UpdateLayout();
                Assert.AreEqual(ColorOf(light, "AppBackgroundBrush"),
                    ColorOf(window.Background, "window.Background"),
                    "切回浅色后窗口背景必须恢复。");

                CollectionAssert.AreEqual(
                    new[] { ThemeMode.Dark, ThemeMode.HighContrast, ThemeMode.Light },
                    changes,
                    "每次真正变化应触发一次 ThemeChanged。");
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void ThemeService_AppliesToAllGivenWindows()
    {
        RunOnSta(() =>
        {
            var first = new AboutWindow(Array.Empty<IPlugin>());
            var second = new AboutWindow(Array.Empty<IPlugin>());
            try
            {
                ShowAndLayout(first);
                ShowAndLayout(second);

                var service = new ThemeService();
                var dark = LoadTokens("Tokens.Dark.xaml");
                Assert.IsTrue(service.Apply(ThemeMode.Dark, [first, second]), service.LastError);

                foreach (var window in new[] { first, second })
                {
                    window.UpdateLayout();
                    Assert.AreEqual(ColorOf(dark, "AppBackgroundBrush"),
                        ColorOf(window.Background, "window.Background"),
                        "所有活动窗口都必须切换到深色，而不是只有当前窗口。");
                }
            }
            finally
            {
                first.Close();
                second.Close();
            }
        });
    }

    [TestMethod]
    public void ThemeService_WindowCreatedAfterSwitch_CanApplyCurrentTheme()
    {
        RunOnSta(() =>
        {
            var service = new ThemeService();
            Assert.IsTrue(service.Apply(ThemeMode.Dark), service.LastError);

            var window = new AboutWindow(Array.Empty<IPlugin>());
            try
            {
                ShowAndLayout(window);
                var dark = LoadTokens("Tokens.Dark.xaml");

                // 新建窗口默认从 Light 字典开始；生产环境的 Loaded 类处理器会调用 ApplyTo，
                // 这里显式调用同一入口，验证“切换后新开窗口”的换肤路径有效。
                Assert.IsTrue(service.ApplyTo(window), service.LastError);
                window.UpdateLayout();

                Assert.AreEqual(ColorOf(dark, "AppBackgroundBrush"),
                    ColorOf(window.Background, "window.Background"),
                    "切换主题后新建的窗口应能套用当前主题。");
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void ThemeService_RepeatedApplyIsIdempotent_AndUnknownFallsBackToLight()
    {
        RunOnSta(() =>
        {
            var window = new AboutWindow(Array.Empty<IPlugin>());
            try
            {
                ShowAndLayout(window);

                var service = new ThemeService();
                var changes = 0;
                service.ThemeChanged += (_, _) => changes++;

                var dark = LoadTokens("Tokens.Dark.xaml");
                Assert.IsTrue(service.Apply(ThemeMode.Dark, [window]), service.LastError);
                window.UpdateLayout();
                var firstBackground = ColorOf(window.Background, "window.Background");
                Assert.AreEqual(ColorOf(dark, "AppBackgroundBrush"), firstBackground);

                // 幂等：同主题再切一次不抛异常、画刷不变、事件不重复。
                Assert.IsTrue(service.Apply(ThemeMode.Dark, [window]), service.LastError);
                window.UpdateLayout();
                Assert.AreEqual(firstBackground, ColorOf(window.Background, "window.Background"));
                Assert.AreEqual(1, changes, "重复应用同一主题不应重复触发 ThemeChanged。");

                // 未知枚举：安全回退浅色（旧 settings.json / 手改值）。
                Assert.IsTrue(service.Apply((ThemeMode)999, [window]), service.LastError);
                window.UpdateLayout();
                Assert.AreEqual(ThemeMode.Light, service.Current,
                    "未知主题值必须安全回退到浅色。");
                Assert.AreEqual(ColorOf(LoadTokens("Tokens.Light.xaml"), "AppBackgroundBrush"),
                    ColorOf(window.Background, "window.Background"));
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void FocusVisualStyle_StillTracksRuntimeTheme()
    {
        RunOnSta(() =>
        {
            var window = new AboutWindow(Array.Empty<IPlugin>());
            try
            {
                ShowAndLayout(window);

                var style = (Style)window.FindResource("AppFocusVisualStyle");
                var setter = style.Setters.OfType<Setter>()
                    .Single(candidate => ReferenceEquals(candidate.Property, Control.TemplateProperty));
                var template = (ControlTemplate)setter.Value;
                var border = (Border)template.LoadContent();

                Assert.AreEqual(ColorOf(LoadTokens("Tokens.Light.xaml"), "AccentBrush"),
                    ColorOf(border.BorderBrush, "焦点框"),
                    "浅色下焦点框应使用 AccentBrush。");

                var service = new ThemeService();
                Assert.IsTrue(service.Apply(ThemeMode.Dark, [window]), service.LastError);
                window.UpdateLayout();

                Assert.AreEqual(ColorOf(LoadTokens("Tokens.Dark.xaml"), "AccentBrush"),
                    ColorOf(border.BorderBrush, "焦点框"),
                    "切换深色后焦点框必须跟随 AccentBrush（FocusVisualStyle 用的是共享 Brush 对象）。");
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void ThemeService_UpdatesUserControlOwnResources()
    {
        RunOnSta(() =>
        {
            // 模拟 ProjectInspectorView 这类“自己合并 AppTheme 的 UserControl”：
            // 它的资源字典独立于宿主窗口，必须被单独遍历到。
            var userControl = new UserControl();
            userControl.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/RepoForge;component/Themes/AppTheme.xaml")
            });
            var border = new Border { Width = 60, Height = 24 };
            border.SetResourceReference(Border.BackgroundProperty, "AppBackgroundBrush");
            userControl.Content = border;

            var window = new Window
            {
                Width = 200,
                Height = 120,
                ShowActivated = false,
                Content = userControl
            };
            try
            {
                // UserControl 自己的 BAML 也依赖 pack 解析器，先做一次 WPF 初始化。
                ShowAndLayout(window);
                var light = LoadTokens("Tokens.Light.xaml");
                var dark = LoadTokens("Tokens.Dark.xaml");
                Assert.AreEqual(ColorOf(light, "AppBackgroundBrush"),
                    ColorOf(border.Background, "UserControl 内 Border"),
                    "浅色下 UserControl 使用自己的 AppTheme。");

                var service = new ThemeService();
                Assert.IsTrue(service.Apply(ThemeMode.Dark, [window]), service.LastError);
                window.UpdateLayout();
                Assert.AreEqual(ColorOf(dark, "AppBackgroundBrush"),
                    ColorOf(border.Background, "UserControl 内 Border"),
                    "切换主题时必须遍历窗口内 UserControl 自己的资源字典，不能只改窗口资源。");

                // 模拟 Loaded 类处理器：主题切换后新建的 UserControl 由 ApplyTo 套用当前主题。
                var laterUserControl = new UserControl();
                laterUserControl.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/RepoForge;component/Themes/AppTheme.xaml")
                });
                var laterBorder = new Border { Width = 60, Height = 24 };
                laterBorder.SetResourceReference(Border.BackgroundProperty, "AppBackgroundBrush");
                laterUserControl.Content = laterBorder;

                Assert.IsTrue(service.ApplyTo(laterUserControl), service.LastError);
                Assert.AreEqual(ColorOf(dark, "AppBackgroundBrush"),
                    ColorOf(laterBorder.Background, "后加载 UserControl 内 Border"),
                    "主题切换后新建的 UserControl 应能通过 ApplyTo 套用当前主题。");
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void ThemeService_ThemesDefaultListAndTreeContainers()
    {
        RunOnSta(() =>
        {
            // WPF 的 ListView/ListBox/TreeView 默认背景来自系统窗口色（白色）。
            // 深色主题下如果不在 AppTheme 里补默认样式，主窗口左栏/运行历史会残留白底。
            var light = LoadTokens("Tokens.Light.xaml");
            var dark = LoadTokens("Tokens.Dark.xaml");
            var listView = new ListView { Height = 40 };
            var listBox = new ListBox { Height = 40 };
            var treeView = new TreeView { Height = 40 };
            var window = new Window
            {
                Width = 240,
                Height = 220,
                ShowActivated = false,
                Content = new StackPanel { Children = { listView, listBox, treeView } },
                Resources = new ResourceDictionary
                {
                    MergedDictionaries =
                    {
                        new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/RepoForge;component/Themes/AppTheme.xaml")
                        }
                    }
                }
            };
            try
            {
                ShowAndLayout(window);

                Assert.AreEqual(ColorOf(light, "SurfaceBrush"),
                    ColorOf(listView.Background, "ListView.Background"));
                Assert.AreEqual(ColorOf(light, "SurfaceBrush"),
                    ColorOf(listBox.Background, "ListBox.Background"));
                Assert.AreEqual(ColorOf(light, "SurfaceBrush"),
                    ColorOf(treeView.Background, "TreeView.Background"));

                var service = new ThemeService();
                Assert.IsTrue(service.Apply(ThemeMode.Dark, [window]), service.LastError);
                window.UpdateLayout();

                Assert.AreEqual(ColorOf(dark, "SurfaceBrush"),
                    ColorOf(listView.Background, "ListView.Background"),
                    "深色主题下 ListView 不能保留系统白底。");
                Assert.AreEqual(ColorOf(dark, "SurfaceBrush"),
                    ColorOf(listBox.Background, "ListBox.Background"),
                    "深色主题下 ListBox 不能保留系统白底。");
                Assert.AreEqual(ColorOf(dark, "SurfaceBrush"),
                    ColorOf(treeView.Background, "TreeView.Background"),
                    "深色主题下 TreeView 不能保留系统白底。");
            }
            finally { window.Close(); }
        });
    }

    // ── 4. 持久化 / MainViewModel 接线 ──────────────────────────────────────

    [TestMethod]
    public void AppSettings_ThemeMode_DefaultsToLightAndRoundTrips()
    {
        var dir = NewTempDir();
        try
        {
            var config = new ProjectConfigService(dir);

            Assert.AreEqual(ThemeMode.Light, new AppSettings().ThemeMode,
                "新安装默认应为浅色主题。");
            Assert.AreEqual(ThemeMode.Light, config.LoadSettings().ThemeMode,
                "没有 settings.json 时应回退浅色。");

            Assert.IsTrue(config.SaveSettings(new AppSettings { ThemeMode = ThemeMode.Dark }));
            Assert.AreEqual(ThemeMode.Dark, config.LoadSettings().ThemeMode,
                "深色主题必须能持久化并读回。");

            Assert.IsTrue(config.SaveSettings(new AppSettings { ThemeMode = ThemeMode.HighContrast }));
            Assert.AreEqual(ThemeMode.HighContrast, config.LoadSettings().ThemeMode,
                "高对比度主题必须能持久化并读回。");
        }
        finally { TryDelete(dir); }
    }

    [TestMethod]
    public void MainViewModel_ThemeMode_SavesAndAppliesImmediately()
    {
        var root = NewTempDir();
        var legacy = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacy);
        try
        {
            var fake = new RecordingThemeService();
            using (var vm = new MainViewModel(new WorkspaceService(root, legacy), fake))
            {
                Assert.AreEqual(ThemeMode.Light, vm.ThemeMode);
                Assert.IsTrue(fake.Applied.Contains(ThemeMode.Light),
                    "启动时应把已保存主题（默认浅色）应用到 ThemeService。");

                fake.Applied.Clear();
                vm.ThemeMode = ThemeMode.Dark;

                Assert.AreEqual(ThemeMode.Dark, vm.ThemeMode);
                CollectionAssert.Contains(fake.Applied, ThemeMode.Dark,
                    "属性 setter 必须立即调用 ThemeService 切换，而不是等重启。");
                Assert.AreEqual(ThemeMode.Dark,
                    new ProjectConfigService(vm.CurrentWorkspace!.Directory).LoadSettings().ThemeMode,
                    "属性 setter 必须同步持久化主题。");
            }

            // 重新构造 = 模拟重启：应从 settings.json 恢复深色并应用到 ThemeService。
            var restartFake = new RecordingThemeService();
            using (var restarted = new MainViewModel(new WorkspaceService(root, legacy), restartFake))
            {
                Assert.AreEqual(ThemeMode.Dark, restarted.ThemeMode,
                    "重启后应恢复已保存主题。");
                Assert.IsTrue(restartFake.Applied.Contains(ThemeMode.Dark),
                    "启动阶段必须应用已保存主题。");

                // 未知值安全回退并写回合法值。
                restarted.ThemeMode = (ThemeMode)42;
                Assert.AreEqual(ThemeMode.Light, restarted.ThemeMode);
                Assert.AreEqual(ThemeMode.Light,
                    new ProjectConfigService(restarted.CurrentWorkspace!.Directory).LoadSettings().ThemeMode,
                    "未知主题值不得写回 settings.json。");
            }

            CollectionAssert.AreEqual(
                new[] { ThemeMode.Light, ThemeMode.Dark, ThemeMode.HighContrast },
                ThemeModes.All.ToArray(),
                "主题菜单应提供三档明确主题。");
        }
        finally { TryDelete(root); }
    }

    private sealed class RecordingThemeService : IThemeService
    {
        public ThemeMode Current { get; private set; } = ThemeMode.Light;
        public string? LastError => null;
        public List<ThemeMode> Applied { get; } = [];

        public bool Apply(ThemeMode mode)
        {
            Current = mode;
            Applied.Add(mode);
            return true;
        }
    }
}
