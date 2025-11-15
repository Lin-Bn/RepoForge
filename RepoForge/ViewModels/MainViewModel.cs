using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ookii.Dialogs.Wpf;
using RepoForge.Models;
using RepoForge.Services;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using System.IO;
using RepoForge.Views;
using CredentialDialog = RepoForge.Views.CredentialDialog;

namespace RepoForge.ViewModels
{
    public class MainViewModel : ObservableObject
    {
        public ObservableCollection<RepoModel> Repositories { get; set; } = new ObservableCollection<RepoModel>();

        private RepoModel _selectedRepository;

        public RepoModel SelectedRepository
        {
            get => _selectedRepository;
            set => SetProperty(ref _selectedRepository, value);
        }

        // 构建配置列表（可编辑）
        public ObservableCollection<string> BuildConfigurations { get; } = new ObservableCollection<string> { "Debug", "Release" };

        private string _selectedBuildConfiguration = "Debug";

        public string SelectedBuildConfiguration
        {
            get => _selectedBuildConfiguration;
            set => SetProperty(ref _selectedBuildConfiguration, value);
        }

        // 冗长度选项
        public ObservableCollection<BuildVerbosity> VerbosityOptions { get; } = new ObservableCollection<BuildVerbosity>(Enum.GetValues(typeof(BuildVerbosity)).Cast<BuildVerbosity>());

        private BuildVerbosity _selectedVerbosity = BuildVerbosity.Minimal;

        public BuildVerbosity SelectedVerbosity
        {
            get => _selectedVerbosity;
            set => SetProperty(ref _selectedVerbosity, value);
        }

        // 原始日志条目全部保留
        private readonly List<LogEntry> _allLogEntries = new List<LogEntry>();

        // 展示在 UI 的文本日志（受过滤）
        public ObservableCollection<string> Logs { get; } = new ObservableCollection<string>();

        private LogLevel _selectedLogLevel = LogLevel.Info;

        public LogLevel SelectedLogLevel
        {
            get => _selectedLogLevel;
            set
            {
                if (SetProperty(ref _selectedLogLevel, value))
                    RefreshLogFilter();
            }
        }

        // Commands
        public IRelayCommand AddRepoCommand => new RelayCommand(AddRepository);

        public IRelayCommand RemoveRepoCommand => new RelayCommand(RemoveSelectedRepository, () => SelectedRepository != null);
        public IRelayCommand ScanSolutionsCommand => new RelayCommand(ScanSolutionsForSelectedRepo, () => SelectedRepository != null);
        public IRelayCommand AddSolutionToRepoCommand => new RelayCommand(AddSolutionToSelectedRepo, () => SelectedRepository != null);
        public IRelayCommand SaveConfigCommand => new RelayCommand(SaveConfig);
        public IRelayCommand ExitCommand => new RelayCommand(() => Application.Current.Shutdown());
        public IRelayCommand EditDependenciesCommand => new RelayCommand(EditDependencies);
        public IAsyncRelayCommand BuildSelectedCommand => new AsyncRelayCommand(BuildSelectedAsync);
        public IRelayCommand ApplyVersionCommand => new RelayCommand(ApplyVersionToSelected);
        public IRelayCommand CreateTagCommand => new RelayCommand(CreateTagForSelected);
        public IRelayCommand CreateBranchCommand => new RelayCommand(CreateBranchForSelected);
        public IRelayCommand ManageCredentialsCommand => new RelayCommand(ManageCredentials);
        public IRelayCommand ClearLogsCommand => new RelayCommand(() => Logs.Clear());
        public IRelayCommand SaveLogsCommand => new RelayCommand(SaveLogsToFile);

