using RepoForge.Models;
using System.IO;

namespace RepoForge.Services
{
    public static class SolutionServices
    {
        public static SolutionInfo ParseSolution(string slnPath)
        {
            var lines = File.ReadAllLines(slnPath);
            var projects = lines
                .Where(line => line.StartsWith("Project("))
                .Select(line => line.Split(',')[1].Trim().Trim('"'))
                .ToList();

            return new SolutionInfo
            {
                SolutionPath = slnPath,
                Projects = projects
            };
        }
    }
}