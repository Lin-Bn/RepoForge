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
    public async Task BuildAsync(IEnumerable<ProjectItem> orderedProjects,
        Action<string> onOutput, CancellationToken cancellationToken = default, bool rebuild = false)
    {
        foreach (var project in orderedProjects)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                project.BuildStatus = BuildStatus.Skipped;
                onOutput($"⏭  {project.Name} — skipped.");
                continue;
            }

            project.BuildStatus = BuildStatus.Building;
            onOutput($"▶  Building: {project.Name}");

            bool success = await BuildProjectAsync(project.FilePath, project.SelectedConfiguration, onOutput, cancellationToken, rebuild);
            project.BuildStatus = success ? BuildStatus.Success : BuildStatus.Failed;
            onOutput(success
                ? $"✔  {project.Name} — succeeded."
                : $"✘  {project.Name} — FAILED.");

            if (success)
            {
                var workDir = Path.GetDirectoryName(project.FilePath) ?? string.Empty;
                foreach (var script in project.Scripts.Where(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath)))
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    onOutput($"📜  Running script '{script.Name}'...");
                    bool scriptOk = await ScriptService.RunScriptAsync(script, project.SelectedConfiguration, workDir, onOutput, cancellationToken);
                    if (scriptOk)
                        onOutput($"✔  Script '{script.Name}' — succeeded.");
                    else
                    {
                        onOutput($"✘  Script '{script.Name}' — FAILED.");
                        project.BuildStatus = BuildStatus.Failed;
                        success = false;
                        break;
                    }
                }
            }

            onOutput(string.Empty);

            if (!success) break;
        }
    }

    private static async Task<bool> BuildProjectAsync(string filePath, string configuration,
        Action<string> onOutput, CancellationToken cancellationToken, bool rebuild = false)
    {
        var parts = configuration.Split('|');
        string config   = parts[0].Trim();
        string platform = parts.Length > 1 ? parts[1].Trim() : "Any CPU";
        string target   = rebuild ? "/t:Rebuild" : string.Empty;
        string args = $"\"{filePath}\" /p:Configuration=\"{config}\" /p:Platform=\"{platform}\" {target} /nologo /verbosity:minimal".Trim();

        var psi = new ProcessStartInfo(_msBuildExe.Value, args)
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
            onOutput($"[ERR] Failed to start build: {ex.Message}");
            return false;
        }
    }
}
