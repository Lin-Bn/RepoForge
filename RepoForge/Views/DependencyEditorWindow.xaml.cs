using RepoForge.Models;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace RepoForge.Views
{
    public partial class DependencyEditorWindow : Window
    {
        private List<SolutionModel> _all;

        public DependencyEditorWindow(List<SolutionModel> allSolutions)
        {
            InitializeComponent();
            _all = allSolutions ?? new List<SolutionModel>();
            TargetCombo.ItemsSource = _all;
            TargetCombo.SelectedIndex = 0;
            RefreshCandidates();
            TargetCombo.SelectionChanged += (s, e) => RefreshCandidates();
        }

        private void RefreshCandidates()
        {
            CandidatesList.Items.Clear();
            var target = TargetCombo.SelectedItem as SolutionModel;
            foreach (var cand in _all)
            {
                if (target != null && cand.FullPath == target.FullPath) continue;
                var cb = new CheckBox { Content = cand.FileName, Tag = cand, IsChecked = target?.Dependencies?.Contains(cand.FullPath) == true };
                var tb = new TextBlock { Text = cand.FullPath, FontSize = 10 };
                var sp = new StackPanel { Orientation = Orientation.Vertical };
                sp.Children.Add(cb);
                sp.Children.Add(tb);
                CandidatesList.Items.Add(sp);
            }
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            var target = TargetCombo.SelectedItem as SolutionModel;
            if (target == null) { DialogResult = false; Close(); return; }
            var newDeps = new List<string>();
            foreach (StackPanel sp in CandidatesList.Items)
            {
                var cb = sp.Children.OfType<CheckBox>().FirstOrDefault();
                var cand = cb?.Tag as SolutionModel;
                if (cb?.IsChecked == true && cand != null)
                {
                    newDeps.Add(cand.FullPath);
                }
            }
            target.Dependencies = newDeps;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}