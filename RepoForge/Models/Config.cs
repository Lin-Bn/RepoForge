using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RepoForge.Models
{
    public class Config
    {
        public string SelectedRepository { get; set; }
        public string SelectedSolution { get; set; }
        public List<string> SelectedProjects { get; set; } = new List<string>();
    }
}