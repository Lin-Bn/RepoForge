using System.Collections.ObjectModel;
using System.Windows.Data;
using System.Windows.Input;
using RepoForge.Models;
using RepoForge.Services;

namespace RepoForge.ViewModels;

/// <summary>A single row shown in the Apply confirmation dialog.</summary>
public sealed record RepoApplyRow(string RepoName, string TagName);

/// <summary>Wraps a <see cref="RepoVersionInfo"/> with a selection checkbox for batch operations.</summary>
public class RepoRowViewModel : ViewModelBase
{
    private bool _isChecked = true;

    public RepoVersionInfo Info { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set => SetField(ref _isChecked, value);
    }

    public RepoRowViewModel(RepoVersionInfo info) => Info = info;
}

public class VersionManagerViewModel : ViewModelBase
{
    private readonly IGitService _gitService;
    private readonly object _outputLock = new();
    private RepoRowViewModel? _selectedRepo;
    private bool _isRunning;
    private bool _doSave   = true;
    private bool _doCommit = true;
    private bool _doTag    = true;
    private bool _doPush   = true;
    private CancellationTokenSource? _cts;

    public ObservableCollection<RepoRowViewModel> Repos { get; } = [];
    public ObservableCollection<string> OutputLines { get; } = [];

    public RepoRowViewModel? SelectedRepo
    {
        get => _selectedRepo;
        set
        {
            if (SetField(ref _selectedRepo, value))
            {
                OnPropertyChanged(nameof(HasSelectedRepo));
                OnPropertyChanged(nameof(VersionFilePathDisplay));
            }
        }
    }

    public bool HasSelectedRepo => _selectedRepo != null;