        public MainViewModel()
        {
            // 订阅日志服务
            LogService.LogAdded += OnLogAdded;

            // load config
            var cfg = ConfigService.LoadConfig();
            foreach (var p in cfg.RepoPaths)
            {
                AddRepoFromPath(p, autoLoad: true);
            }

            // apply dependencies from config if present
            if (cfg.Dependencies != null && cfg.Dependencies.Count > 0)
            {
                foreach (var kv in cfg.Dependencies)
                {
                    var target = Repositories.SelectMany(r => r.Solutions).FirstOrDefault(s => string.Equals(s.FullPath, kv.Key, StringComparison.OrdinalIgnoreCase));
                    if (target != null)
                    {
                        target.Dependencies = kv.Value ?? new System.Collections.Generic.List<string>();
                    }
                }
            }

            // third party mark
            if (cfg.ThirdParty != null)
            {
                foreach (var t in cfg.ThirdParty)
                {
                    var s = Repositories.SelectMany(r => r.Solutions).FirstOrDefault(x => string.Equals(x.FullPath, t, StringComparison.OrdinalIgnoreCase));
                    if (s != null) s.IsThirdParty = true;
                }
            }

            // version templates (apply to matching repo or solution by full path)
            if (cfg.VersionTemplates != null)
            {
                foreach (var kv in cfg.VersionTemplates)
                {
                    // apply if matches solution or repo
                    var sol = Repositories.SelectMany(r => r.Solutions).FirstOrDefault(s => string.Equals(s.FullPath, kv.Key, StringComparison.OrdinalIgnoreCase));
                    if (sol != null) sol.VersionTemplatePath = kv.Value;
                    else
                    {
                        // repo-level template
                        var repo = Repositories.FirstOrDefault(r => string.Equals(r.Path, kv.Key, StringComparison.OrdinalIgnoreCase));
                        if (repo != null)
                        {
                            foreach (var s2 in repo.Solutions)
                                s2.VersionTemplatePath = kv.Value;
                        }
                    }
                }
            }
        }

