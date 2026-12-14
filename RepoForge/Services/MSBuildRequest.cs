using System.Text;

namespace RepoForge.Services;

/// <summary>
/// 一次 MSBuild 调用的完整参数（由节点配置 <c>MSBuildNodeConfig</c> 映射而来）。
/// 把"能设置什么"集中到一处，便于拼装命令行与单测。
/// </summary>
public sealed record MSBuildRequest
{
    public required string FilePath { get; init; }

    public string Configuration { get; init; } = "Debug";
    public string Platform { get; init; } = "Any CPU";

    /// <summary>MSBuild 目标：Build / Rebuild / Clean / Publish / Pack / Restore。</summary>
    public string Target { get; init; } = "Build";

    /// <summary>日志详细级别：minimal / normal / detailed / diagnostic。</summary>
    public string Verbosity { get; init; } = "minimal";

    /// <summary>常用布尔开关（有限集合，由界面多选产生），如 <c>/m</c>、<c>/restore</c>、<c>/bl</c>。</summary>
    public IReadOnlyList<string> Switches { get; init; } = [];

    /// <summary>
    /// 额外原生参数（自由输入）。用于无界场景，例如 <c>/p:WarningLevel=4</c>、
    /// <c>/p:PlatformToolset=v143</c>——属性名与取值都无法穷举，故保留文本输入。
    /// </summary>
    public string? ExtraArguments { get; init; }

    /// <summary>输出目录，映射为 <c>/p:OutputPath=</c>。</summary>
    public string? OutputDirectory { get; init; }

    /// <summary>超时秒数；<c>&lt;= 0</c> 表示不限制。</summary>
    /// <summary>0 = 不超时（默认）；正整数时由 BuildService 在超时后结束进程树。</summary>
    public int TimeoutSeconds { get; init; }

    /// <summary>按上述参数拼装 MSBuild 命令行。</summary>
    public string ToArguments()
    {
        var args = new StringBuilder();
        args.Append('"').Append(FilePath).Append('"');
        args.Append(" /t:").Append(string.IsNullOrWhiteSpace(Target) ? "Build" : Target.Trim());
        args.Append(" /p:Configuration=\"").Append(Configuration).Append('"');
        args.Append(" /p:Platform=\"").Append(Platform).Append('"');

        if (!string.IsNullOrWhiteSpace(OutputDirectory))
            args.Append(" /p:OutputPath=\"").Append(OutputDirectory).Append('"');

        args.Append(" /nologo /verbosity:").Append(
            string.IsNullOrWhiteSpace(Verbosity) ? "minimal" : Verbosity.Trim());

        foreach (var sw in Switches)
            if (!string.IsNullOrWhiteSpace(sw))
                args.Append(' ').Append(sw.Trim());

        if (!string.IsNullOrWhiteSpace(ExtraArguments))
            args.Append(' ').Append(ExtraArguments.Trim());

        return args.ToString();
    }
}
