using System.Globalization;
using System.Windows.Data;

namespace RepoForge.ViewModels;

/// <summary>把运行历史里的英文操作名翻译成中文；旧历史文件仍然可用。</summary>
public sealed class RunHistoryOperationConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = value as string ?? string.Empty;
        if (text.StartsWith("Template: ", StringComparison.Ordinal))
            return "模板：" + text["Template: ".Length..];
        if (text.StartsWith("模板：", StringComparison.Ordinal)) return text;
        return text switch
        {
            "Build" => "构建",
            "Script Run" => "仅脚本",
            "Git Pull" => "Git 拉取",
            "Git Fetch" => "Git 获取",
            "Git Commit" => "Git 提交",
            "Git Push" => "Git 推送",
            _ => text
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>运行历史状态徽标的显示文案；颜色 Trigger 仍绑定原始状态值。</summary>
public sealed class RunHistoryStatusConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (value as string) switch
        {
            "Success" => "成功",
            "Partial" => "部分成功",
            "Failed" => "失败",
            "Cancelled" => "已取消",
            var text => text ?? string.Empty
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
