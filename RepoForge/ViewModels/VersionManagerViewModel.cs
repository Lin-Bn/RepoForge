using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.Views;

namespace RepoForge.ViewModels;

public class VersionManagerViewModel : INotifyPropertyChanged
{
    private readonly GitService _gitService = new();
    private readonly object _outputLock = new();
    private RepoVersionInfo? _selectedRepo;
    private bool _isRunning;
    private CancellationTokenSource? _cts;

    public ObservableCollection<RepoVersionInfo> Repos { get; } = [];
    public ObservableCollection<string> OutputLines { get; } = [];

    public RepoVersionInfo? SelectedRepo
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

    // Per-repo individual step commands (operate on SelectedRepo)
    public ICommand SaveVersionCommand { get; }
    public ICommand CommitVersionCommand { get; }
    public ICommand CreateTagCommand { get; }
    public ICommand PushTagCommand { get; }
    public ICommand EditTemplateCommand { get; }

    // Batch command: runs all steps for every repo in list
    public ICommand ApplyAllCommand { get; }
    public ICommand CancelCommand { get; }

    public VersionManagerViewModel(IEnumerable<RepoVersionInfo> repos)
    {
        foreach (var r in repos) Repos.Add(r);
        SelectedRepo = Repos.FirstOrDefault();

        BindingOperations.EnableCollectionSynchronization(OutputLines, _outputLock);

        SaveVersionCommand   = new RelayCommand(SaveVersion,
            () => SelectedRepo?.HasVersionFile == true && !IsRunning);
        CommitVersionCommand = new RelayCommand(async () => await CommitVersionAsync(),
            () => SelectedRepo?.HasVersionFile == true && !IsRunning);
        CreateTagCommand     = new RelayCommand(async () => await CreateTagAsync(),
            () => SelectedRepo != null && !IsRunning);
        PushTagCommand       = new RelayCommand(async () => await PushTagAsync(),
            () => SelectedRepo != null && !IsRunning);
        EditTemplateCommand  = new RelayCommand(EditTemplate,
            () => SelectedRepo != null && !IsRunning);
        ApplyAllCommand      = new RelayCommand(async () => await ApplyAllAsync(),
            () => Repos.Count > 0 && !IsRunning);
        CancelCommand        = new RelayCommand(Cancel, () => IsRunning);
    }

    private void SaveVersion()
    {
        if (SelectedRepo == null) return;
        try
        {
            VersionService.SaveVersion(SelectedRepo);
            AppendOutput($"✔  Saved {SelectedRepo.TagName} → {SelectedRepo.VersionFilePath}");
        }
        catch (Exception ex)
        {
            AppendOutput($"✘  Save failed: {ex.Message}");
        }
    }

    private async Task CommitVersionAsync()
    {
        if (SelectedRepo?.VersionFilePath == null) return;
        await RunExclusive(async ct =>
        {
            var msg = $"Bump version to {SelectedRepo.TagName}";
            AppendOutput($"📝  {msg}");
            bool ok = await _gitService.CommitAsync(
                SelectedRepo.RepoRoot, SelectedRepo.VersionFilePath, msg, AppendOutput, ct);
            AppendOutput(ok ? "✔  Committed." : "⚠  Commit returned non-zero (nothing to commit?).");
        });
    }

    private async Task CreateTagAsync()
    {
        if (SelectedRepo == null) return;
        await RunExclusive(async ct =>
        {
            var tag = SelectedRepo.TagName;
            AppendOutput($"🏷  Creating tag {tag} in {SelectedRepo.RepoName}");
            bool ok = await _gitService.CreateTagAsync(
                SelectedRepo.RepoRoot, tag, $"Release {tag}", AppendOutput, ct);
            AppendOutput(ok ? $"✔  Tag {tag} created." : $"✘  Tag creation failed.");
        });
    }

    private async Task PushTagAsync()
    {
        if (SelectedRepo == null) return;
        await RunExclusive(async ct =>
        {
            var tag = SelectedRepo.TagName;
            AppendOutput($"⬆  Pushing tag {tag} ({SelectedRepo.RepoName})");
            bool ok = await _gitService.PushTagAsync(SelectedRepo.RepoRoot, tag, AppendOutput, ct);
            AppendOutput(ok ? $"✔  Tag {tag} pushed." : $"✘  Push failed.");
        });
    }

    private async Task ApplyAllAsync()
    {
        await RunExclusive(async ct =>
        {
            AppendOutput(new string('─', 60));
            AppendOutput($"Apply All — {Repos.Count} repository(-ies)");
            AppendOutput(new string('─', 60));

            foreach (var repo in Repos)
            {
                if (ct.IsCancellationRequested) break;

                AppendOutput($"▶  {repo.RepoName}  →  {repo.TagName}");

                // 1. Save version file
                if (repo.HasVersionFile)
                {
                    try
                    {
                        VersionService.SaveVersion(repo);
                        AppendOutput($"   ✔ Version file saved.");
                    }
                    catch (Exception ex)
                    {
                        AppendOutput($"   ✘ Save failed: {ex.Message}");
                        AppendOutput(string.Empty);
                        continue;
                    }

                    // 2. Commit version file
                    var msg = $"Bump version to {repo.TagName}";
                    bool committed = await _gitService.CommitAsync(
                        repo.RepoRoot, repo.VersionFilePath!, msg, AppendOutput, ct);
                    AppendOutput(committed
                        ? "   ✔ Committed."
                        : "   ⚠ Commit returned non-zero (nothing to commit? continuing...)");
                }
                else
                {
                    AppendOutput("   ⚠ CI/version.h.j2 not found — skipping save/commit.");
                }

                // 3. Create tag
                bool tagged = await _gitService.CreateTagAsync(
                    repo.RepoRoot, repo.TagName, $"Release {repo.TagName}", AppendOutput, ct);
                AppendOutput(tagged ? $"   ✔ Tag {repo.TagName} created." : $"   ✘ Tag creation failed.");

                // 4. Push tag (only if tagging succeeded)
                if (tagged)
                {
                    bool pushed = await _gitService.PushTagAsync(repo.RepoRoot, repo.TagName, AppendOutput, ct);
                    AppendOutput(pushed ? $"   ✔ Tag pushed." : $"   ✘ Push failed.");
                }

                AppendOutput(string.Empty);
            }

            AppendOutput(new string('─', 60));
            AppendOutput(ct.IsCancellationRequested ? "Cancelled." : "Done.");
        });
    }

    private async void EditTemplate()
    {
        if (SelectedRepo == null) return;
        var editorVm = new TemplateEditorViewModel(SelectedRepo.RepoRoot, SelectedRepo.Profile);
        var win = new TemplateEditorWindow { DataContext = editorVm };
        foreach (Window w in Application.Current.Windows)
        {
            if (w is VersionManagerWindow)
            {
                win.Owner = w;
                break;
            }
        }
        if (win.ShowDialog() != true) return;

        var idx = Repos.IndexOf(SelectedRepo);
        var repoRoot = SelectedRepo.RepoRoot;
        var projectNames = SelectedRepo.ProjectNames.ToArray();
        var refreshed = await System.Threading.Tasks.Task.Run(
            () => VersionService.LoadRepoVersion(repoRoot, projectNames));
        if (idx >= 0) Repos[idx] = refreshed;
        SelectedRepo = refreshed;
        AppendOutput($"✔  Template profile saved for {refreshed.RepoName}.");
    }

    private void Cancel() => _cts?.Cancel();

    /// <summary>Sets IsRunning, creates a CancellationTokenSource, runs the action, then resets.</summary>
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
