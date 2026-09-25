using System.Windows;
using RepoForge.ViewModels;

namespace RepoForge.Views;

public partial class RunHistoryWindow : Window
{
    public RunHistoryWindow()
    {
        InitializeComponent();
        var vm = new RunHistoryViewModel();
        vm.Load();
        DataContext = vm;
    }
}
