using LibGit2Sharp;
using RepoForge.Models;

namespace RepoForge.Services
{
    public static class GitService
    {
        public static bool IsGitRepo(string path) => Repository.IsValid(path);

        public static GitInfo GetGitInfo(string path)
        {
            using var repo = new Repository(path);
            return new GitInfo
            {
                CurrentBranch = repo.Head.FriendlyName,
                LastCommit = repo.Head.Tip.MessageShort,
                Tags = repo.Tags.Select(t => t.FriendlyName).ToList()
            };
        }
    }
}