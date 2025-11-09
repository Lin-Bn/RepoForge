using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RepoForge.Models
{
    public class SolutionInfo
    {
        public string SolutionPath { get; set; }
        public List<string> Projects { get; set; } = new List<string>();
    }
}