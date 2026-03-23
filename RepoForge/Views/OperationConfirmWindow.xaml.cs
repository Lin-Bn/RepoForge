using System.Windows;
using RepoForge.ViewModels;

namespace RepoForge.Views;

public partial class OperationConfirmWindow : Window
{
    public OperationConfirmWindow(OperationConfirmArgs args)
    {
        InitializeComponent();
        Title                = args.Title;
        DescriptionText.Text = args.Description;
        Col1HeaderText.Text  = args.Col1Header;
        Col2HeaderText.Text  = args.Col2Header;

        var showCol3 = !string.IsNullOrEmpty(args.Col3Header);
        ItemsList.Tag            = showCol3 ? Visibility.Visible : Visibility.Collapsed;
        Col3HeaderText.Text      = args.Col3Header;
        Col3HeaderText.Visibility = showCol3 ? Visibility.Visible : Visibility.Collapsed;
        if (showCol3) Width = 580;

        ItemsList.ItemsSource = args.Rows;
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
