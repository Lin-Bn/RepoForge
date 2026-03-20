using System.Collections.Specialized;
using System.Windows;
using RepoForge.ViewModels;
using System.Diagnostics;

namespace RepoForge
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            var vm = new MainViewModel();
            DataContext = vm;
            vm.OutputLines.CollectionChanged += OnOutputLinesChanged;
        }

        private void OnOutputLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnOutputLinesChanged(sender, e));
                return;
            }
            if (OutputListBox.Items.Count > 0)
                OutputListBox.ScrollIntoView(OutputListBox.Items[^1]);
        }
    }
}