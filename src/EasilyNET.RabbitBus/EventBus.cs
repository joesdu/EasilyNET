using EasilyNET.Core.Misc;
using EasilyNET.RabbitBus.Configs;
using EasilyNET.RabbitBus.Delayed;
using EasilyNET.RabbitBus.Manager;
using EasilyNET.RabbitBus.Core.Abstraction;
using EasilyNET.RabbitBus.Core.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EasilyNET.RabbitBus;

internal sealed class EventBus(
    PersistentConnection conn,
    EventConfigurationRegistry eventRegistry,
    ConsumerManager consumerManager,
    EventPublisher eventPublisher,
    EventHandlerInvoker handlerInvoker,
    DelayInfrastructure delayInfrastructure,
    ILogger<EventBus> logger,
    IOptionsMonitor<RabbitConfig> options) : IBus
{
    private int _consumersStarted;

    private RabbitConfig Config => options.Get(Constant.OptionName);

    public async Task Publish<T>(T @event, string? routingKey = null, byte? priority = 0, IReadOnlyDictionary<string, object?>? headers = null, CancellationToken cancellationToken = default) where T : IEvent => await PublishInternal(@event, routingKey, priority, headers, null, cancellationToken).ConfigureAwait(false);

    public async Task PublishBatch<T>(IEnumerable<T> events, string? routingKey = null, byte? priority = 0, IReadOnlyDictionary<string, object?>? headers = null, CancellationToken cancellationToken = default) where T : IEvent => await PublishBatchInternal(events, routingKey, priority, headers, null, cancellationToken).ConfigureAwait(false);

    public async Task PublishDelayed<T>(T @event, TimeSpan delay, string? routingKey = null, byte? priority = 0, IReadOnlyDictionary<string, object?>? headers = null, CancellationToken cancellationToken = default) where T : IEvent => await PublishInternal(@event, routingKey, priority, headers, delay, cancellationToken).ConfigureAwait(false);

    public async Task PublishAt<T>(T @event, DateTimeOffset deliverAt, string? routingKey = null, byte? priority = 0, IReadOnlyDictionary<string, object?>? headers = null, CancellationToken cancellationToken = default) where T : IEvent => await PublishInternal(@event, routingKey, priority, headers, deliverAt - DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);

    public async Task PublishDelayedBatch<T>(IEnumerable<T> events, TimeSpan delay, string? routingKey = null, byte? priority = 0, IReadOnlyDictionary<string, object?>? headers = null, CancellationToken cancellationToken = default) where T : IEvent => await PublishBatchInternal(events, routingKey, priority, headers, delay, cancellationToken).ConfigureAwait(false);

    public async Task PublishDelayed(object @event, Type eventType, TimeSpan delay, string? routingKey = null, byte? priority = 0, IReadOnlyDictionary<string, object?>? headers = null, CancellationToken cancellationToken = default) => await PublishObjectInternal(@event, eventType, routingKey, priority, headers, delay, cancellationToken).ConfigureAwait(false);

    public async Task Publish(object @event, Type eventType, string? routingKey = null, byte? priority = 0, IReadOnlyDictionary<string, object?>? headers = null, CancellationToken cancellationToken = default) => await PublishObjectInternal(@event, eventType, routingKey, priority, headers, null, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 异步初始化EventBus
    /// </summary>
    private async Task InitializeAsync(CancellationToken ct)
    {
        // 先注册连接事件: 即使后续初始化步骤失败,重连后仍能恢复
        RegisterConnectionEvents(ct);
        // 交换机类型不匹配属于配置错误,按设计在启动期快速失败(异常向上传播);其余验证问题只记录日志
        await ValidateExchangesOnStartupAsync(ct).ConfigureAwait(false);
        // 发布确认回调由 EventPublisher 在首次使用新通道时自行挂载,这里无需注册
        try
        {
            await DeclareDelayTopologyAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        try
        {
            await StartConsumersOnceAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 宿主关闭
        }
        catch (Exception ex)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to start RabbitMQ consumers");
            }
        }
    }

    /// <summary>
    /// 启动消费者循环(整个生命周期仅一次)。
    /// 消费者循环自带自愈能力: 通道/连接断开后会自行重建通道并重新订阅,因此重连时绝不能再启动一批,
    /// 否则每次重连都会叠加一整套消费者与通道(有效 prefetch 成倍放大、单消费者顺序被破坏、通道泄漏)
    /// </summary>
    private async Task StartConsumersOnceAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _consumersStarted, 1) != 0)
        {
            return;
        }
        await RestartRabbit(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 注册连接事件
    /// </summary>
    private void RegisterConnectionEvents(CancellationToken ct)
    {
        conn.ConnectionDisconnected += (_, _) =>
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning("RabbitMQ connection disconnected. Stopping consumers...");
            }
        };
        // EventHandler 上的 async lambda 即 async void: 异常若不在此处捕获,会成为线程池上的未处理异常并导致进程崩溃
        conn.ConnectionReconnected += async (_, _) =>
        {
            try
            {
                if (logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation("RabbitMQ connection reconnected. Reinitializing publisher channel...");
                }
                // 注意: 不能清空处理器缓存。该缓存由不可变的事件注册表推导而来,
                // 清空后到重建前的窗口内到达的消息会因"无订阅"被 Nack(requeue=false)而丢失

                // 把已失效通道上的未确认发布转入重试(只清理旧通道,新通道上的发布不受影响)
                await eventPublisher.OnConnectionReconnected().ConfigureAwait(false);
                await DeclareDelayTopologyAsync(ct).ConfigureAwait(false);
                // 仅当启动阶段未能拉起消费者时才在此补启动；已在运行的消费者循环会自行恢复
                await StartConsumersOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 宿主关闭
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(LogLevel.Error))
                {
                    logger.LogError(ex, "Failed to reinitialize after RabbitMQ reconnection");
                }
            }
        };
    }

    private async Task RestartRabbit(CancellationToken cancellationToken)
    {
        await consumerManager.InitializeConsumers((eventType, ea, channel, consumerIndex, ct) =>
            handlerInvoker.HandleReceivedEvent(eventType, ea, channel, consumerIndex, handlerInvoker.EventHandlerCache, ct), cancellationToken).ConfigureAwait(false);
    }

    internal async Task RunRabbit(CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 声明延迟阶梯拓扑。使用独立通道，避免声明失败(例如已存在参数不兼容的同名队列)连带关闭共享的发布通道
    /// </summary>
    private async Task DeclareDelayTopologyAsync(CancellationToken ct)
    {
        if (!delayInfrastructure.Enabled)
        {
            return;
        }
        PersistentConnection.ChannelLease? lease = null;
        try
        {
            lease = await conn.CreateDedicatedChannelAsync(ct).ConfigureAwait(false);
            await delayInfrastructure.DeclareTopologyAsync(lease.Channel, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to declare the delay ladder topology. Delayed publishing will fail until the topology exists");
            }
        }
        finally
        {
            if (lease is not null)
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 在启动阶段验证所有配置的交换机
    /// </summary>
    private async Task ValidateExchangesOnStartupAsync(CancellationToken ct)
    {
        var configurations = eventRegistry.GetAllConfigurations().ToHashSet();
        if (configurations.Count == 0)
        {
            return;
        }
        // 一次性快照配置，避免 LINQ 谓词中多次访问 IOptionsMonitor 拿到不同快照
        var cfg = Config;
        // 过滤出需要验证的配置
        var configsToValidate = configurations
                                .Where(c => c.Exchange.Type != EModel.None &&
                                            !(c.SkipExchangeDeclare ?? cfg.SkipExchangeDeclare) &&
                                            (c.ValidateExchangeOnStartup ?? cfg.ValidateExchangesOnStartup))
                                .ToList();
        if (configsToValidate.Count == 0)
        {
            return;
        }
        var validatedExchanges = new HashSet<string>();
        foreach (var config in from config in configsToValidate let exchangeKey = $"{config.Exchange.Name}:{config.Exchange.Type}" where validatedExchanges.Add(exchangeKey) select config)
        {
            // 每次验证使用独立的临时通道: 声明失败(例如交换机尚不存在,首次部署时很常见)会导致 Broker 关闭所在通道。
            // 若复用共享发布通道,第一个失败就会关闭它,后续交换机全部以 AlreadyClosed 失败,类型不匹配也就检测不到了
            PersistentConnection.ChannelLease? lease = null;
            try
            {
                lease = await conn.CreateDedicatedChannelAsync(ct).ConfigureAwait(false);
                // 使用passive模式验证交换机是否存在
                await lease.Channel.ExchangeDeclareAsync(config.Exchange.Name, config.Exchange.Type.Description, config.Exchange.Durable, config.Exchange.AutoDelete, config.Exchange.Arguments, true, false, ct).ConfigureAwait(false);
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug("Exchange {ExchangeName} validated successfully with type {Type}", config.Exchange.Name, config.Exchange.Type.Description);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 类型不匹配会以 InvalidOperationException 抛出(启动期快速失败),其余情况只记录日志
                HandleExchangeValidationException(ex, config);
            }
            finally
            {
                if (lease is not null)
                {
                    try
                    {
                        await lease.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception disposeEx)
                    {
                        if (logger.IsEnabled(LogLevel.Debug))
                        {
                            logger.LogDebug(disposeEx, "Error disposing validation channel for exchange {ExchangeName}", config.Exchange.Name);
                        }
                    }
                }
            }
        }
    }

    private void HandleExchangeValidationException(Exception ex, EventConfiguration config)
    {
        if (ex.Message.Contains("inequivalent arg 'type'", StringComparison.OrdinalIgnoreCase))
        {
            var errorMessage = $"""
                                Exchange '{config.Exchange.Name}' type mismatch detected during startup validation. 
                                Expected: {config.Exchange.Type.Description}. 
                                This will cause connection closures during runtime. 
                                Please fix the exchange configuration or set SkipExchangeDeclare=true.
                                """;
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "{ErrorMessage}", errorMessage);
            }

            // 在启动阶段发现类型不匹配时，抛出异常让应用fail fast
            throw new InvalidOperationException(errorMessage, ex);
        }
        if (ex.Message.Contains("NOT_FOUND", StringComparison.OrdinalIgnoreCase))
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning("Exchange {ExchangeName} does not exist. It will be created during first publish operation.", config.Exchange.Name);
            }
        }
        else
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning(ex, "Failed to validate exchange {ExchangeName}", config.Exchange.Name);
            }
        }
    }

    #region Internal Publish Helpers

    /// <summary>
    /// 计算延迟发布计划。非正延迟等同于立即发送(返回 null);未启用延迟投递却请求延迟时快速失败
    /// </summary>
    private DelayPublishPlan? CreateDelayPlan(EventConfiguration config, string? routingKey, TimeSpan? delay)
    {
        if (delay is not { } value || DelayLadder.ToDelaySeconds(value) <= 0)
        {
            return null;
        }
        if (!delayInfrastructure.Enabled)
        {
            throw new InvalidOperationException("Delayed delivery is disabled. Enable it with WithDelayedDelivery() on the RabbitBus builder before publishing delayed messages.");
        }
        return delayInfrastructure.CreatePlan(config, routingKey, value);
    }

    private async Task PublishObjectInternal(object @event, Type eventType, string? routingKey, byte? priority, IReadOnlyDictionary<string, object?>? headers, TimeSpan? delay, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (@event is not IEvent evt)
        {
            throw new ArgumentException("Event must implement IEvent", nameof(@event));
        }
        var config = eventRegistry.GetConfiguration(eventType);
        if (config is null || !config.Enabled)
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning("Event {EventType} is not registered or disabled.", eventType.Name);
            }
            return;
        }
        // 配置类错误(未启用延迟、延迟超出阶梯上限)属于调用方问题，直接抛出而不是被下面的兜底日志吞掉
        var plan = CreateDelayPlan(config, routingKey, delay);
        try
        {
            await eventPublisher.Publish(config, evt, routingKey, priority, headers, plan, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to publish{Kind}event {EventType} ID {EventId}", plan is null ? " " : " delayed ", eventType.Name, evt.EventId);
            }
        }
    }

    private async Task PublishInternal<T>(T @event, string? routingKey, byte? priority, IReadOnlyDictionary<string, object?>? headers, TimeSpan? delay, CancellationToken ct) where T : IEvent
    {
        ct.ThrowIfCancellationRequested();
        var config = eventRegistry.GetConfiguration<T>();
        if (config is null || !config.Enabled)
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning("Event {EventType} is not registered or disabled.", typeof(T).Name);
            }
            return;
        }
        var plan = CreateDelayPlan(config, routingKey, delay);
        try
        {
            await eventPublisher.Publish(config, @event, routingKey, priority, headers, plan, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to publish event {EventType} ID {EventId}", @event.GetType().Name, @event.EventId);
            }
            // Swallow: retry subsystem will handle nacks/timeouts
        }
    }

    private async Task PublishBatchInternal<T>(IEnumerable<T> events, string? routingKey, byte? priority, IReadOnlyDictionary<string, object?>? headers, TimeSpan? delay, CancellationToken ct) where T : IEvent
    {
        ct.ThrowIfCancellationRequested();
        // 避免多次枚举
        if (events is not ICollection<T> list)
        {
            list = [.. events];
        }
        if (list.Count == 0)
        {
            return;
        }
        var config = eventRegistry.GetConfiguration<T>();
        if (config is null || !config.Enabled)
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning("Event {EventType} is not registered or disabled.", typeof(T).Name);
            }
            return;
        }
        var plan = CreateDelayPlan(config, routingKey, delay);
        try
        {
            await eventPublisher.PublishBatch(config, list, routingKey, priority, headers, plan, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to publish batch events {EventType} (Count={Count})", typeof(T).Name, list.Count);
            }
        }
    }

    #endregion
}