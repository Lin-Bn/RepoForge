using System.Globalization;
using System.Windows.Data;

namespace RepoForge.Controls;

/// <summary>
/// 右侧菜单弹层右对齐：把 Popup 的左边缘从菜单项左侧移回
/// （菜单项宽度 - 弹层宽度），避免在窗口右边缘被裁掉。
/// 非右侧菜单返回 0，保持原来的左对齐。
/// </summary>
public sealed class PopupRightAlignConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 3 || values[2] as string != "MenuRight") return 0d;
        if (values[0] is not double itemWidth || values[1] is not double popupWidth) return 0d;
        if (popupWidth <= 0 || itemWidth <= 0) return 0d;
        return itemWidth - popupWidth + 6;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
