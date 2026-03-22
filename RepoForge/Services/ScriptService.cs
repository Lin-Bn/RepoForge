using System.Diagnostics;
using System.IO;
using System.Text;
using RepoForge.Models;

namespace RepoForge.Services;

public static class ScriptService
{
    public static async Task<bool> RunScriptAsync(
        ScriptEntry script,
        string configuration,
        string workingDirectory,
        Action<string> onOutput,
        CancellationToken cancellationToken)
    {
        script.Arguments.TryGetValue(configuration, out var args);
        args = string.IsNullOrWhiteSpace(args) ? string.Empty : args.Trim();

        string executor, executorArgs;
        var ext = Path.GetExtension(script.ScriptPath).ToLowerInvariant();
        if (ext == ".ps1")
        {
            executor = "powershell.exe";
            executorArgs = $"-NonInteractive -ExecutionPolicy Bypass -File \"{script.ScriptPath}\" {args}".Trim();
        }
        else if (ext is ".bat" or ".cmd")
        {
            executor = "cmd.exe";
            executorArgs = $"/c \"{script.ScriptPath}\" {args}".Trim();
        }
        else
        {
            executor = script.ScriptPath;
            executorArgs = args;
        }

        var scriptDirectory = Path.GetDirectoryName(script.ScriptPath) ?? workingDirectory;
        var psi = new ProcessStartInfo(executor, executorArgs)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = scriptDirectory
        };

        try
        {
            using var process = Process.Start(psi)!;
            process.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) onOutput($"[ERR] {e.Data}"); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        { 
            return false;
        }
        catch (Exception ex)
        {
            onOutput($"[ERR] Failed to start script '{script.Name}': {ex.Message}");
            return false;
        }
    }
}
