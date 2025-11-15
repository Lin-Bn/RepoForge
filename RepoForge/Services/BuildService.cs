using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using RepoForge.Models;

namespace RepoForge.Services
{
    public static class BuildService
    {
        // 拓扑排序，基于 solution.FullPath 的依赖（抛出循环依赖异常）
        public static List<SolutionModel> SortSolutionsByDependencies(IEnumerable<SolutionModel> selected)
        {
            var map = selected.ToDictionary(s => s.FullPath, s => s);
            var visited = new Dictionary<string, int>(); // 0 unvisited, 1 visiting, 2 done
            var result = new List<SolutionModel>();

            void Visit(string key)
            {
                if (!map.ContainsKey(key)) return;
                if (visited.TryGetValue(key, out var state))
                {
                    if (state == 1) throw new Exception("Cycle detected in dependencies involving " + key);
                    if (state == 2) return;
                }
                visited[key] = 1;
                foreach (var dep in map[key].Dependencies ?? Enumerable.Empty<string>())
                    Visit(dep);
                visited[key] = 2;
                result.Add(map[key]);
            }

            foreach (var k in map.Keys)
                if (!visited.ContainsKey(k))
                    Visit(k);

            return result;
        }

        public static async Task<bool> BuildSolutionAsync(SolutionModel sln, string configuration = "Debug")
        {
            if (sln.IsThirdParty) return true;
            var workingDir = System.IO.Path.GetDirectoryName(sln.FullPath) ?? System.IO.Directory.GetCurrentDirectory();

            // 使用 dotnet build，若你更倾向 msbuild.exe，可替换 FileName/Arguments
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"build \"{sln.FullPath}\" -c {configuration}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workingDir
            };

            using var p = Process.Start(psi);
            if (p == null) return false;
            var outText = await p.StandardOutput.ReadToEndAsync();
            var errText = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            // TODO: 将 outText/errText 交给 UI 日志
            return p.ExitCode == 0;
        }

        public static async Task<bool> BuildSolutionsInOrderAsync(IEnumerable<SolutionModel> selected, string configuration = "Debug")
        {
            var ordered = SortSolutionsByDependencies(selected);
            foreach (var s in ordered)
            {
                var ok = await BuildSolutionAsync(s, configuration);
                if (!ok) return false;
            }
            return true;
        }
    }
}