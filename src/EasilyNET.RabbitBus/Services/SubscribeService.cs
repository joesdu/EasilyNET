using EasilyNET.RabbitBus.Manager;
using EasilyNET.RabbitBus.Utilities;
using EasilyNET.RabbitBus.Core.Abstraction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EasilyNET.RabbitBus.Services;

/// <summary>
///     <para xml:lang="en">Background service for event subscription and message retry</para>
///     <para xml:lang="zh">用于事件订阅和消息重试的后台服务</para>
/// </summary>
internal sealed class SubscribeService(IServiceProvider sp, PersistentConnection connection, ILogger<SubscribeService> logger) : BackgroundService
{
    /// <summary>
    ///     <para xml:lang="en">Executes the background service to subscribe to events and handle retries</para>
    ///     <para xml:lang="zh">执行后台服务以订阅事件并处理重试</para>
    /// </summary>
    /// <param name="cancelToken">
    ///     <para xml:lang="en">Token to monitor for cancellation requests</para>
    ///     <para xml:lang="zh">用于监控取消请求的令牌</para>
    /// </param>
    protected override async Task ExecuteAsync(CancellationToken cancelToken)
    {
        // Broker 在启动时不可用不应停掉宿主: 等待连接就绪(后台重连已由 PersistentConnection 启动)后再启动消费者。
        // 旧实现直接让异常逃出 ExecuteAsync,默认的 BackgroundServiceExceptionBehavior.StopHost 会停止整个应用;
        // 若配置为 Ignore,则消费者、重连钩子都不会启动,且不会再有任何恢复。
        if (!await WaitForConnectionAsync(cancelToken).ConfigureAwait(false))
        {
            return;
        }
        var ibus = sp.GetRequiredService<IBus>() as EventBus ?? throw new InvalidOperationException("IBus service is not registered or is not of type EventBus.");
        await ibus.RunRabbit(cancelToken).ConfigureAwait(false);
    }

    private async Task<bool> WaitForConnectionAsync(CancellationToken ct)
    {
        try
        {
            await connection.InitializeAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning(ex, "RabbitMQ is not reachable at startup; waiting for background reconnection before starting consumers");
            }
        }
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // GetChannelAsync 会触发并等待后台重连完成
                _ = await connection.GetChannelAsync(ct).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                attempt++;
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug(ex, "Still waiting for RabbitMQ connection (attempt {Attempt})", attempt);
                }
                try
                {
                    await Task.Delay(BackoffUtility.Exponential(Math.Min(attempt, 6), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30)), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }
        return false;
    }
}
