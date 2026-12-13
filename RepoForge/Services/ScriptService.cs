using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using RepoForge.Models;

namespace RepoForge.Services;

public static class ScriptService
{
    static ScriptService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly Lazy<Encoding> OemEncoding = new(() =>
        Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage));

    /// <summary>解释器 + 参数 + 用什么编码读它的输出。</summary>
    internal readonly record struct ScriptLaunch(string Executor, string Arguments, Encoding OutputEncoding);

    /// <summary>
    /// 按扩展名决定怎么启动脚本。
    /// <para>
    /// 关键：<c>.py</c> / <c>.sh</c> 不是可执行文件，直接 CreateProcess 会抛 Win32Exception
    /// （“不是有效的 Win32 应用程序”）—— 必须交给对应的解释器。
    /// </para>
    /// </summary>
    internal static ScriptLaunch ResolveLaunch(string scriptPath, string args)
    {
        var ext = Path.GetExtension(scriptPath).ToLowerInvariant();
        return ext switch
        {
            ".ps1" => new ScriptLaunch(
                "powershell.exe",
                $"-NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\" {args}".Trim(),
                Encoding.UTF8),

            ".bat" or ".cmd" => new ScriptLaunch(
                "cmd.exe",
                $"/c \"{scriptPath}\" {args}".Trim(),
                // cmd.exe 用系统 OEM 代码页（中文 Windows 是 GBK/936）
                OemEncoding.Value),

            // Python 启动器（C:\Windows\py.exe）比裸 python 更可靠：装多个版本时它也在 PATH 上
            ".py" => new ScriptLaunch(
                FindOnPath("py.exe") ?? FindOnPath("python.exe") ?? "python",
                $"\"{scriptPath}\" {args}".Trim(),
                Encoding.UTF8),

            ".sh" => new ScriptLaunch(
                FindBash() ?? "bash",
                $"\"{scriptPath}\" {args}".Trim(),
                Encoding.UTF8),

            _ => new ScriptLaunch(scriptPath, args, Encoding.UTF8)
        };
    }

    /// <summary>
    /// 找 bash：**优先 Git for Windows 自带的**。
    /// <c>C:\Windows\System32\bash.exe</c> 是 WSL 的 bash，它不认 Windows 路径，
    /// 拿 <c>D:\…\x.sh</c> 去跑必然失败。
    /// </summary>
    internal static string? FindBash(string? programFiles = null)
    {
        var root = programFiles ?? Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files";

        foreach (var relative in new[] { "bin\\bash.exe", "usr\\bin\\bash.exe" })
        {
            var candidate = Path.Combine(root, "Git", relative);
            if (File.Exists(candidate)) return candidate;
        }

        return FindOnPath("bash.exe");
    }

    /// <summary>在 PATH 中查找可执行文件（<paramref name="pathValue"/> 可注入，方便测试），找不到返回 null。</summary>
    internal static string? FindOnPath(string exeName, string? pathValue = null)
    {
        var path = pathValue ?? Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;

        foreach (var dir in path.Split(Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), exeName);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // PATH 里夹了非法字符的目录，跳过
            }
        }

        return null;
    }

    public static async Task<bool> RunScriptAsync(
        ScriptEntry script,
        string configuration,
        string workingDirectory,
        Action<string> onOutput,
        CancellationToken cancellationToken,
        Action<string>? onDetailOutput = null)
    {
        script.Arguments.TryGetValue(configuration, out var args);
        args = string.IsNullOrWhiteSpace(args) ? string.Empty : args.Trim();

        var launch = ResolveLaunch(script.ScriptPath, args);

        var scriptDirectory = Path.GetDirectoryName(script.ScriptPath) ?? workingDirectory;
        var psi = new ProcessStartInfo(launch.Executor, launch.Arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = launch.OutputEncoding,
            StandardErrorEncoding = launch.OutputEncoding,
            WorkingDirectory = scriptDirectory
        };

        Process? process = null;
        try
        {
            process = Process.Start(psi)!;
            ChildProcessRegistry.Track(process);
            process.OutputDataReceived += (_, e) => { if (e.Data != null) { onOutput(e.Data); onDetailOutput?.Invoke(e.Data); } };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) { onOutput($"[ERR] {e.Data}"); onDetailOutput?.Invoke($"[ERR] {e.Data}"); } };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                await process.WaitForExitAsync(cancellationToken);
                return process.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }
        }
        catch (Exception ex)
        {
            onOutput($"[ERR] Failed to start script '{script.Name}': {ex.Message}");
            onDetailOutput?.Invoke($"[ERR] Failed to start script '{script.Name}': {ex.Message}");
            return false;
        }
        finally
        {
            if (process != null) ChildProcessRegistry.Untrack(process);
            process?.Dispose();
        }
    }
}