        private void OnLogAdded(LogEntry entry)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                _allLogEntries.Add(entry);
                if (entry.Level >= SelectedLogLevel)
                {
                    Logs.Add(entry.ToString());
                    if (Logs.Count > 1000) Logs.RemoveAt(0);
                }
            });
        }

        private void RefreshLogFilter()
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                Logs.Clear();
                foreach (var e in _allLogEntries.Where(x => x.Level >= SelectedLogLevel))
                    Logs.Add(e.ToString());
            });
        }

        private void SaveLogsToFile()
        {
            var dlg = new SaveFileDialog
            {
                Filter = "Log files (*.log;*.txt)|*.log;*.txt|All files|*.*",
                FileName = $"repoforge_{DateTime.Now:yyyyMMdd_HHmmss}.log"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    // 使用 UTF-8 写文件
                    File.WriteAllLines(dlg.FileName, _allLogEntries.Select(x => x.ToString()), System.Text.Encoding.UTF8);
                    MessageBox.Show("Logs saved: " + dlg.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Save logs failed: " + ex.Message);
                }
            }
        }

        private void ManageCredentials()
        {
            var repoPaths = Repositories.Select(r => r.Path).ToList();
            var dlg = new CredentialDialog(repoPaths);
            dlg.Owner = Application.Current.MainWindow;
            if (dlg.ShowDialog() == true)
            {
                MessageBox.Show("Credentials saved for selected repository.");
            }
        }

        private void AddRepository()
        {
            var dialog = new VistaFolderBrowserDialog();
            dialog.Description = "Select repository folder";
            if (dialog.ShowDialog() == true)
            {
                AddRepoFromPath(dialog.SelectedPath, autoLoad: true);
            }
        }

        private void AddRepoFromPath(string path, bool autoLoad)
        {
            if (Repositories.Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                SelectedRepository = Repositories.First(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
                return;
            }

            var repo = new RepoModel { Path = path };

            // load git info if possible
            if (GitService.IsGitRepo(path))
            {
                repo.GitInfo = GitService.GetGitInfo(path);
            }
            else
            {
                repo.GitInfo = new GitInfo { CurrentBranch = "(not a git repo)" };
            }

            // auto scan sln
            if (autoLoad)
            {
                var slns = SolutionService.FindSolutionsInRepo(path, recursive: true);
                foreach (var s in slns)
                {
                    repo.Solutions.Add(new SolutionModel { FullPath = s });
                }
            }

            Repositories.Add(repo);
            SelectedRepository = repo;
        }

        private void RemoveSelectedRepository()
        {
            if (SelectedRepository != null)
            {
                Repositories.Remove(SelectedRepository);
                SelectedRepository = Repositories.FirstOrDefault();
            }
        }

        private void ScanSolutionsForSelectedRepo()
        {
            if (SelectedRepository == null) return;
            SelectedRepository.Solutions.Clear();
            var slns = SolutionService.FindSolutionsInRepo(SelectedRepository.Path, recursive: true);
            foreach (var s in slns)
                SelectedRepository.Solutions.Add(new SolutionModel { FullPath = s });
        }

        private void AddSolutionToSelectedRepo()
        {
            if (SelectedRepository == null) return;
            var dlg = new OpenFileDialog();
            dlg.Filter = "Solution files (*.sln)|*.sln";
            if (dlg.ShowDialog() == true)
            {
                if (!SelectedRepository.Solutions.Any(x => x.FullPath.Equals(dlg.FileName, StringComparison.OrdinalIgnoreCase)))
                {
                    SelectedRepository.Solutions.Add(new SolutionModel { FullPath = dlg.FileName });
                }
            }
        }

        private void SaveConfig()
        {
            var cfg = new ConfigModel
            {
                RepoPaths = Repositories.Select(r => r.Path).ToList(),
                Dependencies = Repositories.SelectMany(r => r.Solutions).ToDictionary(s => s.FullPath, s => s.Dependencies),
                VersionTemplates = Repositories.SelectMany(r => r.Solutions)
                    .Where(s => !string.IsNullOrEmpty(s.VersionTemplatePath))
                    .ToDictionary(s => s.FullPath, s => s.VersionTemplatePath),
                ThirdParty = Repositories.SelectMany(r => r.Solutions).Where(s => s.IsThirdParty).Select(s => s.FullPath).ToList()
            };
            ConfigService.SaveConfig(cfg);
            MessageBox.Show("Config saved to config.yaml");
        }

        private void EditDependencies()
        {
            var all = Repositories.SelectMany(r => r.Solutions).ToList();
            var dlg = new DependencyEditorWindow(all);
            dlg.Owner = Application.Current.MainWindow;
            if (dlg.ShowDialog() == true)
            {
                // changed in-place
                MessageBox.Show("Dependencies updated");
            }
        }

        private async Task BuildSelectedAsync()
        {
            var selected = Repositories.SelectMany(r => r.Solutions).Where(s => s.Selected).ToList();
            if (!selected.Any())
            {
                MessageBox.Show("No solutions selected");
                return;
            }
            try
            {
                var ok = await BuildService.BuildSolutionsInOrderAsync(selected);
                MessageBox.Show(ok ? "Build succeeded" : "Build failed");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Build error: " + ex.Message);
            }
        }

        private void ApplyVersionToSelected()
        {
            var selected = Repositories.SelectMany(r => r.Solutions).Where(s => s.Selected).ToList();
            if (!selected.Any())
            {
                MessageBox.Show("No solutions selected");
                return;
            }
            var input = Microsoft.VisualBasic.Interaction.InputBox("Enter version (e.g. 1.2.3):", "Apply Version", "1.0.0");
            if (string.IsNullOrWhiteSpace(input)) return;

            foreach (var s in selected)
            {
                try
                {
                    // repoPath 为包含 sln 的 repo 根目录（查找关联 repo）
                    var repo = Repositories.FirstOrDefault(r => s.FullPath.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase));
                    var repoPath = repo?.Path ?? Path.GetDirectoryName(s.FullPath);
                    VersionService.ApplyVersionTemplate(s, repoPath, input);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Apply version failed for " + s.FileName + ": " + ex.Message);
                }
            }
            MessageBox.Show("Version applied for selected solutions (if templates provided).");
        }

        private void CreateTagForSelected()
        {
            var selected = Repositories.SelectMany(r => r.Solutions).Where(s => s.Selected).ToList();
            if (!selected.Any())
            {
                MessageBox.Show("No solutions selected");
                return;
            }
            var tag = Microsoft.VisualBasic.Interaction.InputBox("Enter tag name (e.g. v1.0.0):", "Create Tag", "v1.0.0");
            if (string.IsNullOrWhiteSpace(tag)) return;

            foreach (var s in selected)
            {
                try
                {
                    var repo = Repositories.FirstOrDefault(r => s.FullPath.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase));
                    var repoPath = repo?.Path ?? Path.GetDirectoryName(s.FullPath);
                    GitServiceExtensions.CreateAndPushTag(repoPath, tag, $"tag {tag}");
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Create tag failed for " + s.FileName + ": " + ex.Message);
                }
            }
            MessageBox.Show("Tag creation attempted for selected repositories.");
        }

        private void CreateBranchForSelected()
        {
            var branch = Microsoft.VisualBasic.Interaction.InputBox("Enter branch name:", "Create Branch", "feature/new-branch");
            if (string.IsNullOrWhiteSpace(branch)) return;
            var selectedRepos = Repositories.Where(r => r.Solutions.Any(s => s.Selected)).ToList();
            if (!selectedRepos.Any())
            {
                MessageBox.Show("Please select solution(s) in repository to create branch.");
                return;
            }
            foreach (var repo in selectedRepos)
            {
                try
                {
                    GitServiceExtensions.CreateAndCheckoutBranch(repo.Path, branch);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Create branch failed for repo " + repo.Path + ": " + ex.Message);
                }
            }
            MessageBox.Show("Branch created/checked out for selected repositories.");
        }
    }
}