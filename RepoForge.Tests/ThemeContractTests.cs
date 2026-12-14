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
}
