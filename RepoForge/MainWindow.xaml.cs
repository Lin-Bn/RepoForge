using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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

        public MainWindow() : this(new MainViewModel()) { }

        /// <summary>测试用：注入已构造好的 ViewModel（数据目录可指向临时目录）。</summary>
        internal MainWindow(MainViewModel vm)
        {
            InitializeComponent();
            DataContext = vm;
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
                MessageBox.Show(this, "请至少勾选一个仓库。", "发布向导",
                    MessageBoxButton.OK, MessageBoxImage.Information);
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
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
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

            // 运行中直接关窗会让 msbuild/git/脚本变成孤儿进程：先确认
            if (!_closeConfirmed && vm.IsBusy)
            {
                var result = MessageBox.Show(
                    this,
                    "有任务正在运行。退出会中断任务，且外部进程（msbuild / git / 脚本）可能来不及结束。\n\n确定要退出吗？",
                    "退出 RepoForge",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (result != MessageBoxResult.Yes)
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
