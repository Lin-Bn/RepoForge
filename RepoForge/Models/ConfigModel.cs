using System.Collections.Generic;

namespace RepoForge.Models
{
    public class ConfigModel
    {
        // 保留原有 repo 路径列表
        public List<string> RepoPaths { get; set; } = new List<string>();

        // 以 solution fullpath 为键，值为依赖列表（每个值也是 solution fullpath）
        public Dictionary<string, List<string>> Dependencies { get; set; } = new Dictionary<string, List<string>>();

        // repo 或 solution -> 模板路径（用于版本文件生成）
        public Dictionary<string, string> VersionTemplates { get; set; } = new Dictionary<string, string>();

        // 第三方仓库路径列表（不参与编译）
        public List<string> ThirdParty { get; set; } = new List<string>();
    }
}