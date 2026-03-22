using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.ViewModels;

namespace RepoForge
{
    public partial class MainWindow : Window
    {
        private ScrollViewer? _outputScrollViewer;

        public MainWindow()
        {
            InitializeComponent();
            var vm = new MainViewModel();
            DataContext = vm;
            vm.OutputLines.CollectionChanged += OnOutputLinesChanged;
            OutputListBox.Loaded += (_, _) => _outputScrollViewer = FindScrollViewer(OutputListBox);
        }

        private void OnOutputLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnOutputLinesChanged(sender, e));
                return;
            }
            _outputScrollViewer?.ScrollToEnd();
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject obj)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
            {
                var child = VisualTreeHelper.GetChild(obj, i);
                if (child is ScrollViewer sv) return sv;
                var result = FindScrollViewer(child);
                if (result != null) return result;
            }
            return null;
        }
    }
}
