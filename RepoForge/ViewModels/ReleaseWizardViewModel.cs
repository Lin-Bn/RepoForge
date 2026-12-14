using System.Collections.ObjectModel;
using System.Windows.Data;
using System.Windows.Input;
using RepoForge.Models;
using RepoForge.Services;

namespace RepoForge.ViewModels;

public enum ReleaseStep { Preview, Execute, PushConfirm, Done }
public enum ReleaseItemState { Pending, Running, Success, Skipped, Failed }

public sealed record ReleaseOptions(bool Save, bool Commit, bool Tag, bool Push)
{
    public bool HasAny => Save || Commit || Tag || Push;
}

/// <summary>发布向导里的单个仓库行，同时承载预览信息和执行/推送结果。</summary>
public class ReleaseRepoItem : ViewModelBase
{
    private ReleaseItemState _state = ReleaseItemState.Pending;
    private string _detail = string.Empty;
    private bool _tagCreated;
    private string _pushDetail = string.Empty;

    public RepoVersionInfo Info { get; }

    public ReleaseRepoItem(RepoVersionInfo info) => Info = info;

    public string RepoName => Info.RepoName;
    public string TagName => Info.TagName;
    public string Version => $"{Info.Major}.{Info.Minor}.{Info.Patch}";
    public bool IsGitRepo => Info.IsGitRepo;
    public bool HasVersionFile => Info.HasVersionFile;

    public ReleaseItemState State
    {
        get => _state;
        set
        {
            if (SetField(ref _state, value)) OnPropertyChanged(nameof(StateText));
        }
    }

    public string StateText => _state switch
    {
        ReleaseItemState.Running => "进行中",
        ReleaseItemState.Success => "完成",
        ReleaseItemState.Skipped => "跳过",
        ReleaseItemState.Failed => "失败",
        _ => "待执行"
    };

    public string Detail
    {
        get => _detail;
        set => SetField(ref _detail, value);
    }

    public bool TagCreated
    {
        get => _tagCreated;
        set => SetField(ref _tagCreated, value);
    }

    public string PushDetail
    {
        get => _pushDetail;
        set => SetField(ref _pushDetail, value);
    }
}

/// <summary>
/// 版本发布向导：预览 → 保存/提交/Tag → 推送确认 → 完成。
/// Push 与前面的操作分成两个用户动作，避免一次点击就把远端改掉。
/// </summary>
public class ReleaseWizardViewModel : ViewModelBase
{
    private readonly IGitService _gitService;
    private readonly ReleaseOptions _options;
    private readonly object _outputLock = new();
    private ReleaseStep _step = ReleaseStep.Preview;
    private bool _isRunning;
    private bool _pushConfirmed;
    private bool _pushExecuted;
    private bool _pushSkipped;
    private CancellationTokenSource? _cts;

    public ObservableCollection<ReleaseRepoItem> Items { get; } = [];
    public ObservableCollection<string> LogLines { get; } = [];

    public ReleaseOptions Options => _options;

    public ReleaseStep Step
    {
        get => _step;
        private set
        {
            if (!SetField(ref _step, value)) return;
            OnPropertyChanged(nameof(IsPreviewStep));
            OnPropertyChanged(nameof(IsExecuteStep));
            OnPropertyChanged(nameof(IsPushStep));
            OnPropertyChanged(nameof(IsDoneStep));
            OnPropertyChanged(nameof(StepTitle));
            OnPropertyChanged(nameof(StepDescription));
            OnPropertyChanged(nameof(CanConfirmPush));
            OnPropertyChanged(nameof(PushCandidates));
            OnPropertyChanged(nameof(PushSummary));
            OnPropertyChanged(nameof(HasPushResults));
            OnPropertyChanged(nameof(DoneHeadline));
            OnPropertyChanged(nameof(DoneSummary));
        }
    }

