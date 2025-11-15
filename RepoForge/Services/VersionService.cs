using System;
using System.IO;
using RepoForge.Models;

namespace RepoForge.Services
{
    public static class VersionService
    {
        // 使用模板生成版本文件并提交
        // 模板可包含 {Version} 和 {Date}
        public static void ApplyVersionTemplate(SolutionModel sln, string repoPath, string version)
        {
            var tplPath = sln.VersionTemplatePath;
            if (string.IsNullOrEmpty(tplPath) || !File.Exists(tplPath))
            {
                // 若 solution 未指定模板，尝试 repoPath 对应的 template（由 Config 提供）
                throw new FileNotFoundException("Version template not found for solution: " + sln.FullPath);
            }
            var tpl = File.ReadAllText(tplPath);
            var result = tpl.Replace("{Version}", version).Replace("{Date}", DateTime.UtcNow.ToString("yyyy-MM-dd"));

            var filePath = sln.VersionFilePath;
            if (string.IsNullOrEmpty(filePath))
            {
                // 默认放在 sln 的目录下 VERSION.txt
                filePath = Path.Combine(Path.GetDirectoryName(sln.FullPath) ?? repoPath, "VERSION.txt");
            }
            // 若 filePath 相对则以 repoPath 解析
            var abs = Path.IsPathRooted(filePath) ? filePath : Path.Combine(repoPath, filePath);
            File.WriteAllText(abs, result);

            // 提交并推送
            GitServiceExtensions.UpdateFileAndCommit(repoPath, abs, result, $"Bump version to {version}");
        }
    }
}