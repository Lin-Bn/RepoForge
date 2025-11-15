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
            try
            {
                using var repo = new Repository(repoPath);
                var branch = repo.Branches[branchName] ?? repo.CreateBranch(branchName);
                Commands.Checkout(repo, branch);
                LogService.Log($"Checked out branch {branchName} in {repoPath}");
            }
            catch (Exception ex)
            {
                LogService.LogException("CreateAndCheckoutBranch failed", ex);
                throw;
            }
        }

        // 切换分支
        public static void CheckoutBranch(string repoPath, string branchName)
        {
            try
            {
                using var repo = new Repository(repoPath);
                var branch = repo.Branches[branchName] ?? throw new Exception("Branch not found: " + branchName);
                Commands.Checkout(repo, branch);
                LogService.Log($"Checked out branch {branchName} in {repoPath}");
            }
            catch (Exception ex)
            {
                LogService.LogException("CheckoutBranch failed", ex);
                throw;
            }
        }

        // Create and push tag using stored credentials if present
        public static void CreateAndPushTag(string repoPath, string tagName, string message = null)
        {
            try
            {
                using var repo = new Repository(repoPath);
                var sig = repo.Config.BuildSignature(DateTimeOffset.Now) ?? new Signature("RepoForge", "repoforge@example.com", DateTimeOffset.Now);
                var existing = repo.Tags[tagName];
                if (existing != null) repo.Tags.Remove(tagName);
                repo.ApplyTag(tagName, sig, message);
                LogService.Log($"Created tag {tagName} in {repoPath}");

                var remote = repo.Network.Remotes["origin"];
                if (remote != null)
                {
                    var pushRef = $"refs/tags/{tagName}";
                    var options = new PushOptions();
                    options.CredentialsProvider = (url, usernameFromUrl, types) =>
                    {
                        if (CredentialService.TryGetCredentials(repoPath, out var user, out var pass))
                        {
                            return new UsernamePasswordCredentials { Username = user, Password = pass };
                        }
                        // fallback to default
                        return new DefaultCredentials();
                    };
                    repo.Network.Push(remote, pushRef, options);
                    LogService.Log($"Pushed tag {tagName} to remote {remote.Name} ({remote.Url})");
                }
            }
            catch (Exception ex)
            {
                LogService.LogException("CreateAndPushTag failed", ex);
                throw;
            }
        }

        // Update file, commit and push (uses credentials if available)
        public static void UpdateFileAndCommit(string repoPath, string filePath, string newContent, string commitMessage)
        {
            try
            {
                using var repo = new Repository(repoPath);
                var abs = Path.IsPathRooted(filePath) ? filePath : Path.Combine(repoPath, filePath);
                File.WriteAllText(abs, newContent);
                Commands.Stage(repo, abs);
                var sig = repo.Config.BuildSignature(DateTimeOffset.Now) ?? new Signature("RepoForge", "repoforge@example.com", DateTimeOffset.Now);
                repo.Commit(commitMessage, sig, sig);
                LogService.Log($"Committed {abs} in {repoPath} with message '{commitMessage}'");

                var remote = repo.Network.Remotes["origin"];
                if (remote != null)
                {
                    var options = new PushOptions();
                    options.CredentialsProvider = (url, usernameFromUrl, types) =>
                    {
                        if (CredentialService.TryGetCredentials(repoPath, out var user, out var pass))
                        {
                            return new UsernamePasswordCredentials { Username = user, Password = pass };
                        }
                        return new DefaultCredentials();
                    };
                    repo.Network.Push(remote, repo.Head.CanonicalName, options);
                    LogService.Log($"Pushed branch {repo.Head.FriendlyName} to remote {remote.Name}");
                }
            }
            catch (Exception ex)
            {
                LogService.LogException("UpdateFileAndCommit failed", ex);
                throw;
            }
        }
    }
}