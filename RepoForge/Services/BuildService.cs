using System.Diagnostics;
using System.IO;
using System.Text;
using RepoForge.Models;

namespace RepoForge.Services;

public class BuildService
{
    private static readonly Lazy<string> _msBuildExe = new(ResolveMsBuild);

    private static string ResolveMsBuild()
    {
        var vswhere = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");

        if (File.Exists(vswhere))
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo(
                    vswhere,
                    "-latest -requires Microsoft.Component.MSBuild -find MSBuild\\**\\Bin\\MSBuild.exe")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                })!;
                var output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit();
                var path = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                                 .FirstOrDefault();
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    return path;
            }
            catch { }
        }

        return "msbuild"; // fallback: 已在 PATH 中（如 Developer Command Prompt）
    }
    /// <summary>按节点配置（目标 / 详细级别 / 额外开关 / 输出目录 / 超时）执行一次 MSBuild。</summary>
    public static Task<bool> BuildProjectAsync(MSBuildRequest request,
        Action<string> onOutput, CancellationToken cancellationToken = default)
        => RunMsBuildAsync(request.ToArguments(), onOutput, cancellationToken, request.TimeoutSeconds);

    /// <summary>[兼容] 以 "配置|平台" 形式执行一次 MSBuild（旧调用点使用）。</summary>
    public static Task<bool> BuildProjectAsync(string filePath, string configuration,
        Action<string> onOutput, CancellationToken cancellationToken, bool rebuild = false)
    {
        var parts = configuration.Split('|');
        return BuildProjectAsync(new MSBuildRequest
        {
            FilePath = filePath,
            Configuration = parts[0].Trim(),
            Platform = parts.Length > 1 ? parts[1].Trim() : "Any CPU",
            Target = rebuild ? "Rebuild" : "Build"
        }, onOutput, cancellationToken);
    }

    private static async Task<bool> RunMsBuildAsync(string arguments, Action<string> onOutput,
        CancellationToken cancellationToken, int timeoutSeconds)
    {
        var psi = new ProcessStartInfo(_msBuildExe.Value, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        try
        {
            using var process = Process.Start(psi)!;
            process.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) onOutput($"[ERR] {e.Data}"); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeoutSeconds > 0) timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
                return process.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                if (!cancellationToken.IsCancellationRequested)
                    onOutput($"[ERR] Build timed out after {timeoutSeconds}s — process killed.");
                return false;
            }
        }
        catch (Exception ex)
        {
            onOutput($"[ERR] Failed to start build: {ex.Message}");
            return false;
        }
    }
}
