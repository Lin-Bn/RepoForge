using System.ComponentModel;
using System.Windows;
using RepoForge.ViewModels;

namespace RepoForge.Views;

public partial class ReleaseWizardWindow : Window
{
    private readonly ReleaseWizardViewModel _vm;

    public ReleaseWizardWindow(ReleaseWizardViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;
        vm.RequestClose += Close;
        Closing += OnClosing;
    }

    protected override void OnClosed(EventArgs e)
    {
        _vm.RequestClose -= Close;
        base.OnClosed(e);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_vm.IsRunning) return;
        e.Cancel = true;
        _vm.CancelCommand.Execute(null);
    }
}
