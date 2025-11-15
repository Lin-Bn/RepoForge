using Microsoft.Build.Locator;
using RepoForge.Models;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace RepoForge.Services
{
    // 构建冗长度类型（映射到 msbuild /verbosity 和 dotnet -v）
    public enum BuildVerbosity
    {
        Quiet,
        Minimal,
        Normal,
        Detailed,
        Diagnostic
    }

    public static class BuildService
    {
        public static List<SolutionModel> SortSolutionsByDependencies(IEnumerable<SolutionModel> selected)
        {
            var map = selected.ToDictionary(s => s.FullPath, s => s);
            var visited = new Dictionary<string, int>();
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

        private static string MapVerbosityToMsBuild(BuildVerbosity v)
        {
            return v switch
            {
                BuildVerbosity.Quiet => "quiet",
                BuildVerbosity.Minimal => "minimal",
                BuildVerbosity.Normal => "normal",
                BuildVerbosity.Detailed => "detailed",
                BuildVerbosity.Diagnostic => "diagnostic",
                _ => "minimal"
            };
        }

        private static string MapVerbosityToDotNet(BuildVerbosity v)
        {
            // dotnet build accepts minimal, normal, detailed, diagnostic
            return MapVerbosityToMsBuild(v) switch
            {
                "quiet" => "minimal", // dotnet 不支持 quiet，使用 minimal 替代
                var s => s
            };
        }

        private static string? TryLocateMSBuild()
        {
            try
            {
                // 1) 优先读取进程环境变量（App 注册或手动设置）
                var env = Environment.GetEnvironmentVariable("MSBUILD_EXE_PATH");
                if (!string.IsNullOrEmpty(env) && File.Exists(env))
                {
                    LogService.Log(LogLevel.Info, $"Using MSBUILD_EXE_PATH env: {env}");
                    return env;
                }

                // 2) 如果 MSBuildLocator 已注册，尝试列举实例
                try
                {
                    if (!MSBuildLocator.IsRegistered)
                    {
                        try { MSBuildLocator.RegisterDefaults(); }
                        catch (Exception regEx) { LogService.Log(LogLevel.Warn, $"MSBuildLocator.RegisterDefaults() failed: {regEx.Message}"); }
                    }

                    var instances = MSBuildLocator.QueryVisualStudioInstances().ToArray();
                    if (instances.Length > 0)
                    {
                        var instance = instances.OrderByDescending(i => i.Version).First();
                        var candidate = Path.Combine(instance.MSBuildPath ?? string.Empty, "MSBuild.exe");
                        if (File.Exists(candidate)) return candidate;
                        // 递归查找
                        var found = Directory.EnumerateFiles(instance.MSBuildPath ?? string.Empty, "MSBuild.exe", SearchOption.AllDirectories).FirstOrDefault();
                        if (!string.IsNullOrEmpty(found)) return found;
                    }
                    else
                    {
                        LogService.Log(LogLevel.Debug, "MSBuildLocator.QueryVisualStudioInstances returned no instances.");
                    }
                }
                catch (Exception ex)
                {
                    LogService.Log(LogLevel.Debug, "QueryVisualStudioInstances failed: " + ex.Message);
                }

                // 3) 回退查找常见路径（不会依赖 MSBuildLocator）
                var commonCandidates = new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "2022", "BuildTools", "MSBuild", "Current", "Bin", "MSBuild.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "2022", "Community", "MSBuild", "Current", "Bin", "MSBuild.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "2019", "BuildTools", "MSBuild", "Current", "Bin", "MSBuild.exe")
                };
                foreach (var c in commonCandidates)
                {
                    if (File.Exists(c)) return c;
                }
            }
            catch (Exception ex)
            {
                LogService.LogException("TryLocateMSBuild failed", ex);
            }
            return null;
        }

        public static async Task<bool> BuildSolutionAsync(SolutionModel sln, string configuration = "Debug", BuildVerbosity verbosity = BuildVerbosity.Minimal)
        {
            if (sln.IsThirdParty) return true;
            var workingDir = Path.GetDirectoryName(sln.FullPath) ?? Directory.GetCurrentDirectory();

            var msbuildPath = TryLocateMSBuild();
            var msbuildVerb = MapVerbosityToMsBuild(verbosity);
            if (!string.IsNullOrEmpty(msbuildPath) && File.Exists(msbuildPath))
            {
                LogService.Log(LogLevel.Info, $"Using MSBuild at: {msbuildPath} to build {sln.FileName} (Configuration={configuration}, Verbosity={msbuildVerb})");
                var args = $"\"{sln.FullPath}\" /nologo /m /p:Configuration={configuration} /verbosity:{msbuildVerb}";
                return await RunProcessAndLogAsync(msbuildPath, args, workingDir);
            }
            else
            {
                var dotnetVerb = MapVerbosityToDotNet(verbosity);
                LogService.Log(LogLevel.Info, $"MSBuild not located, falling back to dotnet build for {sln.FileName} (Configuration={configuration}, Verbosity={dotnetVerb})");
                var args = $"build \"{sln.FullPath}\" -c {configuration} -v {dotnetVerb}";
                return await RunProcessAndLogAsync("dotnet", args, workingDir);
            }
        }

        private static Task<bool> RunProcessAndLogAsync(string fileName, string args, string workingDir)
        {
            var tcs = new TaskCompletionSource<bool>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = workingDir
                };

                // 关键：指定 UTF-8 编码，避免控制台默认编码导致的乱码
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;

                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };

                p.OutputDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) LogService.Log(LogLevel.Info, e.Data); };
                p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) LogService.Log(LogLevel.Error, e.Data); };

                p.Exited += (s, e) =>
                {
                    var success = p.ExitCode == 0;
                    LogService.Log(LogLevel.Info, $"Process exited ({fileName}) exitCode={p.ExitCode} for arg: {args}");
                    try { p.Dispose(); } catch { }
                    tcs.TrySetResult(success);
                };

                if (!p.Start())
                {
                    LogService.Log(LogLevel.Error, $"Failed to start process {fileName}");
                    tcs.TrySetResult(false);
                }
                else
                {
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                }
            }
            catch (Exception ex)
            {
                LogService.LogException("RunProcessAndLogAsync failed", ex);
                tcs.TrySetResult(false);
            }
            return tcs.Task;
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