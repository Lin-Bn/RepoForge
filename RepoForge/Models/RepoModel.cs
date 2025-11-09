using System.Collections.ObjectModel;

namespace RepoForge.Models
{
    public class RepoModel
    {
        public string Path { get; set; }
        public string DisplayName => System.IO.Path.GetFileName(Path) ?? Path;
        public GitInfo GitInfo { get; set; } = new GitInfo();
        public ObservableCollection<SolutionModel> Solutions { get; set; } = new ObservableCollection<SolutionModel>();
    }
}