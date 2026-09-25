using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Navigation;
using RepoForge.Plugins;

namespace RepoForge.Views;

public partial class AboutWindow : Window
{
    public AboutWindow(IReadOnlyList<IPlugin>? plugins = null)
    {
        InitializeComponent();

        var asm = Assembly.GetExecutingAssembly();

        var version = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? asm.GetName().Version?.ToString()
                      ?? "—";
        var plusIndex = version.IndexOf('+');
        if (plusIndex >= 0) version = version[..plusIndex];
        VersionText.Text = $"Version {version}";

        var description = asm.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description ?? string.Empty;
        DescriptionText.Text = description;

        var copyright = asm.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;
        CopyrightText.Text = copyright;

        if (plugins != null)
            PluginList.ItemsSource = plugins;
    }

    private void OnNavigate(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }
}
