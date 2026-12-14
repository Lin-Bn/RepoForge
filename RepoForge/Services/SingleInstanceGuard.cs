using System.Threading;

namespace RepoForge.Services;

/// <summary>
/// 单实例保护：用一个命名互斥量（Mutex）表示「RepoForge 正在运行」。
/// <para>
/// 默认名称 <see cref="DefaultName"/> 使用 <c>Local\</c> 命名空间（只覆盖当前登录会话），
/// 而不是 <c>Global\</c>：后者在终端服务 / 受限账户下可能因权限不足而创建失败，
/// 而单实例本来只需要保证「同一个桌面会话里只有一个窗口」。
/// </para>
/// <para>
/// <see cref="TryAcquire"/> 返回 <c>true</c> 表示本实例拿到了唯一所有权；返回 <c>false</c>
/// 表示已有另一个实例（本进程或其他进程）持有同名互斥量。用完调用 <see cref="Dispose"/> 释放。
/// 获取与释放应在同一线程上（应用里就是 UI 线程）：Windows 只允许持有者线程 ReleaseMutex。
/// </para>
/// <para>
/// 为什么还要一张进程内登记表：Windows Mutex 的所有权是「线程」级的，同一线程可以重入
/// <c>WaitOne</c>，于是同进程里的第二个 Guard 会假阳性。先查登记表再 <c>WaitOne(0)</c>，
/// 既保留跨进程语义，又让「同进程两个 Guard」真正互斥（窗口级测试依赖这一点）。
/// </para>
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    /// <summary>默认互斥量名称。<c>Local\</c> 命名空间避免 <c>Global\</c> 的跨会话权限问题。</summary>
    public const string DefaultName = @"Local\RepoForge.SingleInstance";

    /// <summary>进程内「哪个名称被哪个 Guard 持有」的登记表；锁内完成登记与释放，避免竞态。</summary>
    private static readonly object RegistryGate = new();
    private static readonly Dictionary<string, SingleInstanceGuard> ProcessHolders = new(StringComparer.Ordinal);

    private readonly Mutex _mutex;
    private bool _acquired;
    private bool _disposed;
    private int _ownerThreadId;

    /// <summary>创建一个 Guard；<paramref name="name"/> 为空时使用 <see cref="DefaultName"/>。</summary>
    public SingleInstanceGuard(string? name = null)
    {
        Name = string.IsNullOrWhiteSpace(name) ? DefaultName : name;
        _mutex = new Mutex(initiallyOwned: false, Name);
    }

    /// <summary>互斥量名称，即跨进程的唯一标识。</summary>
    public string Name { get; }

    /// <summary>本 Guard 当前是否持有互斥量。</summary>
    public bool IsAcquired => _acquired;

    /// <summary>
    /// 尝试获取单实例所有权。已获取时重复调用返回 <c>true</c>（幂等）；
    /// Guard 已释放后调用会抛 <see cref="ObjectDisposedException"/>。
    /// </summary>
    /// <returns><c>true</c> = 当前实例是唯一实例；<c>false</c> = 已有其他实例在运行。</returns>
    public bool TryAcquire()
    {
        lock (RegistryGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_acquired) return true;

            // Mutex 对同一线程可重入：先看登记表，避免同进程第二个 Guard 假阳性。
            if (ProcessHolders.TryGetValue(Name, out var holder) && !ReferenceEquals(holder, this))
                return false;

            bool acquired;
            try
            {
                acquired = _mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                // 上一个持有者进程没 ReleaseMutex 就退出了（崩溃 / 被强杀）：所有权已转给本次等待者。
                acquired = true;
            }

            if (acquired)
            {
                _acquired = true;
                _ownerThreadId = Environment.CurrentManagedThreadId;
                ProcessHolders[Name] = this;
            }

            return acquired;
        }
    }

    /// <summary>
    /// 释放互斥量（可重复调用）。换线程调用时无法 ReleaseMutex（只有持有者线程可以），
    /// 这里退化为关闭句柄：命名对象会随最后一个句柄关闭而销毁，不会把下一次启动挡在门外。
    /// </summary>
    public void Dispose()
    {
        lock (RegistryGate)
        {
            if (_disposed) return;
            _disposed = true;

            if (ProcessHolders.TryGetValue(Name, out var holder) && ReferenceEquals(holder, this))
                ProcessHolders.Remove(Name);

            if (_acquired && _ownerThreadId == Environment.CurrentManagedThreadId)
            {
                try { _mutex.ReleaseMutex(); }
                catch (ApplicationException)
                {
                    // 已被异常路径释放：重复释放不应冒泡到退出流程。
                }
            }

            _acquired = false;
            _mutex.Dispose();
        }
    }
}
