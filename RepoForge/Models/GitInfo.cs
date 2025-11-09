using System.Collections.Generic;

namespace RepoForge.Models
{
    public class GitInfo
    {
        public string CurrentBranch { get; set; }
        public string LastCommit { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
    }
}