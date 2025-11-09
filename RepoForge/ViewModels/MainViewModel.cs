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

        public IRelayCommand AddRepoCommand => new RelayCommand(AddRepository);
        public IRelayCommand RemoveRepoCommand => new RelayCommand(RemoveSelectedRepository, () => SelectedRepository != null);
        public IRelayCommand ScanSolutionsCommand => new RelayCommand(ScanSolutionsForSelectedRepo, () => SelectedRepository != null);
        public IRelayCommand AddSolutionToRepoCommand => new RelayCommand(AddSolutionToSelectedRepo, () => SelectedRepository != null);
        public IRelayCommand SaveConfigCommand => new RelayCommand(SaveConfig);
        public IRelayCommand ExitCommand => new RelayCommand(() => Application.Current.Shutdown());

        public MainViewModel()
        {
            // load config
            var cfg = ConfigService.LoadConfig();
            foreach (var p in cfg.RepoPaths)
            {
                AddRepoFromPath(p, autoLoad: true);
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
                RepoPaths = Repositories.Select(r => r.Path).ToList()
            };
            ConfigService.SaveConfig(cfg);
            MessageBox.Show("Config saved to config.yaml");
        }
    }
}