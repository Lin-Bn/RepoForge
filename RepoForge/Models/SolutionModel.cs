namespace RepoForge.Models
{
    public class SolutionModel
    {
        public string FullPath { get; set; }
        public string FileName => System.IO.Path.GetFileName(FullPath);
        public bool Selected { get; set; } = false;
    }
}