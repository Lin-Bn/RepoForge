using Microsoft.Build.Locator;
using RepoForge.Services;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace RepoForge
{
    public partial class App : Application
    {
        static App()
        {
            // 最早时机注册编码与 MSBuild（在任何 Microsoft.Build.* 被加载之前）
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            TryRegisterMSBuildStatic();
        }

        public App()
        {
            InitializeComponent();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            LogService.Log(LogLevel.Info, "Application started.");
        }

        private static void TryRegisterMSBuildStatic()
        {
            try
            {
                LogService.Log(LogLevel.Info, "Attempting MSBuild registration (static) ...");

                try
                {
                    if (!MSBuildLocator.IsRegistered)
                    {
                        MSBuildLocator.RegisterDefaults();
                        LogService.Log(LogLevel.Info, "MSBuildLocator.RegisterDefaults() called.");
                    }
                }
                catch (Exception ex)
                {
                    LogService.Log(LogLevel.Warn, "RegisterDefaults() threw: " + ex.Message);
                }

                // 如果注册后能查到实例，记录并返回
                try
                {
                    var instances = MSBuildLocator.QueryVisualStudioInstances().ToArray();
                    if (instances.Length > 0)
                    {
                        var inst = instances.OrderByDescending(i => i.Version).First();
                        LogService.Log(LogLevel.Info, $"MSBuild instances found: {instances.Length}, using: {inst.Name} @ {inst.MSBuildPath}");
                        return;
                    }
                }
                catch (Exception qex)
                {
                    LogService.Log(LogLevel.Debug, $"QueryVisualStudioInstances threw: {qex.Message}");
                }

                LogService.Log(LogLevel.Warn, "No Visual Studio MSBuild instances found via MSBuildLocator. Trying vswhere and common paths...");

                // 使用 vswhere 定位并注册，同时把 msbuild.exe 路径设置到 MSBUILD_EXE_PATH 环境变量
                if (TryRegisterViaVsWhere()) return;

                // 尝试常见路径并注册
                if (TryRegisterViaCommonPaths()) return;

                // 尝试环境变量 MSBUILD_EXE_PATH（如果外部已经设置）
                var env = Environment.GetEnvironmentVariable("MSBUILD_EXE_PATH");
                if (!string.IsNullOrEmpty(env) && File.Exists(env))
                {
                    var dir = Path.GetDirectoryName(env);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        try
                        {
                            MSBuildLocator.RegisterMSBuildPath(dir);
                            LogService.Log(LogLevel.Info, $"Registered MSBuild from env MSBUILD_EXE_PATH: {env}");
                        }
                        catch (Exception ex)
                        {
                            LogService.Log(LogLevel.Warn, "RegisterMSBuildPath failed for env path: " + ex.Message);
                        }
                        return;
                    }
                }

                LogService.Log(LogLevel.Error, "MSBuild could not be located. The app will fall back to 'dotnet build' for building solutions.");
            }
            catch (Exception ex)
            {
                LogService.LogException("TryRegisterMSBuild failed", ex);
            }
        }

        private static bool TryRegisterViaVsWhere()
        {
            try
            {
                var vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
                if (!File.Exists(vswhere))
                {
                    LogService.Log(LogLevel.Debug, $"vswhere not found at {vswhere}");
                    return false;
                }

                var psi = new ProcessStartInfo
                {
                    FileName = vswhere,
                    // 返回 JSON 数组的完整信息，便于解析
                    Arguments = "-latest -products * -requires Microsoft.Component.MSBuild -format json",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var p = Process.Start(psi);
                if (p == null) return false;
                var outp = p.StandardOutput.ReadToEnd().Trim();
                var err = p.StandardError.ReadToEnd().Trim();
                p.WaitForExit();

                if (!string.IsNullOrEmpty(err)) LogService.Log(LogLevel.Debug, $"vswhere stderr: {err}");
                if (string.IsNullOrEmpty(outp))
                {
                    LogService.Log(LogLevel.Debug, "vswhere returned empty output.");
                    return false;
                }

                // outp 可能是 JSON（推荐），也可能是 plain text（如果使用了 -property）
                var installationPaths = new List<string>();

                // 尝试解析为 JSON
                try
                {
                    using var doc = JsonDocument.Parse(outp);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in root.EnumerateArray())
                        {
                            if (item.TryGetProperty("installationPath", out var ip) && ip.ValueKind == JsonValueKind.String)
                            {
                                installationPaths.Add(ip.GetString()!);
                            }
                        }
                    }
                    else if (root.ValueKind == JsonValueKind.Object)
                    {
                        if (root.TryGetProperty("installationPath", out var ip) && ip.ValueKind == JsonValueKind.String)
                        {
                            installationPaths.Add(ip.GetString()!);
                        }
                    }
                }
                catch (JsonException)
                {
                    // 不是 JSON，尝试把 outp 当作单一路径处理（兼容 -property 使用场景）
                    var line = outp.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (!string.IsNullOrEmpty(line))
                    {
                        installationPaths.Add(line.Trim());
                    }
                }

                if (installationPaths.Count == 0)
                {
                    LogService.Log(LogLevel.Debug, "vswhere did not report installationPath in JSON output.");
                    return false;
                }

                // 对每个 installationPath 在其下查找 MSBuild.exe（注意权限异常）
                foreach (var root in installationPaths)
                {
                    try
                    {
                        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                        // 避免遍历系统目录导致权限问题，捕获异常
                        var found = Directory.EnumerateFiles(root, "MSBuild.exe", SearchOption.AllDirectories).FirstOrDefault();
                        if (!string.IsNullOrEmpty(found) && File.Exists(found))
                        {
                            var dir = Path.GetDirectoryName(found);
                            if (!string.IsNullOrEmpty(dir))
                            {
                                try
                                {
                                    MSBuildLocator.RegisterMSBuildPath(dir);
                                    // 写入环境变量，供后续读取（路径为 msbuild.exe 完整路径）
                                    Environment.SetEnvironmentVariable("MSBUILD_EXE_PATH", found, EnvironmentVariableTarget.Process);
                                    LogService.Log(LogLevel.Info, $"Registered MSBuild via vswhere: {found} and set MSBUILD_EXE_PATH.");
                                }
                                catch (Exception ex)
                                {
                                    LogService.Log(LogLevel.Warn, "RegisterMSBuildPath failed for vswhere-found path: " + ex.Message);
                                }
                                return true;
                            }
                        }
                    }
                    catch (UnauthorizedAccessException uex)
                    {
                        LogService.Log(LogLevel.Debug, $"Access denied when scanning '{root}': {uex.Message}");
                        continue;
                    }
                    catch (Exception ex)
                    {
                        LogService.Log(LogLevel.Debug, $"Error scanning '{root}': {ex.Message}");
                        continue;
                    }
                }

                LogService.Log(LogLevel.Debug, "MSBuild.exe not found under any vswhere installationPath(s).");
            }
            catch (Exception ex)
            {
                LogService.LogException("TryRegisterViaVsWhere failed", ex);
            }
            return false;
        }

        private static bool TryRegisterViaCommonPaths()
        {
            try
            {
                var candidates = new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "2022", "BuildTools", "MSBuild", "Current", "Bin", "MSBuild.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "2022", "Community", "MSBuild", "Current", "Bin", "MSBuild.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "2019", "BuildTools", "MSBuild", "Current", "Bin", "MSBuild.exe")
                };

                foreach (var c in candidates)
                {
                    if (File.Exists(c))
                    {
                        var dir = Path.GetDirectoryName(c);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            try
                            {
                                MSBuildLocator.RegisterMSBuildPath(dir);
                                Environment.SetEnvironmentVariable("MSBUILD_EXE_PATH", c, EnvironmentVariableTarget.Process);
                                LogService.Log(LogLevel.Info, $"Registered MSBuild from common path: {c} and set MSBUILD_EXE_PATH.");
                            }
                            catch (Exception ex)
                            {
                                LogService.Log(LogLevel.Warn, "RegisterMSBuildPath failed for common path: " + ex.Message);
                            }
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.LogException("TryRegisterViaCommonPaths failed", ex);
            }
            return false;
        }
    }
}