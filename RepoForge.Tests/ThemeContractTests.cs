using System.IO;
using System.Text.RegularExpressions;

namespace RepoForge.Tests;

/// <summary>
/// 控件单一来源守卫：视图 XAML 只能引用 Tokens/Controls/AppTheme，
/// 不允许再出现颜色字面量或本地 ControlTemplate。
/// </summary>
[TestClass]
public class ThemeContractTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "RepoForge.slnx")))
            dir = dir.Parent;
        Assert.IsNotNull(dir, "找不到 RepoForge.slnx，无法执行主题守卫。");
        return dir!.FullName;
    }

    private static IEnumerable<string> ViewXamlFiles()
    {
        var root = RepoRoot();
        yield return Path.Combine(root, "RepoForge", "MainWindow.xaml");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "RepoForge", "Views"), "*.xaml", SearchOption.AllDirectories))
            yield return file;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "RepoForge", "Controls"), "*.xaml", SearchOption.AllDirectories))
            yield return file;
    }

    [TestMethod]
    public void Views_DoNotDeclareColorLiteralsOrLocalControlTemplates()
    {
        var colorLiteral = new Regex(@"#[0-9A-Fa-f]{3,8}\b");
        var controlTemplate = new Regex(@"<ControlTemplate\b", RegexOptions.IgnoreCase);
        var fontLiteral = new Regex(@"FontFamily=""(?!\{)");
        var localBaseStyle = new Regex(
            @"<Style\b[^>]*TargetType=""(Button|TextBox|ComboBox|CheckBox|ToggleButton|TabItem)""[^>]*>",
            RegexOptions.IgnoreCase);
        var violations = new List<string>();

        foreach (var file in ViewXamlFiles())
        {
            var relative = Path.GetRelativePath(RepoRoot(), file);
            var text = File.ReadAllText(file);
            foreach (Match match in colorLiteral.Matches(text))
                violations.Add($"{relative}: 颜色字面量 {match.Value}");
            if (controlTemplate.IsMatch(text))
                violations.Add($"{relative}: 本地 ControlTemplate");
            if (fontLiteral.IsMatch(text))
                violations.Add($"{relative}: 字体字面量 FontFamily");
            foreach (Match match in localBaseStyle.Matches(text))
                if (!match.Value.Contains("BasedOn=", StringComparison.Ordinal))
                    violations.Add($"{relative}: 局部基础控件 Style 缺少 BasedOn -> {match.Value.Trim()}");
        }

        Assert.AreEqual(0, violations.Count,
            "视图 XAML 必须使用 Themes 中的资源；请把颜色/控件模板移到 Tokens/Controls，局部样式必须 BasedOn 全局样式：" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [TestMethod]
    public void SharedControlContract_Exists()
    {
        var root = RepoRoot();
        var controls = File.ReadAllText(Path.Combine(root, "RepoForge", "Themes", "Controls.xaml"));
        foreach (var key in new[]
                 {
                     "PrimaryButtonStyle", "SecondaryButtonStyle", "GhostButtonStyle",
                     "IconTextButtonTemplate", "IconTextButtonStyle", "PrimaryIconTextButtonStyle",
                     "CardBorderStyle", "InfoCardStyle", "WarningCardStyle", "ConsoleBorderStyle",
                     "AppPageTitleText", "AppSectionTitleText", "AppCaptionText", "AppMutedText",
                     "AppSplitterStyle", "TitleBarButtonStyle"
                 })
            StringAssert.Contains(controls, $"x:Key=\"{key}\"", $"公共控件层缺少 {key}。");
    }

    [TestMethod]
    public void EveryWindow_UsesSharedWindowStyle()
    {
        var root = RepoRoot();
        var windows = new[] { Path.Combine(root, "RepoForge", "MainWindow.xaml") }
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "RepoForge", "Views"), "*.xaml", SearchOption.AllDirectories));
        foreach (var file in windows)
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("<Window ", StringComparison.Ordinal)) continue;
            StringAssert.Contains(text, "Style=\"{DynamicResource AppWindowStyle}\"",
                $"{Path.GetFileName(file)} 必须使用公共 AppWindowStyle。");
        }
    }

    /// <summary>
    /// 原生 chrome 守卫：主题层必须用纵向/横向 ScrollBar 模板与 Separator 样式把系统默认亮色挡在外面，
    /// 且滚动条两端翻页按钮仍绑定真实 ScrollBar 命令（不能为了去亮块把滚动交互弄坏）。
    /// </summary>
    [TestMethod]
    public void AppTheme_DeclaresThemedScrollBarAndSeparator()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "RepoForge", "Themes", "AppTheme.xaml"));

        foreach (var key in new[]
                 {
                     "AppScrollBarVerticalTemplate", "AppScrollBarHorizontalTemplate",
                     "AppScrollBarThumbStyle", "AppScrollBarPageButtonStyle"
                 })
            StringAssert.Contains(text, $"x:Key=\"{key}\"", $"AppTheme 缺少滚动条部件 {key}。");

        StringAssert.Contains(text, "TargetType=\"ScrollBar\"", "AppTheme 缺少隐式 ScrollBar 样式。");
        StringAssert.Contains(text, "TargetType=\"Separator\"", "AppTheme 缺少隐式 Separator 样式。");

        Assert.AreEqual(2,
            Regex.Matches(text, @"x:Name=""PART_Track""").Count,
            "纵向/横向 ScrollBar 模板都必须包含 PART_Track（否则 ScrollBar 无法驱动 Thumb）。");

        foreach (var command in new[] { "PageUpCommand", "PageDownCommand", "PageLeftCommand", "PageRightCommand" })
            StringAssert.Contains(text, command, $"滚动条翻页按钮必须绑定 {command}。");

        foreach (var key in new[]
                 {
                     "ScrollBarTrackBrush", "ScrollBarThumbBrush", "ScrollBarThumbHoverBrush",
                     "ScrollBarThumbPressedBrush", "SeparatorBrush"
                 })
            StringAssert.Contains(text, key, $"AppTheme 应引用原生 chrome token {key}。");

        // 亮块来自 WPF 默认系统色；主题层不允许把这些值重新写死。
        Assert.IsFalse(text.Contains("#F0F0F0", StringComparison.OrdinalIgnoreCase),
            "AppTheme 不应写死默认亮色 #F0F0F0。");
        Assert.IsFalse(text.Contains("#CDCDCD", StringComparison.OrdinalIgnoreCase),
            "AppTheme 不应写死默认亮色 #CDCDCD。");
    }
}
