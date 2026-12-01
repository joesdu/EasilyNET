using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using EasilyNET.Core.Misc;
using EasilyNET.RabbitBus.Abstractions;
using EasilyNET.RabbitBus.Configs;
using EasilyNET.RabbitBus.Delayed;
using EasilyNET.RabbitBus.Metrics;
using EasilyNET.RabbitBus.Utilities;
using EasilyNET.RabbitBus.Core.Abstraction;
using EasilyNET.RabbitBus.Core.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Registry;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace EasilyNET.RabbitBus.Manager;

/// <summary>
/// 重试消息（使用 struct 减少 GC 压力）
/// </summary>
internal readonly record struct RetryMessage
{
    public IEvent Event { get; init; }

    /// <summary>
    /// 发布时使用的事件配置。重试直接复用,避免再次查找注册表
    /// </summary>
    public EventConfiguration Config { get; init; }

    public string? RoutingKey { get; init; }

    public byte? Priority { get; init; }

    /// <summary>
    /// 调用方传入的逐条消息头(不含延迟诊断头与链路追踪头,这些在重投时重新生成)
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Headers { get; init; }

    public int RetryCount { get; init; }

    public DateTime NextRetryTime { get; init; }

    /// <summary>
    /// 延迟消息的期望投递时间(UTC)。为 null 表示这是一条普通消息;
    /// 重试时会按剩余时间重新计算延迟,避免因重试而整体顺延
    /// </summary>
    public DateTime? DeliverAtUtc { get; init; }
}

/// <summary>
/// 事件发布器，负责处理所有事件发布相关逻辑
/// </summary>
/// <remarks>
/// 发布确认跟踪的要点:
/// <list type="bullet">
///     <item>
///     发布序号在每条新通道上都从 1 重新开始,因此未确认项以 (通道纪元, 序号) 为键。
///     共享发布通道每更换一次,纪元加一。
///     </item>
///     <item>
///     确认回调由唯一的发布线程(<see cref="ProcessQueueAsync" />)在首次向新通道发布之前挂载,
///     因此不存在"消息已发出、确认回调尚未挂上"的窗口。
///     </item>
///     <item>旧纪元中尚未确认的消息在切换通道时统一转入重试(至少一次语义)。</item>
///     <item>任何失败(发布异常、Nack、超时、被退回)都进入重试队列,重试次数随消息携带,超过上限写入死信。</item>
/// </list>
/// </remarks>
internal sealed class EventPublisher : IAsyncDisposable
{
    /// <summary>
    /// Global <see cref="ActivitySource" /> for RabbitBus event publishing.
    /// This static instance is intentionally process-wide and lives for the entire
    /// application lifetime, so it is not explicitly disposed.
    /// 全局的 <see cref="ActivitySource" /> 用于 RabbitBus 事件发布跟踪。
    /// 该静态实例设计为随应用程序生命周期一直存在，因此不会显式调用 <c>Dispose</c> 进行释放。
    /// </summary>
    private static readonly ActivitySource s_activitySource = new(Constant.ActivitySourceName);

    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    // 保护: 纪元切换、确认处理、超时处理、重连清理之间的互斥
    private readonly SemaphoreSlim _confirmSemaphore = new(1, 1);
    private readonly Task _confirmTimeoutTask;

    private readonly PersistentConnection _conn;
    private readonly CancellationTokenSource _cts = new();
    private readonly IDeadLetterStore _deadLetterStore;
    private readonly DelayInfrastructure _delay;
    private readonly ILogger<EventBus> _logger;

    // 未确认的发布,键为 (通道纪元, 发布序号)
    private readonly ConcurrentDictionary<ConfirmKey, PendingConfirm> _pending = [];
    private readonly ResiliencePipeline _pipeline;
    private readonly Task _processQueueTask;
    private readonly Channel<PublishContext> _publishChannel;
    private readonly RabbitConfig _rabbitConfig;

    // 重试 Channel（使用 Channel<T> 替代 ConcurrentQueue）
    private readonly Channel<RetryMessage> _retryChannel;
    private readonly IBusSerializer _serializer;
    private readonly SemaphoreSlim? _throttleSemaphore;

    // 当前共享发布通道及其纪元(仅在 _confirmSemaphore 下修改)
    private long _epoch;
    private IChannel? _epochChannel;

