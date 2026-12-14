using System.Windows;
using System.Windows.Controls;

namespace RepoForge.Controls;

/// <summary>
/// 统一的“图标 + 文字”按钮：图标位、间距、居中、hover/disabled 都由
/// Themes/Controls.xaml 的 IconTextButtonTemplate 决定，窗口里不再手拼 StackPanel。
/// </summary>
public class IconTextButton : Button
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(IconTextButton),
        new PropertyMetadata(string.Empty));

    public string Icon
    {
        get => (string)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }
}
