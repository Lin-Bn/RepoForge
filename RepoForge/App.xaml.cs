using System.Windows;
using System.Windows.Threading;
using RepoForge.Services;
using RepoForge.Views;

namespace RepoForge
{
    public partial class App : Application
    {
        private SingleInstanceGuard? _singleInstanceGuard;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

            // 启动期先切成「显式退出」：第二实例的提示框会成为应用里的第一个窗口，
            // 沿用 OnMainWindowClose 的话提示框一关就会触发一次隐式退出；由这里显式 Shutdown(0) 更可控。
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // 单实例保护必须在创建 MainWindow 之前：已在运行的第二实例不能短暂闪出主窗口。
            if (!TryAcquireSingleInstance())
            {
                NotifyAlreadyRunning();
                Shutdown(0);
                return;
            }

            // 拿到所有权后恢复常规退出语义；即使 MainWindow 构造失败，也不会因
            // OnExplicitShutdown 留下一个没有窗口的进程。
            ShutdownMode = ShutdownMode.OnMainWindowClose;

            // App.xaml 已移除 StartupUri，主窗口在拿到单实例所有权后才手动创建。
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _singleInstanceGuard?.Dispose();
            _singleInstanceGuard = null;

            base.OnExit(e);
        }

        /// <summary>
        /// 获取单实例所有权。拿不到返回 false（调用方提示并退出）；
        /// 极端环境里命名互斥量创建失败时返回 true —— 单实例是体验保护，不应误伤正常启动。
        /// </summary>
        private bool TryAcquireSingleInstance()
        {
            try
            {
                _singleInstanceGuard = new SingleInstanceGuard();
                return _singleInstanceGuard.TryAcquire();
            }
            catch (Exception)
            {
                _singleInstanceGuard?.Dispose();
                _singleInstanceGuard = null;
                return true;
            }
        }

        /// <summary>
        /// 第二实例的提示。这里不创建主窗口，也不能让「提示失败」卡住退出：
        /// 对话框资源加载 / 显示异常一律吞掉，由调用方继续 Shutdown(0)。
        /// </summary>
        private static void NotifyAlreadyRunning()
        {
            try
            {
                // 启动期还没有主窗口，owner 传 null；AppMessageBox 会以屏幕居中显示。
                // 无 Application / 非 UI 线程时它会安全返回 None，不会阻塞。
                AppMessageBox.Show(
                    null,
                    "RepoForge 已在运行，请切换到已打开的窗口。",
                    "RepoForge",
                    AppMessageSeverity.Information);
            }
            catch
            {
                // 统一对话框不可用（主题 / BAML 加载失败等）时直接静默退出，不再弹系统 MessageBox。
            }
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
