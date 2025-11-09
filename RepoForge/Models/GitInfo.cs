using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RepoForge.Models
{
    public class GitInfo
    {
        public required string CurrentBranch { get; set; }
        public required string LastCommit { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
    }
}