    /// <summary>Friendly display of the version file path for the currently selected repo.</summary>
    public string VersionFilePathDisplay
    {
        get
        {
            var info = _selectedRepo?.Info;
            if (info == null) return string.Empty;
            var path = info.VersionFilePath ?? info.TemplatePath;
            return path ?? "(no version file configured)";
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        set => SetField(ref _isRunning, value);
    }

    // Operation flags — control what ApplySelectedCommand does
    public bool DoSave   { get => _doSave;   set => SetField(ref _doSave,   value); }
    public bool DoCommit { get => _doCommit; set => SetField(ref _doCommit, value); }
    public bool DoTag    { get => _doTag;    set => SetField(ref _doTag,    value); }
    public bool DoPush   { get => _doPush;   set => SetField(ref _doPush,   value); }

    /// <summary>供发布向导复用同一个 git 实现（测试可注入假实现）。</summary>
    internal IGitService GitService => _gitService;

    // Individual commands — operate on SelectedRepo only
    public ICommand SaveVersionCommand   { get; }
    public ICommand CommitVersionCommand { get; }
    public ICommand CreateTagCommand     { get; }
    public ICommand PushTagCommand       { get; }

    // Batch commands
    public ICommand ApplySelectedCommand { get; }
    public ICommand SetVersionToCheckedCommand { get; }
    public ICommand CancelCommand        { get; }

    /// <summary>
    /// Optional callback invoked before Apply executes.
    /// Receives the list of repos to process and the operation names.
    /// Return <c>false</c> to abort.
    /// </summary>
    public Func<IReadOnlyList<RepoApplyRow>, IReadOnlyList<string>, bool>? ConfirmApply { get; set; }

    public VersionManagerViewModel(IEnumerable<RepoVersionInfo> repos, IGitService? gitService = null)
    {
        _gitService = gitService ?? new GitService();
        foreach (var r in repos) Repos.Add(new RepoRowViewModel(r));
        SelectedRepo = Repos.FirstOrDefault();

        BindingOperations.EnableCollectionSynchronization(OutputLines, _outputLock);

        SaveVersionCommand   = new RelayCommand(SaveVersion,
            () => SelectedRepo?.Info.HasVersionFile == true && !IsRunning);
        CommitVersionCommand = new AsyncRelayCommand(CommitVersionAsync,
            () => SelectedRepo?.Info.IsGitRepo == true && SelectedRepo?.Info.HasVersionFile == true && !IsRunning);
        CreateTagCommand     = new AsyncRelayCommand(CreateTagAsync,
            () => SelectedRepo?.Info.IsGitRepo == true && !IsRunning);
        PushTagCommand       = new AsyncRelayCommand(PushTagAsync,
            () => SelectedRepo?.Info.IsGitRepo == true && !IsRunning);

        ApplySelectedCommand = new AsyncRelayCommand(ApplySelectedAsync,
            () => Repos.Any(r => r.IsChecked) && !IsRunning);
        SetVersionToCheckedCommand = new RelayCommand(SetVersionToChecked,
            () => SelectedRepo != null && Repos.Any(r => r.IsChecked) && !IsRunning);
        CancelCommand        = new RelayCommand(Cancel, () => IsRunning);
    }

    private void SaveVersion()
    {
        if (SelectedRepo == null) return;
        try
        {
            VersionService.SaveVersion(SelectedRepo.Info);
            var dest = SelectedRepo.Info.VersionFilePath ?? SelectedRepo.Info.TemplatePath;
            AppendOutput($"✔  Saved {SelectedRepo.Info.TagName} → {dest}");
        }
        catch (Exception ex)
        {
            AppendOutput($"✘  Save failed: {ex.Message}");
        }
    }

    private void SetVersionToChecked()
    {
        if (SelectedRepo == null) return;
        var src = SelectedRepo.Info;
        var targets = Repos.Where(r => r.IsChecked).ToList();
        foreach (var row in targets)
        {
            row.Info.Major = src.Major;
            row.Info.Minor = src.Minor;
            row.Info.Patch = src.Patch;
        }
        AppendOutput($"✔  Version {src.TagName} applied to {targets.Count} repo(s).");
    }

    private async Task CommitVersionAsync()
    {
        if (SelectedRepo?.Info.VersionFilePath == null) return;
        await RunExclusive(async ct =>
        {
            var msg = $"Bump version to {SelectedRepo.Info.TagName}";
            AppendOutput($"📝  {msg}");
            var result = await _gitService.CommitAsync(
                SelectedRepo.Info.RepoRoot, SelectedRepo.Info.VersionFilePath, msg, AppendOutput, ct);
            AppendOutput(result switch
            {
                GitCommitResult.Committed => "✔  Committed.",
                GitCommitResult.NothingToCommit => "ℹ  Nothing to commit (version unchanged).",
                _ => "✘  Commit failed."
            });
        });
    }

    private async Task CreateTagAsync()
    {
        if (SelectedRepo == null) return;
        await RunExclusive(async ct =>
        {
            var tag = SelectedRepo.Info.TagName;
            AppendOutput($"🏷  Creating tag {tag} in {SelectedRepo.Info.RepoName}");
            bool ok = await _gitService.CreateTagAsync(
                SelectedRepo.Info.RepoRoot, tag, $"Release {tag}", AppendOutput, ct);
            AppendOutput(ok ? $"✔  Tag {tag} created." : $"✘  Tag creation failed.");
        });
    }

    private async Task PushTagAsync()
    {
        if (SelectedRepo == null) return;
        await RunExclusive(async ct =>
        {
            var tag = SelectedRepo.Info.TagName;
            AppendOutput($"⬆  Pushing tag {tag} ({SelectedRepo.Info.RepoName})");
            bool ok = await _gitService.PushTagAsync(SelectedRepo.Info.RepoRoot, tag, AppendOutput, ct);
            AppendOutput(ok ? $"✔  Tag {tag} pushed." : $"✘  Push failed.");
        });
    }

    private async Task ApplySelectedAsync()
    {
        var selected = Repos.Where(r => r.IsChecked).ToList();
        if (selected.Count == 0) return;

        var ops = new List<string>();
        if (DoSave)   ops.Add("Save");
        if (DoCommit) ops.Add("Commit");
        if (DoTag)    ops.Add("Create Tag");
        if (DoPush)   ops.Add("Push");

        if (ConfirmApply != null)
        {
            var preview = selected.Select(r => new RepoApplyRow(r.Info.RepoName, r.Info.TagName)).ToArray();
            if (!ConfirmApply(preview, ops))
                return;
        }

        await RunExclusive(async ct =>
        {
            AppendOutput(new string('─', 60));
            AppendOutput($"Apply — {selected.Count} repo(s)   |   {string.Join(" · ", ops)}");
            AppendOutput(new string('─', 60));

            foreach (var row in selected)
            {
                var repo = row.Info;
                if (ct.IsCancellationRequested) break;

                AppendOutput($"▶  {repo.RepoName}  →  {repo.TagName}");

                // 1. Save version file
                if (DoSave)
                {
                    if (repo.HasVersionFile)
                    {
                        try
                        {
                            VersionService.SaveVersion(repo);
                            AppendOutput("   ✔ Version file saved.");
                        }
                        catch (Exception ex)
                        {
                            AppendOutput($"   ✘ Save failed: {ex.Message}");
                            AppendOutput(string.Empty);
                            continue;
                        }
                    }
                    else
                    {
                        AppendOutput("   ⚠ No version template configured — skipping save.");
                    }
                }

                // Skip git operations for non-git repositories
                if (!repo.IsGitRepo)
                {
                    AppendOutput("   ℹ  Not a git repository — git operations skipped.");
                    AppendOutput(string.Empty);
                    continue;
                }

                if (ct.IsCancellationRequested) break;

                // 2. Commit version file
                if (DoCommit)
                {
                    if (repo.VersionFilePath != null)
                    {
                        var msg = $"Bump version to {repo.TagName}";
                        var committed = await _gitService.CommitAsync(
                            repo.RepoRoot, repo.VersionFilePath, msg, AppendOutput, ct);
                        AppendOutput(committed switch
                        {
                            GitCommitResult.Committed => "   ✔ Committed.",
                            GitCommitResult.NothingToCommit => "   ℹ Nothing to commit — tag will point at the existing commit.",
                            _ => "   ✘ Commit failed — continuing."
                        });
                    }
                    else
                    {
                        AppendOutput("   ⚠ No version file — skipping commit.");
                    }
                }

                // 3. Create tag
                bool tagCreated = false;
                if (ct.IsCancellationRequested) break;
                if (DoTag)
                {
                    tagCreated = await _gitService.CreateTagAsync(
                        repo.RepoRoot, repo.TagName, $"Release {repo.TagName}", AppendOutput, ct);
                    AppendOutput(tagCreated
                        ? $"   ✔ Tag {repo.TagName} created."
                        : $"   ✘ Tag creation failed.");
                }

                // 4. Push
                if (ct.IsCancellationRequested) break;
                if (DoPush)
                {
                    if (DoCommit)
                    {
                        bool pushed = await _gitService.PushCommitsAsync(repo.RepoRoot, AppendOutput, ct);
                        AppendOutput(pushed ? "   ✔ Commits pushed." : "   ✘ Push commits failed.");
                    }
                    if (DoTag && tagCreated)
                    {
                        bool pushed = await _gitService.PushTagAsync(repo.RepoRoot, repo.TagName, AppendOutput, ct);
                        AppendOutput(pushed ? $"   ✔ Tag {repo.TagName} pushed." : "   ✘ Push tag failed.");
                    }
                }

                AppendOutput(string.Empty);
            }

            AppendOutput(new string('─', 60));
            AppendOutput(ct.IsCancellationRequested ? "Cancelled." : "Done.");
        });
    }

    private void Cancel() => _cts?.Cancel();

    private async Task RunExclusive(Func<CancellationToken, Task> action)
    {
        IsRunning = true;
        _cts = new CancellationTokenSource();
        try
        {
            await action(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            AppendOutput("Cancelled.");
        }
        catch (Exception ex)
        {
            // 批量操作的异常不能从 async void 命令里逃出去（会变成未观察异常/闪退）
            AppendOutput($"✘ Operation failed: {ex.Message}");
        }
        finally
        {
            IsRunning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void AppendOutput(string line)
    {
        lock (_outputLock) OutputLines.Add(line);
    }
}
