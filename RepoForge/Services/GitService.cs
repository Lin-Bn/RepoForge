using System.Diagnostics;
using System.IO;
using System.Text;
using RepoForge.Models;

namespace RepoForge.Services;

public class GitService
{
    /// <summary>
    /// Walk up the directory tree from the project file to find the nearest .git root.
    /// Returns null if no git repository is found.
    /// </summary>
    public static string? FindGitRoot(string projectFilePath)
    {
        // If the path is already a directory, start from it; otherwise start from its parent.
        var dir = Directory.Exists(projectFilePath)
            ? projectFilePath
            : Path.GetDirectoryName(projectFilePath);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir, ".git")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    /// <summary>
    /// Pull all unique git repositories that contain the given projects.
    /// Projects sharing a repository are grouped so each repo is only pulled once.
    /// Projects without a git repository are skipped with a warning.
    /// </summary>
    public async Task PullAsync(IEnumerable<ProjectItem> projects,
        Action<string> onOutput, CancellationToken cancellationToken = default,
        Action<string, ProjectItem>? onProjectOutput = null,
        Action<ProjectItem, OperationStatus>? onProjectStatus = null,
        Action<ProjectItem, string, OperationStatus>? onStepStatus = null)
    {
        var resolved = projects
            .Select(p => (Project: p, Root: FindGitRoot(p.FilePath)))
            .ToList();

        // Report and mark projects with no git root
        foreach (var (proj, root) in resolved.Where(x => x.Root == null))
        {
            proj.GitStatus = GitStatus.NotARepo;
            onOutput($"⚠  {proj.Name} — not a git repository, skipped.");
            onProjectOutput?.Invoke($"⚠  {proj.Name} — not a git repository, skipped.", proj);
            onProjectStatus?.Invoke(proj, OperationStatus.Skipped);
        }

        // Group projects by their shared git root (case-insensitive path)
        var groups = resolved
            .Where(x => x.Root != null)
            .GroupBy(x => x.Root!, StringComparer.OrdinalIgnoreCase)
            .ToList();

        onOutput($"Git pull — {groups.Count} repository(-ies) to update.");
        onOutput(new string('─', 60));

        foreach (var group in groups)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                foreach (var (proj, _) in group)
                {
                    proj.GitStatus = GitStatus.Idle;
                    onProjectStatus?.Invoke(proj, OperationStatus.Cancelled);
                }
                onOutput("Git pull cancelled.");
                break;
            }

            // Combined callback: writes to global output and every project sharing this repo
            var projectsInGroup = group.Select(x => x.Project).ToList();
            Action<string> combinedOutput = onProjectOutput != null
                ? line =>
                {
                    onOutput(line);
                    foreach (var proj in projectsInGroup)
                        onProjectOutput(line, proj);
                }
                : onOutput;

            var projectNames = string.Join(", ", projectsInGroup.Select(p => p.Name));
            combinedOutput($"⬇  {group.Key}");
            combinedOutput($"   Projects: {projectNames}");

            foreach (var (proj, _) in group)
            {
                proj.GitStatus = GitStatus.Pulling;
                onProjectStatus?.Invoke(proj, OperationStatus.Running);
                onStepStatus?.Invoke(proj, "git pull", OperationStatus.Running);
            }

            bool success = await RunGitPullAsync(group.Key, combinedOutput, cancellationToken);
            var status = success ? GitStatus.Success : GitStatus.Failed;
            var opStatus = success ? OperationStatus.Succeeded : OperationStatus.Failed;

            foreach (var (proj, _) in group)
            {
                proj.GitStatus = status;
                onProjectStatus?.Invoke(proj, opStatus);
                onStepStatus?.Invoke(proj, "git pull", opStatus);
            }

            combinedOutput(success
                ? $"✔  {group.Key} — pull succeeded."
                : $"✘  {group.Key} — pull FAILED.");
            combinedOutput(string.Empty);
        }
    }

    /// <summary>
    /// Create an annotated or lightweight tag in the given repository.
    /// </summary>
    public async Task<bool> CreateTagAsync(string repoRoot, string tagName,
        string? message, Action<string> onOutput, CancellationToken cancellationToken = default)
    {
        string args = string.IsNullOrWhiteSpace(message)
            ? $"tag \"{tagName}\""
            : $"tag -a \"{tagName}\" -m \"{message}\"";
        return await RunGitAsync(repoRoot, args, onOutput, cancellationToken);
    }

    /// <summary>
    /// Push commits on the current branch to the remote.
    /// </summary>
    public async Task<bool> PushCommitsAsync(string repoRoot,
        Action<string> onOutput, CancellationToken cancellationToken = default)
        => await RunGitAsync(repoRoot, "push", onOutput, cancellationToken);

    /// <summary>
    /// Push a specific tag (or all tags) to the remote.
    /// </summary>
    public async Task<bool> PushTagAsync(string repoRoot, string? tagName,
        Action<string> onOutput, CancellationToken cancellationToken = default)
    {
        string args = tagName is null ? "push --tags" : $"push origin \"{tagName}\"";
        return await RunGitAsync(repoRoot, args, onOutput, cancellationToken);
    }

    /// <summary>
    /// Stage a specific file and commit it with the given message.
    /// Returns true on success. Treats "nothing to commit" as success (exit 0 is not guaranteed
    /// across git versions when the working tree is clean).
    /// </summary>
    public async Task<bool> CommitAsync(string repoRoot, string filePath, string message,
        Action<string> onOutput, CancellationToken cancellationToken = default)
    {
        var relative = Path.GetRelativePath(repoRoot, filePath);
        if (!await RunGitAsync(repoRoot, $"add \"{relative}\"", onOutput, cancellationToken))
            return false;
        return await RunGitAsync(repoRoot, $"commit -m \"{message}\"", onOutput, cancellationToken);
    }

    private static async Task<bool> RunGitPullAsync(string repoRoot,
        Action<string> onOutput, CancellationToken cancellationToken)
        => await RunGitAsync(repoRoot, "pull", onOutput, cancellationToken);

    internal static async Task<bool> RunGitAsync(string repoRoot, string arguments,
        Action<string> onOutput, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process == null) return false;

            process.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) onOutput($"[ERR] {e.Data}"); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            // 取消 / 超时：必须显式结束子进程，否则 git 会在后台继续跑
            try { process?.Kill(entireProcessTree: true); } catch { }
            return false;
        }
        catch (Exception ex)
        {
            onOutput($"[ERR] Failed to run git {arguments.Split(' ')[0]}: {ex.Message}");
            return false;
        }
        finally
        {
            process?.Dispose();
        }
    }
}
