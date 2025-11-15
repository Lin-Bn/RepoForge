namespace RepoForge.Models
{
    public class SolutionModel
    {
        public string FullPath { get; set; }
        public string FileName => System.IO.Path.GetFileName(FullPath);
        public bool Selected { get; set; } = false;

        // 新增：依赖列表（存储被依赖 solution 的 FullPath）
        public List<string> Dependencies { get; set; } = new List<string>();

        // 标记第三方仓库（不参与编译，但参与版本/tag 管理）
        public bool IsThirdParty { get; set; } = false;

        // 版本文件和模板路径（可为相对路径）
        public string VersionFilePath { get; set; }

        public string VersionTemplatePath { get; set; }

        // 简单唯一 ID（当前使用 FullPath）
        public string Id => FullPath;
    }
}