    public bool IsPreviewStep => Step == ReleaseStep.Preview;
    public bool IsExecuteStep => Step == ReleaseStep.Execute;
    public bool IsPushStep => Step == ReleaseStep.PushConfirm;
    public bool IsDoneStep => Step == ReleaseStep.Done;

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetField(ref _isRunning, value)) return;
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanConfirmPush));
        }
    }

    public bool PushConfirmed
    {
        get => _pushConfirmed;
        set
        {
            if (SetField(ref _pushConfirmed, value)) OnPropertyChanged(nameof(CanConfirmPush));
        }
    }

    public string StepTitle => Step switch
    {
        ReleaseStep.Preview => "发布预览",
        ReleaseStep.Execute => "保存版本并创建 Tag",
        ReleaseStep.PushConfirm => "确认推送",
        _ => "发布完成"
    };

    public string StepDescription => Step switch
    {
        ReleaseStep.Preview => "先确认版本、Tag 和操作范围；这一步不会修改任何文件。",
        ReleaseStep.Execute => "正在保存版本文件、提交并创建 Tag；Push 会留到下一步单独执行。",
        ReleaseStep.PushConfirm => "前面的保存/提交/Tag 已完成。请确认后再推送 commits 和 tags 到远端。",
        _ => "本次发布操作已结束。"
    };

    public IReadOnlyList<string> OperationsText
    {
        get
        {
            var ops = new List<string>();
            if (_options.Save) ops.Add("保存版本文件");
            if (_options.Commit) ops.Add("提交");
            if (_options.Tag) ops.Add("创建 Tag");
            if (_options.Push) ops.Add("推送（最后确认）");
            return ops;
        }
    }

    public string OperationsSummary => string.Join(" · ", OperationsText);
    public string PreviewSummary => $"{Items.Count} 个仓库 · {OperationsSummary}";

    public string PreviewWarnings
    {
        get
        {
            var warnings = new List<string>();
            var nonGit = Items.Count(i => !i.IsGitRepo);
            if (nonGit > 0) warnings.Add($"{nonGit} 个仓库不是 Git 仓库，提交/Tag/Push 会跳过。");
            var noFile = Items.Count(i => !i.HasVersionFile);
            if (noFile > 0) warnings.Add($"{noFile} 个仓库没有版本文件，保存/提交会跳过。");
            return warnings.Count == 0 ? string.Empty : string.Join("  ", warnings);
        }
    }

    public bool HasPushResults => _pushExecuted;

    public string DoneHeadline
    {
        get
        {
            var failed = Items.Count(i => i.State == ReleaseItemState.Failed);
            return failed == 0 ? "发布完成" : $"发布完成，{failed} 个仓库失败";
        }
    }

    public string DoneSummary
    {
        get
        {
            var success = Items.Count(i => i.State == ReleaseItemState.Success);
            var failed = Items.Count(i => i.State == ReleaseItemState.Failed);
            var skipped = Items.Count(i => i.State == ReleaseItemState.Skipped);
            var push = _pushExecuted
                ? $"已执行推送（{PushCandidates.Count} 个仓库）。"
                : _pushSkipped ? "已跳过推送。" : "未推送。";
            return $"成功 {success} · 失败 {failed} · 跳过 {skipped}；{push}";
        }
    }

    public IReadOnlyList<ReleaseRepoItem> PushCandidates =>
        Items.Where(i => i.IsGitRepo &&
                         ((_options.Commit && i.State != ReleaseItemState.Failed) ||
                          (_options.Tag && i.TagCreated))).ToArray();

    public string PushSummary => $"将推送 {PushCandidates.Count} 个仓库的 commits / tags。";

    public bool CanStart => !IsRunning && Step == ReleaseStep.Preview &&
                            Items.Count > 0 && _options.HasAny;

    public bool CanConfirmPush => !IsRunning && Step == ReleaseStep.PushConfirm &&
                                  PushConfirmed && PushCandidates.Count > 0;

    public ICommand StartCommand { get; }
    public ICommand ConfirmPushCommand { get; }
    public ICommand SkipPushCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand CloseCommand { get; }

    public event Action? RequestClose;

    public ReleaseWizardViewModel(IEnumerable<RepoVersionInfo> repos,
        ReleaseOptions options, IGitService? gitService = null)
    {
        _options = options;
        _gitService = gitService ?? new GitService();
        foreach (var repo in repos) Items.Add(new ReleaseRepoItem(repo));
        BindingOperations.EnableCollectionSynchronization(LogLines, _outputLock);

        StartCommand = new AsyncRelayCommand(StartAsync, () => CanStart);
        ConfirmPushCommand = new AsyncRelayCommand(ConfirmPushAsync, () => CanConfirmPush);
        SkipPushCommand = new RelayCommand(SkipPush, () => Step == ReleaseStep.PushConfirm && !IsRunning);
        CancelCommand = new RelayCommand(Cancel);
        CloseCommand = new RelayCommand(() => RequestClose?.Invoke());
    }

    public async Task StartAsync()
    {
        if (!CanStart) return;
        Step = ReleaseStep.Execute;
        IsRunning = true;
        _cts = new CancellationTokenSource();
        try
        {
            AppendLog(new string('─', 60));
            AppendLog($"发布开始 — {Items.Count} 个仓库 | {string.Join(" · ", OperationsText)}");
            AppendLog(new string('─', 60));

            foreach (var item in Items)
            {
                if (_cts.IsCancellationRequested) break;
                item.State = ReleaseItemState.Running;
                item.Detail = string.Empty;
                var repo = item.Info;

                if (_options.Save)
                {
                    if (!repo.HasVersionFile)
                    {
                        item.Detail = "未配置版本模板，跳过保存。";
                    }
                    else
                    {
                        try
                        {
                            VersionService.SaveVersion(repo);
                            item.Detail = "版本文件已保存。";
                            AppendLog($"✔ {repo.RepoName}：版本文件已保存。");
                        }
                        catch (Exception ex)
                        {
                            item.State = ReleaseItemState.Failed;
                            item.Detail = $"保存失败：{ex.Message}";
                            AppendLog($"✘ {repo.RepoName}：保存失败 — {ex.Message}");
                            continue;
                        }
                    }
                }

                if (!repo.IsGitRepo)
                {
                    item.State = ReleaseItemState.Skipped;
                    item.Detail = AppendDetail(item.Detail, "非 Git 仓库，跳过提交/Tag。");
                    continue;
                }

                if (_options.Commit && repo.VersionFilePath != null)
                {
                    var result = await _gitService.CommitAsync(
                        repo.RepoRoot, repo.VersionFilePath, $"Bump version to {repo.TagName}",
                        AppendLog, _cts.Token);
                    item.Detail = AppendDetail(item.Detail, result switch
                    {
                        GitCommitResult.Committed => "已提交。",
                        GitCommitResult.NothingToCommit => "无可提交内容（Tag 指向现有提交）。",
                        _ => "提交失败。"
                    });
                    if (result == GitCommitResult.Failed)
                        item.State = ReleaseItemState.Failed;
                }

                if (_options.Tag && !_cts.IsCancellationRequested)
                {
                    item.TagCreated = await _gitService.CreateTagAsync(
                        repo.RepoRoot, repo.TagName, $"Release {repo.TagName}", AppendLog, _cts.Token);
                    item.Detail = AppendDetail(item.Detail, item.TagCreated
                        ? $"Tag {repo.TagName} 已创建。"
                        : "Tag 创建失败。");
                    if (!item.TagCreated)
                        item.State = ReleaseItemState.Failed;
                }

                if (item.State != ReleaseItemState.Failed)
                    item.State = ReleaseItemState.Success;
                AppendLog($"→ {repo.RepoName}：{item.StateText}");
            }

            if (_cts.IsCancellationRequested)
            {
                AppendLog("已取消：未执行 Push。");
                Step = ReleaseStep.Done;
                return;
            }

            Step = _options.Push && PushCandidates.Count > 0
                ? ReleaseStep.PushConfirm
                : ReleaseStep.Done;
        }
        catch (OperationCanceledException)
        {
            AppendLog("已取消。");
            Step = ReleaseStep.Done;
        }
        catch (Exception ex)
        {
            AppendLog($"✘ 发布失败：{ex.Message}");
            Step = ReleaseStep.Done;
        }
        finally
        {
            IsRunning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public async Task ConfirmPushAsync()
    {
        if (!CanConfirmPush) return;
        IsRunning = true;
        _pushExecuted = true;
        _pushSkipped = false;
        OnPropertyChanged(nameof(HasPushResults));
        OnPropertyChanged(nameof(DoneSummary));
        _cts = new CancellationTokenSource();
        try
        {
            foreach (var item in PushCandidates)
            {
                if (_cts.IsCancellationRequested) break;
                item.PushDetail = "推送中…";
                if (_options.Commit)
                {
                    var pushed = await _gitService.PushCommitsAsync(
                        item.Info.RepoRoot, AppendLog, _cts.Token);
                    item.PushDetail = pushed ? "commits 已推送。" : "commits 推送失败。";
                    if (!pushed) item.State = ReleaseItemState.Failed;
                }

                if (_options.Tag && item.TagCreated)
                {
                    var pushed = await _gitService.PushTagAsync(
                        item.Info.RepoRoot, item.TagName, AppendLog, _cts.Token);
                    item.PushDetail = AppendDetail(item.PushDetail,
                        pushed ? $"Tag {item.TagName} 已推送。" : "Tag 推送失败。");
                    if (!pushed) item.State = ReleaseItemState.Failed;
                }
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("推送已取消。");
        }
        catch (Exception ex)
        {
            AppendLog($"✘ 推送失败：{ex.Message}");
        }
        finally
        {
            IsRunning = false;
            _cts?.Dispose();
            _cts = null;
            Step = ReleaseStep.Done;
        }
    }

    public void SkipPush()
    {
        if (IsRunning || Step != ReleaseStep.PushConfirm) return;
        AppendLog("已跳过 Push。");
        _pushSkipped = true;
        OnPropertyChanged(nameof(DoneSummary));
        Step = ReleaseStep.Done;
    }

    private void Cancel()
    {
        if (IsRunning)
        {
            _cts?.Cancel();
            return;
        }
        RequestClose?.Invoke();
    }

    private static string AppendDetail(string current, string next)
        => string.IsNullOrWhiteSpace(current) ? next : $"{current} {next}";

    private void AppendLog(string line)
    {
        lock (_outputLock) LogLines.Add(line);
    }
}
