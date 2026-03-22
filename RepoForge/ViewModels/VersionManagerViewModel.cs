using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;
using RepoForge.Models;
using RepoForge.Services;

namespace RepoForge.ViewModels;

/// <summary>Wraps a <see cref="RepoVersionInfo"/> with a selection checkbox for batch operations.</summary>
public class RepoRowViewModel : INotifyPropertyChanged
{
    private bool _isChecked = true;

    public RepoVersionInfo Info { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set { _isChecked = value; OnPropertyChanged(); }
    }

    public RepoRowViewModel(RepoVersionInfo info) => Info = info;

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class VersionManagerViewModel : INotifyPropertyChanged
{
    private readonly GitService _gitService = new();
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
        set { _selectedRepo = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSelectedRepo)); }
    }

    public bool HasSelectedRepo => _selectedRepo != null;

    public bool IsRunning
    {
        get => _isRunning;
        set { _isRunning = value; OnPropertyChanged(); }
    }

    // Operation flags — control what ApplySelectedCommand does
    public bool DoSave   { get => _doSave;   set { _doSave = value;   OnPropertyChanged(); } }
    public bool DoCommit { get => _doCommit; set { _doCommit = value; OnPropertyChanged(); } }
    public bool DoTag    { get => _doTag;    set { _doTag = value;    OnPropertyChanged(); } }
    public bool DoPush   { get => _doPush;   set { _doPush = value;   OnPropertyChanged(); } }

    // Individual commands — operate on SelectedRepo only
    public ICommand SaveVersionCommand   { get; }
    public ICommand CommitVersionCommand { get; }
    public ICommand CreateTagCommand     { get; }
    public ICommand PushTagCommand       { get; }

    // Batch commands
    public ICommand CheckAllCommand      { get; }
    public ICommand UncheckAllCommand    { get; }
    public ICommand ApplySelectedCommand { get; }
    public ICommand SetVersionToCheckedCommand { get; }
    public ICommand CancelCommand        { get; }

    public VersionManagerViewModel(IEnumerable<RepoVersionInfo> repos)
    {
        foreach (var r in repos) Repos.Add(new RepoRowViewModel(r));
        SelectedRepo = Repos.FirstOrDefault();

        BindingOperations.EnableCollectionSynchronization(OutputLines, _outputLock);

        SaveVersionCommand   = new RelayCommand(SaveVersion,
            () => SelectedRepo?.Info.HasVersionFile == true && !IsRunning);
        CommitVersionCommand = new RelayCommand(async () => await CommitVersionAsync(),
            () => SelectedRepo?.Info.IsGitRepo == true && SelectedRepo?.Info.HasVersionFile == true && !IsRunning);
        CreateTagCommand     = new RelayCommand(async () => await CreateTagAsync(),
            () => SelectedRepo?.Info.IsGitRepo == true && !IsRunning);
        PushTagCommand       = new RelayCommand(async () => await PushTagAsync(),
            () => SelectedRepo?.Info.IsGitRepo == true && !IsRunning);

        CheckAllCommand      = new RelayCommand(() => { foreach (var r in Repos) r.IsChecked = true; });
        UncheckAllCommand    = new RelayCommand(() => { foreach (var r in Repos) r.IsChecked = false; });
        ApplySelectedCommand = new RelayCommand(async () => await ApplySelectedAsync(),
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
            bool ok = await _gitService.CommitAsync(
                SelectedRepo.Info.RepoRoot, SelectedRepo.Info.VersionFilePath, msg, AppendOutput, ct);
            AppendOutput(ok ? "✔  Committed." : "⚠  Commit returned non-zero (nothing to commit?).");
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
        await RunExclusive(async ct =>
        {
            var ops = new List<string>();
            if (DoSave)   ops.Add("Save");
            if (DoCommit) ops.Add("Commit");
            if (DoTag)    ops.Add("Create Tag");
            if (DoPush)   ops.Add("Push");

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

                // 2. Commit version file
                if (DoCommit)
                {
                    if (repo.VersionFilePath != null)
                    {
                        var msg = $"Bump version to {repo.TagName}";
                        bool committed = await _gitService.CommitAsync(
                            repo.RepoRoot, repo.VersionFilePath, msg, AppendOutput, ct);
                        AppendOutput(committed
                            ? "   ✔ Committed."
                            : "   ⚠ Commit returned non-zero (nothing to commit? continuing...)");
                    }
                    else
                    {
                        AppendOutput("   ⚠ No version file — skipping commit.");
                    }
                }

                // 3. Create tag
                bool tagCreated = false;
                if (DoTag)
                {
                    tagCreated = await _gitService.CreateTagAsync(
                        repo.RepoRoot, repo.TagName, $"Release {repo.TagName}", AppendOutput, ct);
                    AppendOutput(tagCreated
                        ? $"   ✔ Tag {repo.TagName} created."
                        : $"   ✘ Tag creation failed.");
                }

                // 4. Push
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
        finally
        {
            IsRunning = false;
        }
    }

    private void AppendOutput(string line)
    {
        lock (_outputLock) OutputLines.Add(line);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

