namespace RepoForge.Models;

public enum OutputLineType
{
    Normal,
    Error,
    Warning,
    Success,
    Heading,
    Info,
    Separator,
    Empty
}

public class OutputLine
{
    public string Text { get; }
    public OutputLineType Type { get; }

    public OutputLine(string text, OutputLineType type)
    {
        Text = text;
        Type = type;
    }

    public static OutputLine From(string text) => new(text, Classify(text));

    private static OutputLineType Classify(string text)
    {
        if (string.IsNullOrEmpty(text))
            return OutputLineType.Empty;

        if (text.Length >= 5 && text.All(c => c == '─'))
            return OutputLineType.Separator;

        if (text.StartsWith("[ERR]") || text.StartsWith("[ERROR]") ||
            text.Contains("✘") ||
            text.Contains(" FAILED") ||
            (text.Contains(": error ", StringComparison.OrdinalIgnoreCase) &&
             !text.TrimStart().StartsWith("0 ")))
            return OutputLineType.Error;

        if (text.Contains("⏭") ||
            (text.Contains(": warning ", StringComparison.OrdinalIgnoreCase) &&
             !text.TrimStart().StartsWith("0 ")))
            return OutputLineType.Warning;

        if (text.Contains("✔") ||
            text.Contains(" succeeded.") ||
            text.StartsWith("Build succeeded"))
            return OutputLineType.Success;

        if (text.StartsWith("▶  Building:") ||
            text.StartsWith("Running scripts for:") ||
            text.StartsWith("Build order:") ||
            text.StartsWith("Rebuild order:"))
            return OutputLineType.Heading;

        if (text.StartsWith("📜") ||
            text.StartsWith("Build complete") ||
            text.StartsWith("Rebuild complete") ||
            text.StartsWith("Git"))
            return OutputLineType.Info;

        return OutputLineType.Normal;
    }
}
