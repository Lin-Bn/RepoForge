using System.Collections.Generic;
using System.Linq;
using System.Windows;
using RepoForge.Services;

namespace RepoForge.Views
{
    public partial class CredentialDialog : Window
    {
        public CredentialDialog(List<string> repoPaths)
        {
            InitializeComponent();
            RepoCombo.ItemsSource = repoPaths;
            if (repoPaths.Any()) RepoCombo.SelectedIndex = 0;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (RepoCombo.SelectedItem == null)
            {
                MessageBox.Show("请选择一个仓库路径。");
                return;
            }

            var repo = RepoCombo.SelectedItem.ToString() ?? "";
            var user = UsernameBox.Text ?? "";
            var pass = PasswordBox.Password ?? "";

            CredentialService.SetCredentials(repo, user, pass);
            this.DialogResult = true;
            this.Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }
}