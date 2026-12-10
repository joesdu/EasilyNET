using EasilyNET.RabbitBus.Abstractions;
using EasilyNET.RabbitBus.Configs;
using EasilyNET.RabbitBus.Manager;
using EasilyNET.RabbitBus.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EasilyNET.RabbitBus.Services;

/// <summary>
/// 消息重试服务: 按计划时间重新发布失败的消息,超过最大重试次数后写入死信。
/// </summary>
/// <remarks>
/// 重新发布通过 <see cref="EventPublisher.RepublishAsync" /> 进行,重试次数随消息携带;
/// 再次失败时由发布管道自行转入重试队列,本服务不再重复调度。
/// </remarks>
internal sealed class MessageConfirmService(EventPublisher eventPublisher, ILogger<MessageConfirmService> logger, IOptionsMonitor<RabbitConfig> options, IDeadLetterStore deadLetterStore) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryReader = eventPublisher.RetryMessageReader;
        try
        {
            await foreach (var msg in retryReader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    // 还没到重试时间则等待。Channel<T> 没有"放回队首"的语义,就地等待即可
                    var delay = msg.NextRetryTime - DateTime.UtcNow;
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
                    }
                    var maxRetries = options.Get(Constant.OptionName).RetryCount;
                    if (msg.RetryCount > maxRetries)
                    {
                        await DeadLetterAsync(msg, maxRetries, stoppingToken).ConfigureAwait(false);
                        continue;
                    }
                    await eventPublisher.RepublishAsync(msg, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 只可能是入队前的失败(例如序列化异常): 这类错误重试无意义,直接写入死信,避免消息静默丢失
                    if (logger.IsEnabled(LogLevel.Error))
                    {
                        logger.LogError(ex, "Failed to re-enqueue retry message {EventType} ID {EventId}; dead-lettering it", msg.Event.GetType().Name, msg.Event.EventId);
                    }
                    await DeadLetterAsync(msg, options.Get(Constant.OptionName).RetryCount, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 宿主关闭
        }
    }

    private async Task DeadLetterAsync(RetryMessage msg, int maxRetries, CancellationToken ct)
    {
        RabbitBusMetrics.PublishDiscarded.Add(1);
        RabbitBusMetrics.DeadLettered.Add(1);
        try
        {
            await deadLetterStore.StoreAsync(new DeadLetterMessage(msg.Event.GetType().Name, msg.Event.EventId, DateTime.UtcNow, msg.RetryCount, msg.Event), ct).ConfigureAwait(false);
        }
        catch (Exception dlEx) when (dlEx is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(dlEx, "Failed to store dead-letter message {EventType} ID {EventId}", msg.Event.GetType().Name, msg.Event.EventId);
            }
        }
        if (logger.IsEnabled(LogLevel.Warning))
        {
            logger.LogWarning("Dead-lettered message {EventType} ID {EventId} after {RetryCount} retries (limit {Limit})", msg.Event.GetType().Name, msg.Event.EventId, msg.RetryCount, maxRetries);
        }
    }
}
