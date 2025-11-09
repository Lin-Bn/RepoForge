using System.IO;

namespace RepoForge.Services
{
    public static class RepositoryLocator
    {
        public static string? FindGitRoot(string startPath)
        {
            var dir = new DirectoryInfo(startPath);
            while (null != dir)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "git")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            return null;
        }
    }
}