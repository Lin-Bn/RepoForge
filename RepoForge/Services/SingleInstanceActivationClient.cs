using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace RepoForge.Services;

/// <summary>
/// 单实例激活客户端：第二实例启动时连接第一实例的命名管道并写入 <see cref="ActivateMessage"/>，
/// 让第一实例把已有主窗口前置。
/// <para>
/// 超时、没有服务端、管道名非法等所有失败都返回 <c>false</c>，绝不抛异常、也绝不在启动路径上长时间阻塞：
/// 默认只等 <see cref="DefaultConnectTimeoutMilliseconds"/> 毫秒，超时后调用方回退到普通提示。
/// </para>
/// </summary>
public static class SingleInstanceActivationClient
{
    /// <summary><c>AllowSetForegroundWindow(ASFW_ANY)</c> 的进程 id 参数。</summary>
    private const int AsfwAny = -1;

    /// <summary>默认管道名称；必须与服务端 <see cref="SingleInstanceActivationServer.DefaultPipeName"/> 一致。</summary>
    public const string DefaultPipeName = SingleInstanceActivationServer.DefaultPipeName;

    /// <summary>激活请求文本。</summary>
    public const string ActivateMessage = SingleInstanceActivationServer.ActivateMessage;

    /// <summary>默认连接超时：够本地管道完成握手，又不会让第二实例启动卡顿可感知。</summary>
    public const int DefaultConnectTimeoutMilliseconds = 400;

    /// <summary>
    /// 尝试激活已在运行的 RepoForge 窗口。
    /// </summary>
    /// <param name="pipeName">管道名称；为空时使用 <see cref="DefaultPipeName"/>。</param>
    /// <param name="connectTimeoutMilliseconds">连接超时（毫秒）；非正数时使用默认值。</param>
    /// <returns>
    /// <c>true</c> = 已成功连接服务端并写出激活请求（第一实例会自行前置窗口）；
    /// <c>false</c> = 没有服务端 / 超时 / 写入失败，调用方应回退到「已在运行」提示。
    /// </returns>
    public static bool TryActivate(
        string? pipeName = null,
        int connectTimeoutMilliseconds = DefaultConnectTimeoutMilliseconds)
    {
        var name = string.IsNullOrWhiteSpace(pipeName) ? DefaultPipeName : pipeName;
        var timeout = connectTimeoutMilliseconds > 0 ? connectTimeoutMilliseconds : DefaultConnectTimeoutMilliseconds;

        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.None);
            pipe.Connect(timeout);

            // Windows 前台锁定会拒绝后台进程直接 SetForegroundWindow。确认服务端存在后，第二实例
            // 先把「切前台许可」授予第一实例（ASFW_ANY），让旧窗口真的能抢到前台，而不是只闪任务栏。
            AllowSetForegroundWindow(AsfwAny);

            // 一行 UTF-8 文本即可；Flush 后即返回，不等服务端回执（服务端收到后会自行前置窗口）。
            using var writer = new StreamWriter(
                pipe,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                bufferSize: 128,
                leaveOpen: true)
            {
                AutoFlush = true,
            };
            writer.WriteLine(ActivateMessage);
            writer.Flush();
            return true;
        }
        catch (Exception)
        {
            // 超时 / 没有服务端 / 管道被占用 / 权限不足：激活是体验增强，失败一律返回 false。
            return false;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);
}
