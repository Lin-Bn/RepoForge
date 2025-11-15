using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace RepoForge.Converters
{
    // 将日志行文本解析出 [Level] 并返回对应的 Brush
    public class LogColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var text = value as string;
            if (string.IsNullOrEmpty(text)) return Brushes.Black;

            var level = ParseLevel(text);
            return level switch
            {
                "TRACE" => Brushes.Gray,
                "DEBUG" => Brushes.DarkGray,
                "INFO" => Brushes.Black,
                "WARN" => Brushes.Orange,
                "ERROR" => Brushes.Red,
                "FATAL" => Brushes.DarkRed,
                _ => Brushes.Black
            };
        }

        // 期望日志格式为 "[yyyy-MM-dd HH:mm:ss] [Level] message" 或类似
        private static string ParseLevel(string text)
        {
            try
            {
                // 找到第一个 ] 之后的第一个 [ 和对应 ]
                var firstClose = text.IndexOf(']');
                if (firstClose < 0) return string.Empty;
                var secondOpen = text.IndexOf('[', firstClose + 1);
                if (secondOpen < 0) return string.Empty;
                var secondClose = text.IndexOf(']', secondOpen + 1);
                if (secondClose < 0) return string.Empty;
                var level = text.Substring(secondOpen + 1, secondClose - secondOpen - 1);
                return level.Trim().ToUpperInvariant();
            }
            catch
            {
                return string.Empty;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    // 另一个简单转换器：根据级别调整 FontWeight（Error/Fatal -> Bold）
    public class LogFontWeightConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var text = value as string;
            if (string.IsNullOrEmpty(text)) return System.Windows.FontWeights.Normal;
            var level = LogColorConverter_ParseLevel(text);
            return (level == "ERROR" || level == "FATAL" || level == "WARN") ? System.Windows.FontWeights.SemiBold : System.Windows.FontWeights.Normal;
        }

        private static string LogColorConverter_ParseLevel(string text)
        {
            try
            {
                var firstClose = text.IndexOf(']');
                if (firstClose < 0) return string.Empty;
                var secondOpen = text.IndexOf('[', firstClose + 1);
                if (secondOpen < 0) return string.Empty;
                var secondClose = text.IndexOf(']', secondOpen + 1);
                if (secondClose < 0) return string.Empty;
                var level = text.Substring(secondOpen + 1, secondClose - secondOpen - 1);
                return level.Trim().ToUpperInvariant();
            }
            catch { return string.Empty; }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}