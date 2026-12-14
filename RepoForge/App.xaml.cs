using System.Windows;
using System.Windows.Threading;
using RepoForge.Views;

namespace RepoForge
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            ShowFatalError(
                $"{e.Exception.GetType().Name}: {e.Exception.Message}\n\n{e.Exception.StackTrace}",
                "未处理异常");
            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex)
                ShowFatalError(
                    $"Fatal: {ex.GetType().Name}: {ex.Message}",
                    "致命异常");
        }

        /// <summary>
        /// 启动期异常可能发生在 UI 尚未就绪（或对话框资源加载失败）的时候：
        /// 统一对话框不可用/不可显示时退回系统 MessageBox，保证错误始终可见。
        /// </summary>
        private static void ShowFatalError(string message, string title)
        {
            // 没有 Application（极早期失败/无头环境）时无法加载统一窗口壳，直接走系统兜底。
            if (Application.Current is null)
            {
                MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            try
            {
                // 用户关闭对话框（None）不应再弹一次系统 MessageBox；只有加载/显示异常才回退。
                AppMessageBox.Show(null, message, title, AppMessageSeverity.Error);
            }
            catch
            {
                MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
