using System.Globalization;
using System.Windows.Data;
using RepoForge.Pipeline;

namespace RepoForge.ViewModels;

/// <summary>
/// 将 <see cref="StageExecutionMode"/> 枚举值转换为用户友好的显示名称。
/// </summary>
[ValueConversion(typeof(StageExecutionMode), typeof(string))]
public sealed class StageExecutionModeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is StageExecutionMode mode ? mode switch
        {
            StageExecutionMode.Sequential      => "Sequential",
            StageExecutionMode.Parallel        => "Parallel",
            StageExecutionMode.ParallelBounded => "Parallel (limited)",
            _                                  => value.ToString() ?? string.Empty
        } : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string s ? s switch
        {
            "Sequential"         => StageExecutionMode.Sequential,
            "Parallel"           => StageExecutionMode.Parallel,
            "Parallel (limited)" => StageExecutionMode.ParallelBounded,
            _                    => StageExecutionMode.Sequential
        } : StageExecutionMode.Sequential;
}

/// <summary>
/// 当 <see cref="StageExecutionMode"/> 为 <see cref="StageExecutionMode.ParallelBounded"/> 时返回 Visible，否则 Collapsed。
/// </summary>
[ValueConversion(typeof(StageExecutionMode), typeof(System.Windows.Visibility))]
public sealed class ParallelBoundedVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is StageExecutionMode.ParallelBounded
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
