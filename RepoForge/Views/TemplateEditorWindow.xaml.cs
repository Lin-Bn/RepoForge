using System.Windows;

namespace RepoForge.Views;

public partial class TemplateEditorWindow : Window
{
    public TemplateEditorWindow()
    {
        InitializeComponent();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (DataContext is ViewModels.TemplateEditorViewModel vm)
            vm.RequestClose += SetDialogResult;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (DataContext is ViewModels.TemplateEditorViewModel vm)
            vm.RequestClose -= SetDialogResult;
    }

    private void SetDialogResult(bool result) => DialogResult = result;
}
