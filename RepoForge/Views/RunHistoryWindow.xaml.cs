using System.Windows;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Views;

public partial class RunHistoryWindow : Window
{
    public RunHistoryWindow(RunHistoryService service)
    {
        InitializeComponent();
        var vm = new RunHistoryViewModel(service);
        vm.Load();
        DataContext = vm;
    }
}
