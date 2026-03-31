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

        string executor, executorArgs;
        Encoding outputEncoding;
        var ext = Path.GetExtension(script.ScriptPath).ToLowerInvariant();
        if (ext == ".ps1")
        {
            executor = "powershell.exe";
            executorArgs = $"-NonInteractive -ExecutionPolicy Bypass -File \"{script.ScriptPath}\" {args}".Trim();
            outputEncoding = Encoding.UTF8;
        }
        else if (ext is ".bat" or ".cmd")
        {
            executor = "cmd.exe";
            executorArgs = $"/c \"{script.ScriptPath}\" {args}".Trim();
            // cmd.exe uses the system OEM code page (e.g. GBK/936 on Chinese Windows)
            outputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        else
        {
            executor = script.ScriptPath;
            executorArgs = args;
            outputEncoding = Encoding.UTF8;
        }

        var scriptDirectory = Path.GetDirectoryName(script.ScriptPath) ?? workingDirectory;
        var psi = new ProcessStartInfo(executor, executorArgs)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = outputEncoding,
            StandardErrorEncoding = outputEncoding,
            WorkingDirectory = scriptDirectory
        };

        try
        {
            using var process = Process.Start(psi)!;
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
    }
}
