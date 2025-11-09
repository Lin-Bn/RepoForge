using LibGit2Sharp;
using RepoForge.Models;

namespace RepoForge.Services
{
    public static class GitService
    {
        public static bool IsGitRepo(string path)
        {
            try
            {
                return Repository.IsValid(path) || Repository.IsValid(System.IO.Path.Combine(path, ".git"));
            }
            catch { return false; }
        }

        public static GitInfo GetGitInfo(string repoPath)
        {
            try
            {
                // Repository will accept a working directory path
                using var repo = new Repository(repoPath);
                var info = new GitInfo
                {
                    CurrentBranch = repo.Head?.FriendlyName ?? "(no head)",
                    LastCommit = repo.Head?.Tip?.MessageShort ?? "(no commits)",
                    Tags = repo.Tags.Select(t => t.FriendlyName).ToList()
                };
                return info;
            }
            catch (Exception ex)
            {
                return new GitInfo
                {
                    CurrentBranch = "(error)",
                    LastCommit = ex.Message,
                    Tags = new System.Collections.Generic.List<string>()
                };
            }
        }
    }
}