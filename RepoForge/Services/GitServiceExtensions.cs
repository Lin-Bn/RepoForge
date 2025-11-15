using LibGit2Sharp;
using System;
using System.IO;

namespace RepoForge.Services
{
    public static class GitServiceExtensions
    {
        // 创建分支并切换
        public static void CreateAndCheckoutBranch(string repoPath, string branchName)
        {
            using var repo = new Repository(repoPath);
            var branch = repo.Branches[branchName] ?? repo.CreateBranch(branchName);
            Commands.Checkout(repo, branch);
        }

        // 切换到已存在分支
        public static void CheckoutBranch(string repoPath, string branchName)
        {
            using var repo = new Repository(repoPath);
            var branch = repo.Branches[branchName] ?? throw new Exception("Branch not found: " + branchName);
            Commands.Checkout(repo, branch);
        }

        // 创建 tag 并推送（简单示例，真实环境需要凭据管理）
        public static void CreateAndPushTag(string repoPath, string tagName, string message = null)
        {
            using var repo = new Repository(repoPath);
            var sig = repo.Config.BuildSignature(DateTimeOffset.Now) ?? new Signature("RepoForge", "repoforge@example.com", DateTimeOffset.Now);
            // 如果 tag 存在则先删除再创建
            var existing = repo.Tags[tagName];
            if (existing != null)
            {
                repo.Tags.Remove(tagName);
            }
            repo.ApplyTag(tagName, sig, message);
            var remote = repo.Network.Remotes["origin"];
            if (remote != null)
            {
                var pushRef = $"refs/tags/{tagName}";
                repo.Network.Push(remote, pushRef, new PushOptions());
            }
        }

        // 更新文件并提交并推送
        public static void UpdateFileAndCommit(string repoPath, string filePath, string newContent, string commitMessage)
        {
            using var repo = new Repository(repoPath);
            var abs = Path.IsPathRooted(filePath) ? filePath : Path.Combine(repoPath, filePath);
            File.WriteAllText(abs, newContent);
            Commands.Stage(repo, abs);
            var sig = repo.Config.BuildSignature(DateTimeOffset.Now) ?? new Signature("RepoForge", "repoforge@example.com", DateTimeOffset.Now);
            repo.Commit(commitMessage, sig, sig);
            var remote = repo.Network.Remotes["origin"];
            if (remote != null)
            {
                repo.Network.Push(remote, repo.Head.CanonicalName, new PushOptions());
            }
        }
    }
}