    public EventPublisher(PersistentConnection conn, ResiliencePipelineProvider<string> pipelineProvider, IBusSerializer serializer, ILogger<EventBus> logger, IOptionsMonitor<RabbitConfig> options, DelayInfrastructure delay, IDeadLetterStore deadLetterStore)
    {
        _conn = conn;
        _serializer = serializer;
        _logger = logger;
        _delay = delay;
        _deadLetterStore = deadLetterStore;
        _rabbitConfig = options.Get(Constant.OptionName);
        _pipeline = pipelineProvider.GetPipeline(Constant.PublishPipelineName);
        if (_rabbitConfig is { PublisherConfirms: true, MaxOutstandingConfirms: > 0 })
        {
            _throttleSemaphore = new(_rabbitConfig.MaxOutstandingConfirms, _rabbitConfig.MaxOutstandingConfirms);
        }
        // 发布通道无界: 开启确认时由信号量做背压;未开启确认时由调用方自行控制速率
        _publishChannel = Channel.CreateUnbounded<PublishContext>(new()
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
        var retryCapacity = CalcRetryQueueCapacity(_rabbitConfig);
        _retryChannel = retryCapacity > 0
                            ? Channel.CreateBounded<RetryMessage>(new BoundedChannelOptions(retryCapacity)
                            {
                                SingleReader = true,
                                SingleWriter = false,
                                AllowSynchronousContinuations = false,
                                FullMode = BoundedChannelFullMode.Wait // TryWrite 在满时返回 false,由调用方转入死信
                            })
                            : Channel.CreateUnbounded<RetryMessage>(new()
                            {
                                SingleReader = true,
                                SingleWriter = false,
                                AllowSynchronousContinuations = false
                            });
        _processQueueTask = ProcessQueueAsync();
        _confirmTimeoutTask = MonitorConfirmTimeoutsAsync();
    }

    /// <summary>
    /// 重试消息读取器（用于 MessageConfirmService）
    /// </summary>
    public ChannelReader<RetryMessage> RetryMessageReader => _retryChannel.Reader;

    public async ValueTask DisposeAsync()
    {
        _publishChannel.Writer.TryComplete();
        _retryChannel.Writer.TryComplete();
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _processQueueTask.ConfigureAwait(false);
            await _confirmTimeoutTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
        // 让所有仍在等待的调用方尽快结束,避免关闭过程中挂起
        while (_publishChannel.Reader.TryRead(out var queued))
        {
            queued.Tcs.TrySetCanceled();
        }
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var pending))
            {
                pending.Tcs.TrySetCanceled();
            }
        }
        _cts.Dispose();
        _confirmSemaphore.Dispose();
        _throttleSemaphore?.Dispose();
    }

    /// <summary>
    /// 计算重试队列容量: RetryQueueMaxSize &gt; 0 时直接使用;否则按可用内存占比估算;两者都不可用时不限制
    /// </summary>
    private static int CalcRetryQueueCapacity(RabbitConfig config)
    {
        if (config.RetryQueueMaxSize > 0)
        {
            return config.RetryQueueMaxSize;
        }
        var ratio = Math.Clamp(config.RetryQueueMaxMemoryRatio, 0, 0.25);
        if (ratio <= 0 || config.RetryQueueAvgEntryBytes <= 0)
        {
            return 0;
        }
        var available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (available <= 0)
        {
            return 0;
        }
        var capacity = (long)(available * ratio / config.RetryQueueAvgEntryBytes);
        return (int)Math.Clamp(capacity, 1_000, int.MaxValue);
    }

    // 计算指数退避时间 2^n * 1s 带上限
    private static TimeSpan CalcBackoff(int retryCount) => BackoffUtility.Exponential(retryCount, MinRetryDelay, MinRetryDelay, MaxRetryDelay);

    private static BasicProperties BuildBasicProperties(EventConfiguration config, IEvent @event, byte priority, Activity? activity = null, IReadOnlyDictionary<string, object?>? headers = null)
    {
        var bp = new BasicProperties
        {
            Persistent = true,
            DeliveryMode = DeliveryModes.Persistent,
            Priority = priority,
            // MessageId 用于把 basic.return(不可路由退回)关联回对应的待确认发布
            MessageId = @event.EventId
        };
        if (config.Headers.Count > 0)
        {
            bp.Headers = new Dictionary<string, object?>(config.Headers);
        }
        // Per-message headers override the static per-event configuration headers.
        if (headers is { Count: > 0 })
        {
            bp.Headers ??= new Dictionary<string, object?>();
            foreach (var kv in headers)
            {
                bp.Headers[kv.Key] = kv.Value;
            }
        }
        if (activity is null)
        {
            return bp;
        }
        bp.Headers ??= new Dictionary<string, object?>();
        if (activity.Id is not null)
        {
            bp.Headers["traceparent"] = activity.Id;
        }
        if (activity.TraceStateString is not null)
        {
            bp.Headers["tracestate"] = activity.TraceStateString;
        }
        return bp;
    }

    /// <summary>
    /// 为延迟消息追加诊断用消息头。阶梯本身完全依靠路由键路由，这些头仅用于排查与延迟精度统计
    /// </summary>
    private static IReadOnlyDictionary<string, object?>? MergeDelayHeaders(IReadOnlyDictionary<string, object?>? headers, DelayPublishPlan? delay)
    {
        if (delay is not { } plan)
        {
            return headers;
        }
        var merged = headers is { Count: > 0 } ? new Dictionary<string, object?>(headers) : new Dictionary<string, object?>();
        merged[DelayHeaders.DelaySeconds] = plan.DelaySeconds;
        merged[DelayHeaders.DeliverAt] = plan.DeliverAtUtc.ToString("O");
        merged[DelayHeaders.DelayAddress] = plan.Address;
        return merged;
    }

    private static void SetDelayTags(Activity? activity, DelayPublishPlan? delay)
    {
        if (activity is null || delay is not { } plan)
        {
            return;
        }
        activity.SetTag("messaging.rabbitmq.delay_seconds", plan.DelaySeconds);
        activity.SetTag("messaging.rabbitmq.delay_address", plan.Address);
        activity.SetTag("messaging.rabbitmq.delay_level_exchange", plan.LevelExchange);
    }

    private static Activity? StartPublishActivity(EventConfiguration config, string? routingKey, DelayPublishPlan? delay, string? eventId)
    {
        // ReSharper disable once ExplicitCallerInfoArgument
        var activity = s_activitySource.StartActivity("rabbitmq.publish", ActivityKind.Producer);
        if (activity is null)
        {
            return null;
        }
        activity.SetTag("messaging.system", "rabbitmq");
        activity.SetTag("messaging.destination", config.Exchange.Name);
        activity.SetTag("messaging.destination_kind", "exchange");
        activity.SetTag("messaging.rabbitmq.routing_key", routingKey ?? config.Exchange.RoutingKey);
        if (eventId is not null)
        {
            activity.SetTag("messaging.message.id", eventId);
        }
        SetDelayTags(activity, delay);
        return activity;
    }

    private async Task ProcessQueueAsync()
    {
        var reader = _publishChannel.Reader;
        var declaredExchanges = new HashSet<string>();
        var ladderDeclared = false; // 延迟阶梯拓扑在每条通道上只声明一次
        IChannel? lastChannel = null;
        var currentEpoch = 0L;
        var consecutiveErrors = 0; // 连续错误计数
        try
        {
            while (await reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var context))
                {
                    ConfirmKey? key = null;
                    try
                    {
                        // 1. 获取通道。通道发生变化时,先挂载确认回调并清理旧纪元,再在新通道上发布任何消息
                        var channel = await _conn.GetChannelAsync(_cts.Token).ConfigureAwait(false);
                        if (!ReferenceEquals(channel, lastChannel))
                        {
                            currentEpoch = await SwitchEpochAsync(channel).ConfigureAwait(false);
                            declaredExchanges.Clear();
                            ladderDeclared = false;
                            lastChannel = channel;
                        }

                        // 2. 确保交换机。延迟消息发布到阶梯入口交换机，因此需要的是阶梯拓扑而非目标交换机
                        if (context.Delay is null)
                        {
                            if (context.Config.Exchange.Type != EModel.None && !declaredExchanges.Contains(context.Config.Exchange.Name))
                            {
                                await EnsureExchangeAsync(channel, context.Config, _cts.Token).ConfigureAwait(false);
                                declaredExchanges.Add(context.Config.Exchange.Name);
                            }
                        }
                        else if (!ladderDeclared)
                        {
                            // 声明是幂等的，正常情况下 EventBus 启动时已完成，这里兜住"仅发布方"或通道重建的场景
                            await _delay.DeclareTopologyAsync(channel, _cts.Token).ConfigureAwait(false);
                            ladderDeclared = true;
                        }

                        // 3. 注册发布确认 (信号量已在入队前获取)
                        if (_rabbitConfig.PublisherConfirms)
                        {
                            var sequenceNumber = await channel.GetNextPublishSequenceNumberAsync(_cts.Token).ConfigureAwait(false);
                            var confirmKey = new ConfirmKey(currentEpoch, sequenceNumber);
                            var pending = new PendingConfirm(context, DateTime.UtcNow + TimeSpan.FromMilliseconds(_rabbitConfig.ConfirmTimeoutMs));
                            if (!_pending.TryAdd(confirmKey, pending))
                            {
                                // 纪元保证了键的唯一性;若仍冲突说明跟踪状态已损坏,宁可失败也不覆盖他人的等待项
                                throw new InvalidOperationException($"Duplicate publisher confirm key {confirmKey}.");
                            }
                            key = confirmKey;
                            RabbitBusMetrics.OutstandingConfirms.Add(1);
                        }

                        // 4. 发布消息
                        var item = context;
                        if (_logger.IsEnabled(LogLevel.Trace))
                        {
                            _logger.LogTrace("Publishing event: {EventName} with ID: {EventId}, Key: {Key}", item.Event.GetType().Name, item.Event.EventId, key);
                        }
                        // 延迟消息走阶梯入口交换机 + 阶梯路由键；Headers 交换机忽略路由键，固定使用空字符串
                        var effectiveExchange = item.Delay?.LevelExchange ?? item.Config.Exchange.Name;
                        var effectiveRoutingKey = item.Delay is { } plan
                                                      ? plan.RoutingKey
                                                      : item.Config.Exchange.Type == EModel.Headers
                                                          ? string.Empty
                                                          : item.RoutingKey ?? item.Config.Exchange.RoutingKey;
                        // mandatory: true so an unroutable message is returned (OnBasicReturn) and observable,
                        // instead of being silently discarded yet positively confirmed by the broker.
                        if (_rabbitConfig.PublisherConfirms)
                        {
                            // Confirms on: the sequence number was pre-allocated and registered above, so the
                            // publish MUST happen exactly once. Re-publishing on failure is handled by the
                            // confirm-timeout / nack / failure -> retry-channel path.
                            await channel.BasicPublishAsync(effectiveExchange, effectiveRoutingKey, true, item.Properties, item.Body, _cts.Token).ConfigureAwait(false);
                        }
                        else
                        {
                            // No confirms: there is no sequence-number coupling, so transient-retry is safe here.
                            await _pipeline.ExecuteAsync(async ct =>
                            {
                                await channel.BasicPublishAsync(effectiveExchange, effectiveRoutingKey, true, item.Properties, item.Body, ct).ConfigureAwait(false);
                            }, _cts.Token).ConfigureAwait(false);
                            item.Tcs.TrySetResult(true);
                        }
                        if (item.Delay is { } published)
                        {
                            RabbitBusMetrics.PublishedDelayed.Add(1);
                            RabbitBusMetrics.DelayRequestedSeconds.Record(published.DelaySeconds);
                        }
                        else
                        {
                            RabbitBusMetrics.PublishedNormal.Add(1);
                        }

                        // 成功处理，重置错误计数
                        consecutiveErrors = 0;
                    }
                    catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                    {
                        context.Tcs.TrySetCanceled();
                        throw;
                    }
                    catch (Exception ex)
                    {
                        consecutiveErrors++;
                        HandlePublishFailure(context, key, ex);

                        // 指数退避，防止 CPU 空转和日志泛滥
                        var delay = BackoffUtility.Exponential(consecutiveErrors, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));
                        if (_logger.IsEnabled(LogLevel.Warning))
                        {
                            _logger.LogWarning("ProcessQueueAsync encountered error. Backing off for {Delay}ms (Attempt {Attempt})", delay.TotalMilliseconds, consecutiveErrors);
                        }
                        await Task.Delay(delay, _cts.Token).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
        catch (Exception ex)
        {
            if (_logger.IsEnabled(LogLevel.Critical))
            {
                _logger.LogCritical(ex, "EventPublisher background task failed unexpectedly");
            }
        }
    }

    /// <summary>
    /// 切换到新的共享发布通道: 纪元加一,挂载携带纪元的确认回调,并把旧纪元的未确认项转入重试
    /// </summary>
    private async Task<long> SwitchEpochAsync(IChannel channel)
    {
        await _confirmSemaphore.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            var epoch = ++_epoch;
            _epochChannel = channel;
            if (_rabbitConfig.PublisherConfirms)
            {
                channel.BasicAcksAsync += (_, ea) => CleanOutstandingConfirmsAsync(epoch, ea.DeliveryTag, ea.Multiple, false);
                channel.BasicNacksAsync += (_, ea) =>
                {
                    if (_logger.IsEnabled(LogLevel.Warning))
                    {
                        _logger.LogWarning("Message nack-ed: DeliveryTag={DeliveryTag}, Multiple={Multiple}", ea.DeliveryTag, ea.Multiple);
                    }
                    return CleanOutstandingConfirmsAsync(epoch, ea.DeliveryTag, ea.Multiple, true);
                };
            }
            channel.BasicReturnAsync += (_, ea) => OnBasicReturn(epoch, ea);
            FailStaleLocked(epoch, "publisher channel replaced");
            return epoch;
        }
        finally
        {
            _confirmSemaphore.Release();
        }
    }

    private async Task EnsureExchangeAsync(IChannel channel, EventConfiguration config, CancellationToken ct)
    {
        // 创建参数字典的副本，避免修改共享配置对象
        var args = config.Exchange.Arguments.Count > 0
                       ? new Dictionary<string, object?>(config.Exchange.Arguments)
                       : [];
        await DeclareExchangeAsync(channel, config, args, ct).ConfigureAwait(false);
    }

    private async Task ThrottleIfNeededAsync(CancellationToken ct)
    {
        if (_throttleSemaphore is null)
        {
            return;
        }
        await _throttleSemaphore.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task MonitorConfirmTimeoutsAsync()
    {
        // 统一由后台处理确认超时：清理未确认项、入重试队列、更新指标、释放背压。
        var tick = TimeSpan.FromMilliseconds(200);
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await Task.Delay(tick, _cts.Token).ConfigureAwait(false);
                if (_pending.IsEmpty)
                {
                    continue;
                }
                var now = DateTime.UtcNow;
                var expired = false;
                foreach (var kv in _pending)
                {
                    if (kv.Value.Deadline <= now)
                    {
                        expired = true;
                        break;
                    }
                }
                if (expired)
                {
                    await HandleConfirmTimeoutsAsync(now).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
        catch (Exception ex)
        {
            if (_logger.IsEnabled(LogLevel.Critical))
            {
                _logger.LogCritical(ex, "EventPublisher confirm-timeout monitor failed unexpectedly");
            }
        }
    }

    private async Task HandleConfirmTimeoutsAsync(DateTime now)
    {
        await _confirmSemaphore.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            foreach (var key in _pending.Keys)
            {
                if (!_pending.TryGetValue(key, out var pending) || pending.Deadline > now || !_pending.TryRemove(key, out pending))
                {
                    continue;
                }
                if (_logger.IsEnabled(LogLevel.Warning))
                {
                    _logger.LogWarning("Publisher confirm timeout. Re-enqueueing {EventType} ID {EventId}, Key {Key}, RetryCount {Retry}",
                        pending.Context.Event.GetType().Name, pending.Context.Event.EventId, key, pending.Context.RetryCount + 1);
                }
                ScheduleRetry(pending.Context, now);
                pending.Tcs.TrySetException(new TimeoutException($"Publisher confirm timed out ({key}). The message will be retried."));
                ReleasePending();
            }
        }
        finally
        {
            _confirmSemaphore.Release();
        }
    }

    public async Task Publish<T>(EventConfiguration config, T @event, string? routingKey = null, byte? priority = 0, IReadOnlyDictionary<string, object?>? headers = null, DelayPublishPlan? delay = null, CancellationToken cancellationToken = default) where T : IEvent
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var activity = StartPublishActivity(config, routingKey, delay, @event.EventId);
        var tcs = await EnqueueAsync(config, @event, routingKey, priority, headers, delay, 0, activity, cancellationToken).ConfigureAwait(false);
        if (_rabbitConfig.PublisherConfirms)
        {
            // 调用方取消只结束等待;消息已交给发布管道,其结果(含重试)由管道负责
            _ = await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task PublishBatch<T>(EventConfiguration config, IEnumerable<T> events, string? routingKey = null, byte? priority = 0, IReadOnlyDictionary<string, object?>? headers = null, DelayPublishPlan? delay = null, CancellationToken cancellationToken = default) where T : IEvent
    {
        var list = events as IList<T> ?? events.ToList();
        if (list.Count is 0)
        {
            return;
        }
        using var activity = StartPublishActivity(config, routingKey, delay, null);
        var tasks = _rabbitConfig.PublisherConfirms ? new List<Task<bool>>(list.Count) : null;
        foreach (var @event in list)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tcs = await EnqueueAsync(config, @event, routingKey, priority, headers, delay, 0, activity, cancellationToken).ConfigureAwait(false);
            tasks?.Add(tcs.Task);
        }
        if (tasks is { Count: > 0 })
        {
            try
            {
                // 确认超时由后台 MonitorConfirmTimeoutsAsync 负责，超时会使对应任务以 TimeoutException 结束
                var results = await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);
                if (Array.Exists(results, r => !r))
                {
                    throw new IOException("One or more messages in the batch were nacked or returned by the broker. They will be retried.");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (_logger.IsEnabled(LogLevel.Error))
                {
                    _logger.LogError(ex, "Error waiting for batch publisher confirms");
                }
                throw;
            }
        }
    }

    /// <summary>
    /// 重新发布一条重试消息。只负责入队,不等待确认: 结果(成功、再次失败转入重试或死信)全部由发布管道处理,
    /// 调用方不得再自行重新调度,否则会重复投递
    /// </summary>
    public async Task RepublishAsync(RetryMessage message, CancellationToken cancellationToken)
    {
        DelayPublishPlan? plan = null;
        if (message.DeliverAtUtc is { } deliverAt && _delay.Enabled)
        {
            // 延迟消息按剩余时间重投，保持原定的投递时刻；已到期则立即发布到目标交换机
            var remaining = deliverAt - DateTime.UtcNow;
            if (DelayLadder.ToDelaySeconds(remaining) > 0)
            {
                plan = _delay.CreatePlan(message.Config, message.RoutingKey, remaining);
            }
        }
        using var activity = StartPublishActivity(message.Config, message.RoutingKey, plan, message.Event.EventId);
        activity?.SetTag("messaging.rabbitmq.retry_count", message.RetryCount);
        _ = await EnqueueAsync(message.Config, message.Event, message.RoutingKey, message.Priority, message.Headers, plan, message.RetryCount, activity, cancellationToken).ConfigureAwait(false);
        RabbitBusMetrics.PublishRetried.Add(1);
    }

    /// <summary>
    /// 获取背压许可后序列化并写入发布队列。许可在消息离开跟踪(确认/失败/超时)时释放
    /// </summary>
    private async Task<TaskCompletionSource<bool>> EnqueueAsync(EventConfiguration config, IEvent @event, string? routingKey, byte? priority, IReadOnlyDictionary<string, object?>? headers, DelayPublishPlan? delay, int retryCount, Activity? activity, CancellationToken cancellationToken)
    {
        await ThrottleIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var written = false;
        try
        {
            var body = _serializer.Serialize(@event, @event.GetType());
            var properties = BuildBasicProperties(config, @event, priority.GetValueOrDefault(), activity, MergeDelayHeaders(headers, delay));
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var context = new PublishContext(@event, routingKey, priority, headers, properties, body, tcs, config, delay, retryCount);
            await _publishChannel.Writer.WriteAsync(context, cancellationToken).ConfigureAwait(false);
            written = true;
            return tcs;
        }
        finally
        {
            // 仅在未成功写入通道时释放：若已写入，释放由确认/失败/超时路径统一处理，避免重复释放
            if (!written)
            {
                _throttleSemaphore?.Release();
            }
        }
    }

    private async Task OnBasicReturn(long epoch, BasicReturnEventArgs ea)
    {
        if (_logger.IsEnabled(LogLevel.Warning))
        {
            _logger.LogWarning("Message returned: ReplyCode={ReplyCode}, ReplyText={ReplyText}, Exchange={Exchange}, RoutingKey={RoutingKey}, MessageId={MessageId}", ea.ReplyCode, ea.ReplyText, ea.Exchange, ea.RoutingKey, ea.BasicProperties.MessageId);
        }
        RabbitBusMetrics.PublishReturned.Add(1);
        var messageId = ea.BasicProperties.MessageId;
        if (messageId is null || !_rabbitConfig.PublisherConfirms)
        {
            return;
        }
        // Broker 对被退回的 mandatory 消息仍会回 ack。标记对应的待确认项,ack 到达时按失败处理并转入重试
        await _confirmSemaphore.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            foreach (var kv in _pending)
            {
                if (kv.Key.Epoch == epoch && !kv.Value.Returned && kv.Value.Context.Event.EventId == messageId)
                {
                    kv.Value.Returned = true;
                    break;
                }
            }
        }
        finally
        {
            _confirmSemaphore.Release();
        }
    }

    /// <summary>
    /// 连接重连后调用: 清理已失效通道上的未确认项。只清理旧纪元,当前纪元的通道若仍然可用则保持不动,
    /// 避免把重连后已在新通道上正常发布的消息误判为失败而重复投递
    /// </summary>
    public async Task OnConnectionReconnected()
    {
        await _confirmSemaphore.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            var keepFrom = _epochChannel is { IsOpen: true } ? _epoch : _epoch + 1;
            FailStaleLocked(keepFrom, "connection reconnected");
        }
        finally
        {
            _confirmSemaphore.Release();
        }
    }

    /// <summary>
    /// 把纪元小于 <paramref name="keepFromEpoch" /> 的未确认项转入重试。调用方必须持有 _confirmSemaphore
    /// </summary>
    private void FailStaleLocked(long keepFromEpoch, string reason)
    {
        var count = 0;
        var now = DateTime.UtcNow;
        foreach (var key in _pending.Keys)
        {
            if (key.Epoch >= keepFromEpoch || !_pending.TryRemove(key, out var pending))
            {
                continue;
            }
            ScheduleRetry(pending.Context, now);
            pending.Tcs.TrySetResult(false);
            ReleasePending();
            count++;
        }
        if (count > 0 && _logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Re-enqueued {Count} unconfirmed publishes for retry ({Reason})", count, reason);
        }
    }

    private async Task CleanOutstandingConfirmsAsync(long epoch, ulong deliveryTag, bool multiple, bool nack)
    {
        await _confirmSemaphore.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            List<ConfirmKey> keys;
            if (multiple)
            {
                keys = [];
                foreach (var kv in _pending)
                {
                    if (kv.Key.Epoch == epoch && kv.Key.Sequence <= deliveryTag)
                    {
                        keys.Add(kv.Key);
                    }
                }
            }
            else
            {
                keys = [new(epoch, deliveryTag)];
            }
            var acked = 0;
            var failed = 0;
            var now = DateTime.UtcNow;
            foreach (var key in keys)
            {
                if (!_pending.TryRemove(key, out var pending))
                {
                    continue;
                }
                if (nack || pending.Returned)
                {
                    // Nack 或被退回(不可路由): 视为失败,带上累计重试次数转入重试,超限后由重试服务写入死信
                    ScheduleRetry(pending.Context, now);
                    pending.Tcs.TrySetResult(false);
                    failed++;
                }
                else
                {
                    // TrySetResult: 发布失败路径可能已先行完成该 TCS
                    pending.Tcs.TrySetResult(true);
                    acked++;
                }
                ReleasePending();
            }
            if (acked > 0)
            {
                RabbitBusMetrics.ConfirmAck.Add(acked);
            }
            if (failed > 0)
            {
                RabbitBusMetrics.ConfirmNack.Add(failed);
            }
        }
        finally
        {
            _confirmSemaphore.Release();
        }
    }

    private void ReleasePending()
    {
        RabbitBusMetrics.OutstandingConfirms.Add(-1);
        _throttleSemaphore?.Release();
    }

    /// <summary>
    /// 把一次失败的发布转入重试队列(重试次数 +1)。队列已满或已关闭时直接写入死信,保证消息不会被静默丢弃
    /// </summary>
    private void ScheduleRetry(PublishContext context, DateTime now)
    {
        var retry = new RetryMessage
        {
            Event = context.Event,
            Config = context.Config,
            RoutingKey = context.RoutingKey,
            Priority = context.Priority,
            Headers = context.Headers,
            RetryCount = context.RetryCount + 1,
            NextRetryTime = now + CalcBackoff(context.RetryCount),
            DeliverAtUtc = context.Delay?.DeliverAtUtc
        };
        if (_retryChannel.Writer.TryWrite(retry))
        {
            RabbitBusMetrics.RetryEnqueued.Add(1);
            return;
        }
        if (_logger.IsEnabled(LogLevel.Error))
        {
            _logger.LogError("Retry queue is full or closed; dead-lettering {EventType} ID {EventId}", context.Event.GetType().Name, context.Event.EventId);
        }
        _ = StoreDeadLetterAsync(retry);
    }

    private async Task StoreDeadLetterAsync(RetryMessage message)
    {
        RabbitBusMetrics.PublishDiscarded.Add(1);
        RabbitBusMetrics.DeadLettered.Add(1);
        try
        {
            await _deadLetterStore.StoreAsync(new DeadLetterMessage(message.Event.GetType().Name, message.Event.EventId, DateTime.UtcNow, message.RetryCount, message.Event)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (_logger.IsEnabled(LogLevel.Error))
            {
                _logger.LogError(ex, "Failed to store dead-letter message {EventType} ID {EventId}", message.Event.GetType().Name, message.Event.EventId);
            }
        }
    }

    private bool ShouldSkipExchangeDeclare(EventConfiguration config) => config.SkipExchangeDeclare ?? _rabbitConfig.SkipExchangeDeclare;

    private async Task DeclareExchangeAsync(IChannel channel, EventConfiguration config, IDictionary<string, object?>? arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (ShouldSkipExchangeDeclare(config))
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("Skipping exchange declaration for {ExchangeName} as SkipExchangeDeclare is enabled", config.Exchange.Name);
            }
            return;
        }
        try
        {
            await channel.ExchangeDeclareAsync(config.Exchange.Name, config.Exchange.Type.Description, config.Exchange.Durable, config.Exchange.AutoDelete, arguments, false, false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex.Message.Contains("inequivalent arg", StringComparison.OrdinalIgnoreCase))
        {
            // 声明失败时 Broker 已关闭该通道,在同一通道上再次声明必然失败,因此不做原地重试,直接给出明确的配置错误
            if (_logger.IsEnabled(LogLevel.Error))
            {
                _logger.LogError(ex, "Exchange {ExchangeName} exists with different arguments. Expected type: {ExpectedType}. Fix the configuration or set SkipExchangeDeclare=true", config.Exchange.Name, config.Exchange.Type.Description);
            }
            throw new InvalidOperationException($"Exchange '{config.Exchange.Name}' exists with different arguments. Expected type: {config.Exchange.Type.Description}. Please fix the exchange configuration or set SkipExchangeDeclare=true", ex);
        }
    }

    /// <summary>
    /// 发布失败: 结束跟踪、释放背压,并把消息转入重试(而非丢弃)
    /// </summary>
    private void HandlePublishFailure(PublishContext context, ConfirmKey? key, Exception ex)
    {
        if (_logger.IsEnabled(LogLevel.Error))
        {
            _logger.LogError(ex, "Publish failed for event {EventType} ID {EventId}; the message will be retried", context.Event.GetType().Name, context.Event.EventId);
        }
        var tracked = false;
        if (key is { } k && _pending.TryRemove(k, out _))
        {
            tracked = true;
            ReleasePending();
        }
        else if (key is null)
        {
            // 尚未注册确认(例如获取通道失败)时,许可仍由本消息持有
            _throttleSemaphore?.Release();
        }
        // key 非空但已不在表中: 已被确认/超时/重连路径处理并重新调度,这里不能重复调度
        if (key is null || tracked)
        {
            ScheduleRetry(context, DateTime.UtcNow);
        }
        context.Tcs.TrySetException(ex);
    }

    private readonly record struct ConfirmKey(long Epoch, ulong Sequence)
    {
        public override string ToString() => $"{Epoch}:{Sequence}";
    }

    private sealed class PendingConfirm(PublishContext context, DateTime deadline)
    {
        public PublishContext Context { get; } = context;

        public DateTime Deadline { get; } = deadline;

        public TaskCompletionSource<bool> Tcs => Context.Tcs;

        /// <summary>
        /// 已收到 basic.return(不可路由)。仅在 _confirmSemaphore 下读写
        /// </summary>
        public bool Returned { get; set; }
    }

    private sealed record PublishContext(
        IEvent Event,
        string? RoutingKey,
        byte? Priority,
        IReadOnlyDictionary<string, object?>? Headers,
        BasicProperties Properties,
        ReadOnlyMemory<byte> Body,
        TaskCompletionSource<bool> Tcs,
        EventConfiguration Config,
        DelayPublishPlan? Delay,
        int RetryCount);
}
