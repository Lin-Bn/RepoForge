using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;

namespace RepoForge
{
    public partial class MainWindow : Window
    {
        private ScrollViewer? _outputScrollViewer;
        private readonly List<int> _searchResults = [];
        private int _searchIndex = -1;
        private readonly TaskbarProgressService _taskbarProgress = new();
        private readonly RunNotificationService _runNotifications;
        private DispatcherTimer? _taskbarResultResetTimer;
        private int _taskbarResultResetToken;
        private bool _inspectorFocusPending;

        public MainWindow() : this(new MainViewModel()) { }

        /// <summary>测试用：注入已构造好的 ViewModel（数据目录可指向临时目录）。</summary>
        internal MainWindow(MainViewModel vm)
        {
            InitializeComponent();
            DataContext = vm;
            _taskbarProgress.Attach(this);
            _taskbarProgress.SetRunning(vm.IsOperationRunning);
            // 通知默认关闭；只有用户打开开关、且窗口不在前台/已最小化时才真正创建托盘资源。
            _runNotifications = new RunNotificationService(
                () => RunNotificationSinkFactory?.Invoke() ?? new NotifyIconRunNotificationSink(),
                isEnabled: () => vm.NotifyOnRunComplete,
                shouldNotify: () => !IsActive || WindowState == WindowState.Minimized);
            vm.RunFinished += OnRunFinished;
            vm.OutputLines.CollectionChanged += OnOutputLinesChanged;
            vm.SummaryEntries.CollectionChanged += OnSummaryEntriesChanged;
            vm.PropertyChanged += OnVmPropertyChanged;
            vm.ShowProblemsRequested += () => SelectBottomTab(0);
            vm.ShowOutputRequested += () => SelectBottomTab(2);
            UpdateBottomPanel();
            OutputListBox.Loaded += (_, _) => _outputScrollViewer = FindScrollViewer(OutputListBox);

            vm.ConfirmOperation = args =>
            {
                var dlg = new OperationConfirmWindow(args) { Owner = this };
                return dlg.ShowDialog() == true;
            };

            KeyDown += OnWindowKeyDown;
            SearchBox.TextChanged += (_, _) => PerformSearch();
            SearchBox.KeyDown += OnSearchBoxKeyDown;
            SearchPrevButton.Click += (_, _) => NavigateSearch(forward: false);
            SearchNextButton.Click += (_, _) => NavigateSearch(forward: true);
            SearchCloseButton.Click += (_, _) => HideSearch();
            MainTabControl.SelectionChanged += OnMainTabControlSelectionChanged;
            Closing += OnWindowClosing;
            Closed += OnWindowClosed;
        }

        // ── 任务栏结果（成功 / 失败 / 取消） ─────────────────────────────────

