using System.Windows;

namespace RepoForge.Views;

/// <summary>输入工作区名称的小对话框（新建 / 重命名共用）。</summary>
public partial class WorkspaceNameWindow : Window
{
    /// <summary>用户确认后的名称；取消时为 null。</summary>
    public string? ResultName { get; private set; }

    public WorkspaceNameWindow(string title, string initialName)
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = title;
        NameBox.Text = initialName;
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            AppMessageBox.Show(this, "名称不能为空。", Title, AppMessageSeverity.Warning);
            NameBox.Focus();
            return;
        }

        ResultName = name;
        DialogResult = true;
    }
}
