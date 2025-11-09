using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoForge.Models;
using RepoForge.Services;
using System.Collections.ObjectModel;
using System.IO;

namespace RepoForge.ViewModels
{
    public class MainViewModel : ObservableObject
    {
        private string repoPath;
        private string slnPath;
        private GitInfo gitInfo;
        private SolutionInfo slnInfo;

        public string RepoPath
        {
            get => repoPath;
            set => SetProperty(ref repoPath, value);
        }

        public string SlnPath
        {
            get => slnPath;
            set => SetProperty(ref slnPath, value);
        }

        public GitInfo GitInfo
        {
            get => gitInfo;
            set => SetProperty(ref gitInfo, value);
        }

        public SolutionInfo SlnInfo
        {
            get => slnInfo;
            set => SetProperty(ref slnInfo, value);
        }

        public ObservableCollection<string> SelectedProjects { get; set; } = new ObservableCollection<string>();

        public IRelayCommand SelectRepoCommand => new RelayCommand(SelectRepo);
        public IRelayCommand SelectSlnCommand => new RelayCommand(SelectSln);

        public MainViewModel()
        {
            var config = ConfigService.LoadConfig();
            if (!string.IsNullOrEmpty(config.SelectedRepository))
            {
                LoadRepo(config.SelectedRepository);
            }

            if (!string.IsNullOrEmpty(config.SelectedSolution))
            {
                LoadSln(config.SelectedSolution);
            }
        }

        private void SelectRepo()
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog();
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                LoadRepo(dlg.SelectedPath);
                SaveConfig();
            }
        }

        private void SelectSln()
        {
            var dlg = new System.Windows.Forms.OpenFileDialog
            {
                Filter = "Solution files (*.sln)|*.sln"
            };

            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                LoadSln(dlg.FileName);
                SaveConfig();
            }
        }

        private void LoadRepo(string path)
        {
            if (!GitService.IsGitRepo(path))
            {
                System.Windows.MessageBox.Show("Not valid git repo");
                return;
            }

            RepoPath = path;
            GitInfo = GitService.GetGitInfo(path);
        }

        private void LoadSln(string path)
        {
            SlnPath = path;
            SlnInfo = SolutionServices.ParseSolution(path);
            SelectedProjects.Clear();
            foreach (var p in SlnInfo.Projects)
            {
                SelectedProjects.Add(p);
            }
        }

        private void SaveConfig()
        {
            var config = new Config
            {
                SelectedRepository = RepoPath,
                SelectedSolution = SlnPath,
                SelectedProjects = SelectedProjects.ToList()
            };
            ConfigService.SaveConfig(config);
        }
    }
}