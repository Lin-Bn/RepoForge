using System.IO;

namespace RepoForge.Services
{
    public static class SolutionService
    {
        // Find .sln files under repo (non-recursive first-level, and recursive optionally)
        public static List<string> FindSolutionsInRepo(string repoPath, bool recursive = true)
        {
            var list = new List<string>();
            try
            {
                var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                list = Directory.EnumerateFiles(repoPath, "*.sln", option).ToList();
            }
            catch
            {
                // ignore permission issues
            }
            return list;
        }

        // parse sln to get project lines (simple)
        public static List<string> ParseSolutionProjects(string slnPath)
        {
            var projects = new List<string>();
            try
            {
                var lines = File.ReadAllLines(slnPath);
                foreach (var line in lines)
                {
                    if (line.StartsWith("Project("))
                    {
                        // Format: Project("{...}") = "ProjectName", "path\to\csproj", "{GUID}"
                        var parts = line.Split(',');
                        if (parts.Length >= 2)
                        {
                            var proj = parts[1].Trim().Trim('"');
                            projects.Add(proj);
                        }
                    }
                }
            }
            catch { }
            return projects;
        }
    }
}