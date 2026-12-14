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
            return path ?? "(未配置版本文件)";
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
            AppendOutput($"✔  已保存 {SelectedRepo.Info.TagName} → {dest}");
        }
        catch (Exception ex)
        {
            AppendOutput($"✘  保存失败：{ex.Message}");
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
        AppendOutput($"✔  已将版本 {src.TagName} 应用到 {targets.Count} 个仓库。");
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
                GitCommitResult.Committed => "✔  已提交。",
                GitCommitResult.NothingToCommit => "ℹ  无可提交内容（版本未变化）。",
                _ => "✘  提交失败。"
            });
        });
    }

    private async Task CreateTagAsync()
    {
        if (SelectedRepo == null) return;
        await RunExclusive(async ct =>
        {
            var tag = SelectedRepo.Info.TagName;
            AppendOutput($"🏷  正在 {SelectedRepo.Info.RepoName} 创建 Tag {tag}");
            bool ok = await _gitService.CreateTagAsync(
                SelectedRepo.Info.RepoRoot, tag, $"Release {tag}", AppendOutput, ct);
            AppendOutput(ok ? $"✔  Tag {tag} 已创建。" : $"✘  Tag 创建失败。");
        });
    }

    private async Task PushTagAsync()
    {
        if (SelectedRepo == null) return;
        await RunExclusive(async ct =>
        {
            var tag = SelectedRepo.Info.TagName;
            AppendOutput($"⬆  正在推送 Tag {tag}（{SelectedRepo.Info.RepoName}）");
            bool ok = await _gitService.PushTagAsync(SelectedRepo.Info.RepoRoot, tag, AppendOutput, ct);
            AppendOutput(ok ? $"✔  Tag {tag} 已推送。" : $"✘  推送失败。");
        });
    }

    private async Task ApplySelectedAsync()
    {
        var selected = Repos.Where(r => r.IsChecked).ToList();
        if (selected.Count == 0) return;

        var ops = new List<string>();
        if (DoSave)   ops.Add("保存");
        if (DoCommit) ops.Add("提交");
        if (DoTag)    ops.Add("创建 Tag");
        if (DoPush)   ops.Add("推送");

        if (ConfirmApply != null)
        {
            var preview = selected.Select(r => new RepoApplyRow(r.Info.RepoName, r.Info.TagName)).ToArray();
            if (!ConfirmApply(preview, ops))
                return;
        }

        await RunExclusive(async ct =>
        {
            AppendOutput(new string('─', 60));
            AppendOutput($"批量发布 — {selected.Count} 个仓库   |   {string.Join(" · ", ops)}");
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
                            AppendOutput("   ✔ 版本文件已保存。");
                        }
                        catch (Exception ex)
                        {
                            AppendOutput($"   ✘ 保存失败：{ex.Message}");
                            AppendOutput(string.Empty);
                            continue;
                        }
                    }
                    else
                    {
                        AppendOutput("   ⚠ 未配置版本模板，跳过保存。");
                    }
                }

                // Skip git operations for non-git repositories
                if (!repo.IsGitRepo)
                {
                    AppendOutput("   ℹ  非 Git 仓库，跳过提交/Tag。");
                    AppendOutput(string.Empty);
                    continue;
                }

                if (ct.IsCancellationRequested) break;

                // 2. Commit version file
                if (DoCommit)
                {
                    if (repo.VersionFilePath != null)
                    {
                        var msg = $"版本提升至 {repo.TagName}";
                        var committed = await _gitService.CommitAsync(
                            repo.RepoRoot, repo.VersionFilePath, msg, AppendOutput, ct);
                        AppendOutput(committed switch
                        {
                            GitCommitResult.Committed => "   ✔ 已提交。",
                            GitCommitResult.NothingToCommit => "   ℹ 无可提交内容 — Tag 将指向现有提交。",
                            _ => "   ✘ 提交失败 — 继续。"
                        });
                    }
                    else
                    {
                        AppendOutput("   ⚠ 没有版本文件，跳过提交。");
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
                        ? $"   ✔ Tag {repo.TagName} 已创建。"
                        : $"   ✘ Tag 创建失败。");
                }

                // 4. Push
                if (ct.IsCancellationRequested) break;
                if (DoPush)
                {
                    if (DoCommit)
                    {
                        bool pushed = await _gitService.PushCommitsAsync(repo.RepoRoot, AppendOutput, ct);
                        AppendOutput(pushed ? "   ✔ commits 已推送。" : "   ✘ commits 推送失败。");
                    }
                    if (DoTag && tagCreated)
                    {
                        bool pushed = await _gitService.PushTagAsync(repo.RepoRoot, repo.TagName, AppendOutput, ct);
                        AppendOutput(pushed ? $"   ✔ Tag {repo.TagName} 已推送。" : "   ✘ Push tag failed.");
                    }
                }

                AppendOutput(string.Empty);
            }

            AppendOutput(new string('─', 60));
            AppendOutput(ct.IsCancellationRequested ? "已取消。" : "完成。");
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
            AppendOutput("已取消。");
        }
        catch (Exception ex)
        {
            // 批量操作的异常不能从 async void 命令里逃出去（会变成未观察异常/闪退）
            AppendOutput($"✘ 操作失败：{ex.Message}");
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
