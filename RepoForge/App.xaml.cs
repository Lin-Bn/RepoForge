using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using RepoForge.Services;
using RepoForge.Views;

namespace RepoForge
{
    public partial class App : Application
    {
        private SingleInstanceGuard? _singleInstanceGuard;
        private SingleInstanceActivationServer? _activationServer;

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
                // 第二实例：先请求第一实例把已有窗口前置。激活成功说明第一实例确实在运行，
                // 静默退出即可；只有激活失败（服务未就绪 / 旧版本实例）才回退到提示。
                if (!TryActivateRunningInstance())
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

            // 主窗口就绪后再开始监听：第一实例的窗口必然已经可见，第二实例的激活不会落空。
            StartActivationServer(window);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // 先关监听再释放单实例锁：避免新实例刚拿到锁、旧监听却还在（或已消失）的空窗。
            _activationServer?.Dispose();
            _activationServer = null;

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
        /// 第二实例尝试激活已有窗口。客户端自身已保证快速失败，这里再兜一层：
        /// 激活只是体验增强，任何异常都按「激活失败」处理，由调用方回退到提示。
        /// </summary>
        private static bool TryActivateRunningInstance()
        {
            try
            {
                return SingleInstanceActivationClient.TryActivate();
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 第一实例启动激活监听。监听失败（端口被占用、权限受限等）不影响正常使用，
        /// 只是第二实例会退回到「已在运行」提示，因此这里吞掉异常并清理半成品。
        /// </summary>
        private void StartActivationServer(MainWindow window)
        {
            try
            {
                _activationServer = new SingleInstanceActivationServer(
                    onActivate: () => ActivateMainWindow(window));
                _activationServer.Start();
            }
            catch (Exception)
            {
                _activationServer?.Dispose();
                _activationServer = null;
            }
        }

        /// <summary>
        /// 把第二实例的激活请求切回 UI 线程执行。监听回调在后台线程，
        /// 这里只做 <c>BeginInvoke</c> 投递（不阻塞监听、也不等待 UI），窗口正在关闭时直接忽略。
        /// </summary>
        private static void ActivateMainWindow(MainWindow window)
        {
            try
            {
                var dispatcher = window.Dispatcher;
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    return;

                if (dispatcher.CheckAccess())
                    BringMainWindowToFront(window);
                else
                    dispatcher.BeginInvoke(new Action(() => BringMainWindowToFront(window)));
            }
            catch (Exception)
            {
                // Dispatcher 已停止 / 窗口已关闭：激活失败无需打扰用户。
            }
        }

        /// <summary>
        /// 恢复并前置主窗口：最小化时先 Show / 还原，再 Activate；
        /// <c>Activate</c> 只影响 WPF 内部焦点，真正抢到前台还需要 Win32 <c>SetForegroundWindow</c>。
        /// </summary>
        private static void BringMainWindowToFront(MainWindow window)
        {
            try
            {
                if (!window.IsVisible)
                    window.Show();

                window.WindowState = WindowState.Normal;
                window.Activate();

                var handle = new WindowInteropHelper(window).Handle;
                if (handle != IntPtr.Zero)
                    SetForegroundWindow(handle);
            }
            catch (Exception)
            {
                // 窗口已关闭等极端场景：激活失败不应影响应用运行。
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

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