        /// <summary>成功 / 失败结果在任务栏上停留的时长；默认约 2 秒。</summary>
        internal TimeSpan TaskbarResultResetDelay { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>
        /// 测试注入：安排一次结果复位回调（时长由 <see cref="TaskbarResultResetDelay"/> 决定）。
        /// 为 <c>null</c> 时使用 <see cref="DispatcherTimer"/>；连续运行靠自增令牌丢弃过期回调。
        /// </summary>
        internal Action<Action>? TaskbarResultResetScheduler { get; set; }

        /// <summary>运行结束：成功显示完成、失败显示错误、取消直接清除；成功/失败短暂停留后复位。</summary>
        private void OnRunFinished(RunFinishedResult result)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnRunFinished(result)));
                return;
            }

            switch (result.Outcome)
            {
                case RunOutcome.Failed:
                    _taskbarProgress.SetError();
                    ScheduleTaskbarResultReset();
                    break;
                case RunOutcome.Succeeded:
                    _taskbarProgress.SetCompleted();
                    ScheduleTaskbarResultReset();
                    break;
                default:
                    CancelTaskbarResultReset();
                    _taskbarProgress.SetRunning(false);
                    break;
            }

            // 可选的系统通知：服务内部再判断「开关 + 窗口是否在后台」，失败不影响任务栏/结果。
            _runNotifications.Notify(result);
        }

        /// <summary>
        /// 测试注入点：通知落地 sink 的懒工厂（默认创建真实 <see cref="NotifyIconRunNotificationSink"/>）。
        /// 在构造后、第一次触发通知前赋值即可，测试用它避免创建真实托盘图标。
        /// </summary>
        internal Func<IRunNotificationSink>? RunNotificationSinkFactory { get; set; }

        /// <summary>安排一次结果复位；每次调度自增令牌，旧回调不会清掉后一次运行的状态。</summary>
        private void ScheduleTaskbarResultReset()
        {
            var token = ++_taskbarResultResetToken;
            if (TaskbarResultResetScheduler != null)
            {
                TaskbarResultResetScheduler(() => ResetTaskbarResult(token));
                return;
            }

            if (_taskbarResultResetTimer == null)
            {
                _taskbarResultResetTimer = new DispatcherTimer();
                _taskbarResultResetTimer.Tick += (_, _) =>
                {
                    _taskbarResultResetTimer?.Stop();
                    ResetTaskbarResult(_taskbarResultResetToken);
                };
            }

            _taskbarResultResetTimer.Stop();
            _taskbarResultResetTimer.Interval = TaskbarResultResetDelay;
            _taskbarResultResetTimer.Start();
        }

        /// <summary>令牌仍是最新时才复位，避免过期计时器/注入回调造成残留。</summary>
        private void ResetTaskbarResult(int token)
        {
            if (token != _taskbarResultResetToken) return;
            _taskbarProgress.SetRunning(false);
        }

        /// <summary>取消待执行的结果复位，并让已排队的旧回调失效。</summary>
        private void CancelTaskbarResultReset()
        {
            _taskbarResultResetToken++;
            _taskbarResultResetTimer?.Stop();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            if (DataContext is MainViewModel vm)
                vm.RunFinished -= OnRunFinished;
            CancelTaskbarResultReset();
            _taskbarProgress.Dispose();
            _runNotifications.Dispose();
        }

        private void OnMainTabControlSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
                vm.IsVersionTabActive = MainTabControl.SelectedIndex == 3;
        }

        private void OnSyncClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.ContextMenu is not { } menu) return;
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.HorizontalOffset = -105;
            menu.DataContext = button.DataContext;
            menu.IsOpen = true;
        }

        private void OnOpenReleaseWizard(object sender, RoutedEventArgs e)
        {
            if (DataContext is not MainViewModel { VersionVM: { } version }) return;
            var repos = version.Repos.Where(r => r.IsChecked).Select(r => r.Info).ToList();
            if (repos.Count == 0)
            {
                AppMessageBox.Show(this, "请至少勾选一个仓库。", "发布向导",
                    AppMessageSeverity.Information);
                return;
            }

            var wizard = new ReleaseWizardViewModel(
                repos,
                new ReleaseOptions(version.DoSave, version.DoCommit, version.DoTag, version.DoPush),
                version.GitService);
            new ReleaseWizardWindow(wizard) { Owner = this }.ShowDialog();
        }

        private void OnProjectDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source) return;
            while (source != null && source is not ListViewItem)
                source = VisualTreeHelper.GetParent(source);
            if (source == null) return;
            if (DataContext is MainViewModel vm)
                vm.OpenProjectDetail();
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            {
                OpenCommandPalette();
                e.Handled = true;
            }
            else if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
            {
                OpenShortcutHelp();
                e.Handled = true;
            }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                ShowSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (DataContext is MainViewModel vm && vm.BuildCommand.CanExecute(null))
                    vm.BuildCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.G && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                if (DataContext is MainViewModel vm && vm.GitPullCommand.CanExecute(null))
                    vm.GitPullCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && SearchPanel.Visibility == Visibility.Visible)
            {
                HideSearch();
                e.Handled = true;
            }
        }

        private void OnOpenCommandPalette(object sender, RoutedEventArgs e) => OpenCommandPalette();

        private void OnOpenShortcutHelp(object sender, RoutedEventArgs e) => OpenShortcutHelp();

        private void OpenCommandPalette()
        {
            if (DataContext is not MainViewModel vm) return;

            var palette = new CommandPaletteWindow(BuildPaletteCommands(vm)) { Owner = this };
            palette.ShowDialog();
        }

        private void OpenShortcutHelp()
        {
            if (DataContext is not MainViewModel vm) return;

            var help = new ShortcutHelpWindow(BuildPaletteCommands(vm)) { Owner = this };
            help.ShowDialog();
        }

        /// <summary>
        /// 命令面板和快捷键帮助共用同一份元数据；只包装现有 ICommand，
        /// 不复制命令逻辑。没有快捷键的命令 Gesture 为空。
        /// </summary>
        internal IReadOnlyList<PaletteCommand> BuildPaletteCommands(MainViewModel vm)
        {
            var toggleInspector = new RelayCommand(() => vm.IsProjectInspectorOpen = !vm.IsProjectInspectorOpen);
            var search = new RelayCommand(ShowSearch);

            return
            [
                new("运行所选工程", "运行", "F5", vm.BuildCommand),
                new("取消当前运行", "运行", "", vm.CancelBuildCommand),
                new("运行模板…", "运行", "", vm.RunTemplateCommand),
                new("Git Pull", "Git", "Ctrl+Shift+G", vm.GitPullCommand),
                new("Git Fetch", "Git", "", vm.GitFetchCommand),
                new("全选工程", "选择", "", vm.SelectAllCommand),
                new("全不选", "选择", "", vm.DeselectAllCommand),
                new("反选", "选择", "", vm.InvertSelectionCommand),
                new("全部增量构建", "选择", "", vm.SetAllBuildCommand),
                new("全部重新构建", "选择", "", vm.SetAllRebuildCommand),
                new("打开工程管理器…", "视图", "", vm.OpenProjectManagerCommand),
                new("切换工程详情侧栏", "视图", "", toggleInspector),
                new("打开流水线编辑器…", "视图", "", vm.OpenPipelineEditorCommand),
                new("打开运行历史…", "视图", "", vm.OpenRunHistoryCommand),
                new("保存日志…", "文件", "", vm.SaveOutputCommand),
                new("清空输出", "文件", "", vm.ClearOutputCommand),
                new("搜索工程", "视图", "Ctrl+F", search),
                new("快捷键帮助", "帮助", "F1", new RelayCommand(OpenShortcutHelp)),
                new("关于 RepoForge", "帮助", "", vm.OpenAboutCommand),
            ];
        }

        private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                NavigateSearch(forward: (Keyboard.Modifiers & ModifierKeys.Shift) == 0);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                HideSearch();
                e.Handled = true;
            }
        }

        private void ShowSearch()
        {
            if (DataContext is MainViewModel vm)
            {
                vm.IsBottomPanelExpanded = true;
                MainTabControl.SelectedIndex = 2;
                UpdateBottomPanel();
            }
            SearchPanel.Visibility = Visibility.Visible;
            SearchBox.Focus();
            SearchBox.SelectAll();
            PerformSearch();
        }

        private void HideSearch()
        {
            SearchPanel.Visibility = Visibility.Collapsed;
            _searchResults.Clear();
            _searchIndex = -1;
            OutputListBox.SelectedIndex = -1;
            OutputListBox.Focus();
        }

        private void PerformSearch()
        {
            _searchResults.Clear();
            var term = SearchBox.Text;
            if (!string.IsNullOrEmpty(term) && DataContext is MainViewModel vm)
            {
                for (int i = 0; i < vm.OutputLines.Count; i++)
                {
                    if (vm.OutputLines[i].Text.Contains(term, StringComparison.OrdinalIgnoreCase))
                        _searchResults.Add(i);
                }
            }
            _searchIndex = _searchResults.Count > 0 ? 0 : -1;
            UpdateSearchStatus();
            ScrollToCurrentMatch();
        }

        private void NavigateSearch(bool forward)
        {
            if (_searchResults.Count == 0) return;
            _searchIndex = forward
                ? (_searchIndex + 1) % _searchResults.Count
                : (_searchIndex - 1 + _searchResults.Count) % _searchResults.Count;
            UpdateSearchStatus();
            ScrollToCurrentMatch();
        }

        private void ScrollToCurrentMatch()
        {
            if (_searchIndex < 0 || _searchIndex >= _searchResults.Count) return;
            var idx = _searchResults[_searchIndex];
            OutputListBox.SelectedIndex = idx;
            OutputListBox.ScrollIntoView(OutputListBox.Items[idx]);
        }

        private void UpdateSearchStatus()
        {
            if (string.IsNullOrEmpty(SearchBox.Text))
                SearchStatus.Text = string.Empty;
            else if (_searchResults.Count == 0)
                SearchStatus.Text = "No results";
            else
                SearchStatus.Text = $"{_searchIndex + 1} / {_searchResults.Count}";
        }

        private VersionManagerViewModel? _prevVersionVM;
        private bool _closeConfirmed;

        private void OnWindowClosing(object? sender, CancelEventArgs e)
        {
            if (DataContext is not MainViewModel vm) return;

            // 内联工程详情可能有未保存修改：先确认，取消则整个窗口不关闭。
            if (!_closeConfirmed && !vm.TryCloseProjectInspector())
            {
                e.Cancel = true;
                return;
            }

            // 运行中直接关窗会让 msbuild/git/脚本变成孤儿进程：先确认
            if (!_closeConfirmed && vm.IsBusy)
            {
                var result = AppMessageBox.Show(
                    this,
                    "有任务正在运行。退出会中断任务，且外部进程（msbuild / git / 脚本）可能来不及结束。\n\n确定要退出吗？",
                    "退出 RepoForge",
                    AppMessageSeverity.Warning,
                    AppMessageButtons.YesNo);
                if (result != AppMessageResult.Primary)
                {
                    e.Cancel = true;
                    return;
                }

                _closeConfirmed = true;
            }

            vm.Dispose();

            // 取消已发出：给续体最多 3 秒执行 Kill，尽量不让 msbuild/git/脚本变成孤儿进程
            vm.WaitForIdle(TimeSpan.FromSeconds(3));

            // 兜底：仍未退出的子进程直接终止（含进程树）
            ChildProcessRegistry.KillAll();
        }

        private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not MainViewModel vm) return;

            if (e.PropertyName == nameof(MainViewModel.IsBottomPanelExpanded))
            {
                UpdateBottomPanel();
                return;
            }

            if (e.PropertyName == nameof(MainViewModel.IsOperationRunning))
            {
                if (vm.IsOperationRunning)
                {
                    // 新一次运行开始：上一次结果还没到复位时间也必须让位给不确定进度
                    CancelTaskbarResultReset();
                    _taskbarProgress.SetRunning(true);
                }
                else
                {
                    _taskbarProgress.SetRunning(false);
                }
                return;
            }

            if (e.PropertyName == nameof(MainViewModel.IsProjectInspectorOpen))
            {
                OnInspectorOpenChanged(vm.IsProjectInspectorOpen);
                return;
            }

            if (e.PropertyName == nameof(MainViewModel.InspectorEditor))
            {
                // 打开时编辑会话可能晚于可见性变化出现；仅在焦点尚未落位时补一次。
                if (vm.IsProjectInspectorOpen && _inspectorFocusPending)
                    ScheduleInspectorFocus();
                return;
            }

            if (e.PropertyName != nameof(MainViewModel.VersionVM)) return;

            if (_prevVersionVM != null)
                _prevVersionVM.OutputLines.CollectionChanged -= OnVersionOutputLinesChanged;

            _prevVersionVM = vm.VersionVM;

            if (vm.VersionVM != null)
            {
                vm.VersionVM.OutputLines.CollectionChanged += OnVersionOutputLinesChanged;
                vm.VersionVM.ConfirmApply = (items, ops) =>
                {
                    var dlg = new ApplyConfirmWindow(items, ops) { Owner = this };
                    return dlg.ShowDialog() == true;
                };
                MainTabControl.SelectedIndex = 3;
            }
        }

        /// <summary>
        /// Inspector 打开后把真实键盘焦点交给编辑器首个控件，关闭后回到工程列表。
        /// 延迟到 Render 优先级：数据绑定（可见性）与布局完成后再设焦点，避免对折叠面板设焦点。
        /// </summary>
        private void OnInspectorOpenChanged(bool isOpen)
        {
            _inspectorFocusPending = isOpen;
            if (isOpen) ScheduleInspectorFocus();
            else ScheduleProjectListFocus();
        }

        private void ScheduleInspectorFocus()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                if (!_inspectorFocusPending) return;
                if (DataContext is not MainViewModel { IsProjectInspectorOpen: true }) return;

                UpdateLayout();
                if (InspectorEditorView.FocusFirstControl())
                    _inspectorFocusPending = false;
            }));
        }

        private void ScheduleProjectListFocus()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                if (DataContext is MainViewModel { IsProjectInspectorOpen: true }) return;

                UpdateLayout();
                if (ProjectListView.IsVisible)
                    Keyboard.Focus(ProjectListView);
            }));
        }

        private void UpdateBottomPanel()
        {
            if (DataContext is not MainViewModel vm) return;

            BottomPanelRow.Height = vm.IsBottomPanelExpanded
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(0);
            MainTabControl.Visibility = vm.IsBottomPanelExpanded ? Visibility.Visible : Visibility.Collapsed;
            BottomArrow.Text = vm.IsBottomPanelExpanded ? "\uE70D" : "\uE76C";
        }

        private void SelectBottomTab(int index)
        {
            if (DataContext is not MainViewModel vm) return;
            vm.IsBottomPanelExpanded = true;
            MainTabControl.SelectedIndex = index;
            UpdateBottomPanel();
        }

        private void OnVersionOutputLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (VersionOutputListBox.Items.Count > 0)
                    VersionOutputListBox.ScrollIntoView(VersionOutputListBox.Items[^1]);
            });
        }

        private void OnOutputLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnOutputLinesChanged(sender, e));
                return;
            }
            if (SearchPanel.Visibility == Visibility.Visible)
            {
                if (e.Action == NotifyCollectionChangedAction.Reset)
                {
                    _searchResults.Clear();
                    _searchIndex = -1;
                    UpdateSearchStatus();
                }
            }
            else
            {
                _outputScrollViewer?.ScrollToEnd();
            }
        }

        private void OnSummaryEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action is NotifyCollectionChangedAction.Add && SummaryTreeView.Items.Count > 0)
                Dispatcher.InvokeAsync(() =>
                {
                    var container = SummaryTreeView.ItemContainerGenerator
                        .ContainerFromIndex(SummaryTreeView.Items.Count - 1) as TreeViewItem;
                    container?.BringIntoView();
                });
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject obj)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
            {
                var child = VisualTreeHelper.GetChild(obj, i);
                if (child is ScrollViewer sv) return sv;
                var result = FindScrollViewer(child);
                if (result != null) return result;
            }
            return null;
        }
    }
}
