using System.Collections.Concurrent;

namespace RepoForge.Services
{
    // 简单的内存凭据存储（按 repoPath 存储 username/password）
    public static class CredentialService
    {
        private static ConcurrentDictionary<string, (string Username, string Password)> _map = new();

        public static void SetCredentials(string repoPath, string username, string password)
        {
            _map[repoPath] = (username, password);
        }

        public static bool TryGetCredentials(string repoPath, out string username, out string password)
        {
            if (_map.TryGetValue(repoPath, out var pair))
            {
                username = pair.Username;
                password = pair.Password;
                return true;
            }
            username = string.Empty;
            password = string.Empty;
            return false;
        }
    }
}