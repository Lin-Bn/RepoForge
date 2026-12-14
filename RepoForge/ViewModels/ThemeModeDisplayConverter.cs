using System.Globalization;
using System.Windows.Data;
using RepoForge.Models;
using RepoForge.Services;

namespace RepoForge.ViewModels;

/// <summary>主题枚举 → 中文显示名（浅色 / 深色 / 高对比度）。</summary>
public sealed class ThemeModeDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is ThemeMode mode ? ThemeModes.GetDisplayName(mode) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string text) return ThemeMode.Light;
        return ThemeModes.All.FirstOrDefault(mode => ThemeModes.GetDisplayName(mode) == text);
    }
}
