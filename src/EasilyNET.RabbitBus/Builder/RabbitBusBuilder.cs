using EasilyNET.RabbitBus.Configs;
using EasilyNET.RabbitBus.Delayed;
using EasilyNET.RabbitBus.Core.Abstraction;
using EasilyNET.RabbitBus.Core.Enums;
using Polly;
using RabbitMQ.Client;

// ReSharper disable UnusedMember.Global

namespace EasilyNET.RabbitBus.Builder;

/// <summary>
///     <para xml:lang="en">Fluent builder for RabbitMQ configuration</para>
///     <para xml:lang="zh">RabbitMQ配置的流畅构建器</para>
/// </summary>
public sealed class RabbitBusBuilder
{
    private RabbitConfig Config { get; } = new();

    private EventConfigurationRegistry EventRegistry { get; } = new();

    /// <summary>
    ///     <para xml:lang="en">Configure RabbitMQ connection</para>
    ///     <para xml:lang="zh">配置RabbitMQ连接</para>
    /// </summary>
    /// <param name="configure">
    ///     <para xml:lang="en">Connection configuration action</para>
    ///     <para xml:lang="zh">连接配置操作</para>
    /// </param>
    public RabbitBusBuilder WithConnection(Action<ConnectionFactory> configure)
    {
        var factory = new ConnectionFactory();
        configure.Invoke(factory);

        // 从ConnectionFactory复制配置到RabbitConfig
        Config.Host = factory.HostName;
        Config.UserName = factory.UserName;
        Config.PassWord = factory.Password;
        Config.VirtualHost = factory.VirtualHost;
        Config.Port = factory.Port;
        Config.ConnectionString = factory.Uri;
        // 保留委托本身: 上面只复制了少数字段,Ssl、心跳、认证机制等设置需在创建真正的 ConnectionFactory 时重新应用
        Config.ConnectionFactoryConfigurator = configure;
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Configure consumer settings</para>
    ///     <para xml:lang="zh">配置消费者设置</para>
    /// </summary>
    /// <param name="dispatchConcurrency">
    ///     <para xml:lang="en">Consumer dispatch concurrency</para>
    ///     <para xml:lang="zh">消费者调度并发数</para>
    /// </param>
    /// <param name="prefetchCount">
    ///     <para xml:lang="en">QoS prefetch count</para>
    ///     <para xml:lang="zh">QoS预取计数</para>
    /// </param>
    /// <param name="prefetchSize">
    ///     <para xml:lang="en">QoS prefetch size</para>
    ///     <para xml:lang="zh">QoS预取大小</para>
    /// </param>
    /// <param name="global">
    ///     <para xml:lang="en">Whether QoS is global</para>
    ///     <para xml:lang="zh">QoS是否全局</para>
    /// </param>
    /// <param name="consumerChannelLimit">
    ///     <para xml:lang="en">Maximum number of consumer channels, 0 means unlimited</para>
    ///     <para xml:lang="zh">消费者通道的最大数量,0表示不限制</para>
    /// </param>
    public RabbitBusBuilder WithConsumerSettings(ushort dispatchConcurrency = 10, ushort prefetchCount = 100, uint prefetchSize = 0, bool global = false, int consumerChannelLimit = 0)
    {
        Config.ConsumerDispatchConcurrency = dispatchConcurrency;
        Config.Qos.PrefetchCount = prefetchCount;
        Config.Qos.PrefetchSize = prefetchSize;
        Config.Qos.Global = global;
        if (consumerChannelLimit > 0)
        {
            Config.ConsumerChannelLimit = consumerChannelLimit;
        }
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Configure retry and resilience settings</para>
    ///     <para xml:lang="zh">配置重试和弹性设置</para>
    /// </summary>
    /// <param name="retryCount">
    ///     <para xml:lang="en">Number of retry attempts</para>
    ///     <para xml:lang="zh">重试次数</para>
    /// </param>
    /// <param name="retryIntervalSeconds">
    ///     <para xml:lang="en">The interval in seconds for the background service to check for messages to retry</para>
    ///     <para xml:lang="zh">后台服务检查要重试的消息的间隔时间（秒）</para>
    /// </param>
    /// <param name="publisherConfirms">
    ///     <para xml:lang="en">Enable publisher confirms</para>
    ///     <para xml:lang="zh">启用发布者确认</para>
    /// </param>
    /// <param name="maxOutstandingConfirms">
    ///     <para xml:lang="en">Maximum number of outstanding publisher confirms</para>
    ///     <para xml:lang="zh">最大未确认发布数量</para>
    /// </param>
    /// <param name="batchSize">
    ///     <para xml:lang="en">Batch size for batch publishing</para>
    ///     <para xml:lang="zh">批量发布大小</para>
    /// </param>
    /// <param name="confirmTimeoutMs">
    ///     <para xml:lang="en">Timeout for publisher confirms in milliseconds</para>
    ///     <para xml:lang="zh">发布确认超时时间（毫秒）</para>
    /// </param>
    public RabbitBusBuilder WithResilience(int retryCount = 5, int retryIntervalSeconds = 1, bool publisherConfirms = true, int maxOutstandingConfirms = 1000, int batchSize = 100, int confirmTimeoutMs = 30000)
    {
        Config.RetryCount = retryCount;
        Config.RetryIntervalSeconds = retryIntervalSeconds;
        Config.PublisherConfirms = publisherConfirms;
        Config.MaxOutstandingConfirms = maxOutstandingConfirms;
        Config.BatchSize = batchSize;
        Config.ConfirmTimeoutMs = confirmTimeoutMs;
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Configure handler concurrency settings</para>
    ///     <para xml:lang="zh">配置处理器并发设置</para>
    /// </summary>
    /// <param name="handlerMaxDegreeOfParallelism">
    ///     <para xml:lang="en">Maximum degree of parallelism for event handler execution</para>
    ///     <para xml:lang="zh">事件处理器执行的最大并行度</para>
    /// </param>
    public RabbitBusBuilder WithHandlerConcurrency(int handlerMaxDegreeOfParallelism = 4)
    {
        Config.HandlerMaxDegreeOfParallelism = handlerMaxDegreeOfParallelism;
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Configure application identification</para>
    ///     <para xml:lang="zh">配置应用程序标识</para>
    /// </summary>
    /// <param name="applicationName">
    ///     <para xml:lang="en">Application name</para>
    ///     <para xml:lang="zh">应用程序名称</para>
    /// </param>
    public RabbitBusBuilder WithApplication(string applicationName)
    {
        Config.ApplicationName = applicationName;
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Use custom serializer</para>
    ///     <para xml:lang="zh">使用自定义序列化器</para>
    /// </summary>
    /// <typeparam name="TSerializer">
    ///     <para xml:lang="en">Serializer type</para>
    ///     <para xml:lang="zh">序列化器类型</para>
    /// </typeparam>
    public RabbitBusBuilder WithSerializer<TSerializer>() where TSerializer : class, IBusSerializer, new()
    {
        Config.BusSerializer = new TSerializer();
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Use custom serializer instance</para>
    ///     <para xml:lang="zh">使用自定义序列化器实例</para>
    /// </summary>
    /// <param name="serializer">
    ///     <para xml:lang="en">Serializer instance</para>
    ///     <para xml:lang="zh">序列化器实例</para>
    /// </param>
    public RabbitBusBuilder WithSerializer(IBusSerializer serializer)
    {
        Config.BusSerializer = serializer;
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Configure exchange declaration settings</para>
    ///     <para xml:lang="zh">配置交换机声明设置</para>
    /// </summary>
    /// <param name="skipExchangeDeclare">
    ///     <para xml:lang="en">Whether to skip exchange declaration. When true, assumes exchanges already exist with correct types</para>
    ///     <para xml:lang="zh">是否跳过交换机声明。当为true时，假设交换机已存在且类型正确</para>
    /// </param>
    /// <param name="validateExchangesOnStartup">
    ///     <para xml:lang="en">Whether to validate exchange types on startup. When true, validates all configured exchanges exist with correct types</para>
    ///     <para xml:lang="zh">是否在启动时验证交换机类型。当为true时，验证所有配置的交换机是否存在且类型正确</para>
    /// </param>
    public RabbitBusBuilder WithExchangeSettings(bool skipExchangeDeclare = false, bool validateExchangesOnStartup = false)
    {
        Config.SkipExchangeDeclare = skipExchangeDeclare;
        Config.ValidateExchangesOnStartup = validateExchangesOnStartup;
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Configure retry queue sizing</para>
    ///     <para xml:lang="zh">配置重试队列容量</para>
    /// </summary>
    /// <param name="maxSize">
    ///     <para xml:lang="en">Fixed max size. If &gt; 0, overrides dynamic calculation</para>
    ///     <para xml:lang="zh">固定最大长度。若 &gt; 0 则覆盖动态计算</para>
    /// </param>
    /// <param name="memoryRatio">
    ///     <para xml:lang="en">Memory ratio for dynamic sizing (0-0.25). Ignored if null</para>
    ///     <para xml:lang="zh">按内存动态计算占比（0-0.25）。为 null 则不变</para>
    /// </param>
    /// <param name="avgEntryBytes">
    ///     <para xml:lang="en">Estimated average bytes per retry entry. Ignored if null</para>
    ///     <para xml:lang="zh">单条重试项估算字节。为 null 则不变</para>
    /// </param>
    public RabbitBusBuilder WithRetryQueueSizing(int? maxSize = null, double? memoryRatio = null, int? avgEntryBytes = null)
    {
        if (maxSize.HasValue)
        {
            Config.RetryQueueMaxSize = Math.Max(0, maxSize.Value);
        }
        if (memoryRatio.HasValue)
        {
            var ratio = memoryRatio.Value;
            if (double.IsNaN(ratio) || double.IsInfinity(ratio))
            {
                ratio = 0.02;
            }
            Config.RetryQueueMaxMemoryRatio = Math.Clamp(ratio, 0, 0.25);
        }
        if (avgEntryBytes.HasValue)
        {
            Config.RetryQueueAvgEntryBytes = Math.Max(256, avgEntryBytes.Value);
        }
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">
    ///     Enable delayed delivery. It is implemented with a binary delay ladder built from ordinary topic exchanges, queue level TTL
    ///     and dead-lettering, so it needs no broker plugin and works with quorum queues and clusters
    ///     </para>
    ///     <para xml:lang="zh">
    ///     启用延迟投递。实现基于由普通 topic 交换机、队列级 TTL 与死信转发构成的二进制延迟阶梯,
    ///     无需任何 broker 插件,且可用于仲裁队列与集群
    ///     </para>
    /// </summary>
    /// <param name="maxDelay">
    ///     <para xml:lang="en">
    ///     Maximum supported delay. It decides how many ladder levels are declared, so publishers and consumers sharing a ladder must
    ///     use the same value. Default (null) keeps all 28 levels, covering about 8.5 years
    ///     </para>
    ///     <para xml:lang="zh">
    ///     支持的最大延迟。它决定声明多少个阶梯档位,因此共用同一套阶梯的生产端与消费端必须使用相同的值。
    ///     默认(null)保留全部 28 个档位,可覆盖约 8.5 年
    ///     </para>
    /// </param>
    /// <param name="prefix">
    ///     <para xml:lang="en">Name prefix of the ladder topology. Default is "easilynet.v1.delay"</para>
    ///     <para xml:lang="zh">阶梯拓扑的名称前缀。默认是 "easilynet.v1.delay"</para>
    /// </param>
    /// <param name="addressMode">
    ///     <para xml:lang="en">How the destination of a delayed message is resolved</para>
    ///     <para xml:lang="zh">延迟消息投递目标的解析方式</para>
    /// </param>
    /// <param name="useQuorumQueues">
    ///     <para xml:lang="en">Declare the ladder queues as quorum queues. Set to false on single node brokers</para>
    ///     <para xml:lang="zh">阶梯队列是否声明为仲裁队列。单节点环境可设为 false</para>
    /// </param>
    /// <param name="autoDeclareTopology">
    ///     <para xml:lang="en">Declare the topology automatically on startup and after reconnects</para>
    ///     <para xml:lang="zh">是否在启动及重连后自动声明拓扑</para>
    /// </param>
    /// <param name="queueArguments">
    ///     <para xml:lang="en">Extra arguments merged into every ladder queue declaration</para>
    ///     <para xml:lang="zh">合并到每个阶梯队列声明中的额外参数</para>
    /// </param>
    public RabbitBusBuilder WithDelayedDelivery(TimeSpan? maxDelay = null, string? prefix = null, EDelayAddressMode addressMode = EDelayAddressMode.RoutingAware, bool useQuorumQueues = true, bool autoDeclareTopology = true, Dictionary<string, object?>? queueArguments = null) =>
        WithDelayedDelivery(delayed =>
        {
            if (maxDelay.HasValue)
            {
                delayed.LevelCount = DelayLadder.LevelCountFor(maxDelay.Value);
            }
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                delayed.Prefix = prefix;
            }
            delayed.AddressMode = addressMode;
            delayed.UseQuorumQueues = useQuorumQueues;
            delayed.AutoDeclareTopology = autoDeclareTopology;
            if (queueArguments is null)
            {
                return;
            }
            foreach (var (key, value) in queueArguments)
            {
                delayed.QueueArguments[key] = value;
            }
        });

    /// <summary>
    ///     <para xml:lang="en">Enable delayed delivery and configure it directly</para>
    ///     <para xml:lang="zh">启用延迟投递并直接配置其细节</para>
    /// </summary>
    /// <param name="configure">
    ///     <para xml:lang="en">Delayed delivery configuration action</para>
    ///     <para xml:lang="zh">延迟投递配置操作</para>
    /// </param>
    public RabbitBusBuilder WithDelayedDelivery(Action<DelayedDeliveryConfig> configure)
    {
        Config.DelayedDelivery.Enabled = true;
        configure.Invoke(Config.DelayedDelivery);
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Configure event with fluent API</para>
    ///     <para xml:lang="zh">使用流畅API配置事件</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    /// <param name="configure">
    ///     <para xml:lang="en">Event configuration action</para>
    ///     <para xml:lang="zh">事件配置操作</para>
    /// </param>
    public RabbitBusBuilder ConfigureEvent<TEvent>(Action<EventConfiguration> configure) where TEvent : IEvent
    {
        EventRegistry.Configure<TEvent>(configure);
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Configure event with exchange settings and return configurator for chaining</para>
    ///     <para xml:lang="zh">配置带有交换机设置的事件并返回配置器以进行链式调用</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    /// <param name="exchangeType">
    ///     <para xml:lang="en">Exchange type</para>
    ///     <para xml:lang="zh">交换机类型</para>
    /// </param>
    /// <param name="exchangeName">
    ///     <para xml:lang="en">Exchange name</para>
    ///     <para xml:lang="zh">交换机名称</para>
    /// </param>
    /// <param name="routingKey">
    ///     <para xml:lang="en">Routing key</para>
    ///     <para xml:lang="zh">路由键</para>
    /// </param>
    /// <param name="queueName">
    ///     <para xml:lang="en">Queue name</para>
    ///     <para xml:lang="zh">队列名称</para>
    /// </param>
    public EventConfigurator<TEvent> AddEvent<TEvent>(EModel exchangeType = EModel.None, string? exchangeName = null, string? routingKey = null, string? queueName = null) where TEvent : IEvent
    {
        EventRegistry.Configure<TEvent>(config =>
        {
            config.Exchange.Type = exchangeType;
            config.Exchange.Name = exchangeName ?? GetDefaultExchangeName(exchangeType);
            config.Exchange.RoutingKey = exchangeType switch
            {
                EModel.PublishSubscribe => string.Empty,
                EModel.Headers          => string.Empty,                     // Headers exchange ignores routing key
                EModel.None             => queueName ?? typeof(TEvent).Name, // For direct queue publishing, routing key should be queue name
                _                       => routingKey ?? typeof(TEvent).Name
            };
            config.Queue.Name = queueName ?? typeof(TEvent).Name;
            config.Enabled = true;
        });
        return new(this);
    }

    /// <summary>
    ///     <para xml:lang="en">Configure QoS for specific event</para>
    ///     <para xml:lang="zh">为特定事件配置QoS</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    /// <param name="prefetchCount">
    ///     <para xml:lang="en">Prefetch count</para>
    ///     <para xml:lang="zh">预取数量</para>
    /// </param>
    /// <param name="prefetchSize">
    ///     <para xml:lang="en">Prefetch size</para>
    ///     <para xml:lang="zh">预取大小</para>
    /// </param>
    /// <param name="global">
    ///     <para xml:lang="en">Whether QoS is global</para>
    ///     <para xml:lang="zh">QoS是否全局</para>
    /// </param>
    public RabbitBusBuilder WithEventQos<TEvent>(ushort prefetchCount = 1, uint prefetchSize = 0, bool global = false) where TEvent : IEvent
    {
        EventRegistry.Configure<TEvent>(config =>
        {
            config.Qos.PrefetchCount = prefetchCount;
            config.Qos.IsConfigured = true;
            config.Qos.PrefetchSize = prefetchSize;
            config.Qos.Global = global;
        });
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Add headers for specific event</para>
    ///     <para xml:lang="zh">为特定事件添加头部</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    /// <param name="headers">
    ///     <para xml:lang="en">Headers dictionary</para>
    ///     <para xml:lang="zh">头部字典</para>
    /// </param>
    public RabbitBusBuilder WithEventHeaders<TEvent>(Dictionary<string, object?> headers) where TEvent : IEvent
    {
        EventRegistry.Configure<TEvent>(config =>
        {
            foreach (var (key, value) in headers)
            {
                config.Headers[key] = value;
            }
        });
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Add exchange arguments for specific event</para>
    ///     <para xml:lang="zh">为特定事件添加交换机参数</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    /// <param name="arguments">
    ///     <para xml:lang="en">Exchange arguments</para>
    ///     <para xml:lang="zh">交换机参数</para>
    /// </param>
    public RabbitBusBuilder WithEventExchangeArgs<TEvent>(Dictionary<string, object?> arguments) where TEvent : IEvent
    {
        EventRegistry.Configure<TEvent>(config =>
        {
            foreach (var (key, value) in arguments)
            {
                config.Exchange.Arguments[key] = value;
            }
        });
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Add queue arguments for specific event</para>
    ///     <para xml:lang="zh">为特定事件添加队列参数</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    /// <param name="arguments">
    ///     <para xml:lang="en">Queue arguments</para>
    ///     <para xml:lang="zh">队列参数</para>
    /// </param>
    public RabbitBusBuilder WithEventQueueArgs<TEvent>(Dictionary<string, object?> arguments) where TEvent : IEvent
    {
        EventRegistry.Configure<TEvent>(config =>
        {
            foreach (var (key, value) in arguments)
            {
                config.Queue.Arguments[key] = value;
            }
        });
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Add binding arguments for specific event (used with Headers exchange for x-match and matching key-value pairs)</para>
    ///     <para xml:lang="zh">为特定事件添加绑定参数(用于Headers交换机的x-match及匹配键值对)</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    /// <param name="arguments">
    ///     <para xml:lang="en">Binding arguments dictionary (should include x-match and matching key-value pairs)</para>
    ///     <para xml:lang="zh">绑定参数字典(应包含x-match及匹配键值对)</para>
    /// </param>
    public RabbitBusBuilder WithBindingArguments<TEvent>(Dictionary<string, object?> arguments) where TEvent : IEvent
    {
        EventRegistry.Configure<TEvent>(config =>
        {
            foreach (var (key, value) in arguments)
            {
                config.Exchange.BindingArguments[key] = value;
            }
        });
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Configure handler thread count for specific event</para>
    ///     <para xml:lang="zh">为特定事件配置处理器线程数</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    /// <param name="threadCount">
    ///     <para xml:lang="en">Number of threads to use for processing handlers. 1 or less means single-threaded, greater than 1 means multi-threaded</para>
    ///     <para xml:lang="zh">用于处理处理器的线程数。1或小于1表示单线程，大于1表示多线程</para>
    /// </param>
    public RabbitBusBuilder WithEventHandlerThreadCount<TEvent>(int threadCount) where TEvent : IEvent
    {
        EventRegistry.Configure<TEvent>(config => config.HandlerThreadCount = threadCount);
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Ignore specific handler for an event</para>
    ///     <para xml:lang="zh">忽略特定事件的处理器</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    /// <typeparam name="THandler">
    ///     <para xml:lang="en">Handler type to ignore</para>
    ///     <para xml:lang="zh">要忽略的处理器类型</para>
    /// </typeparam>
    public RabbitBusBuilder IgnoreHandler<TEvent, THandler>() where TEvent : IEvent where THandler : IEventHandler<TEvent>
    {
        EventRegistry.Configure<TEvent>(config => config.IgnoredHandlers.Add(typeof(THandler)));
        return this;
    }

    /// <summary>
    ///     <para xml:lang="en">Build the configuration and registry</para>
    ///     <para xml:lang="zh">构建配置和注册器</para>
    /// </summary>
    public (RabbitConfig Config, EventConfigurationRegistry Registry) Build() => (Config, EventRegistry);

    private static string GetDefaultExchangeName(EModel exchangeType) =>
        exchangeType switch
        {
            EModel.PublishSubscribe => "amq.fanout",
            EModel.Routing          => "amq.direct",
            EModel.Topics           => "amq.topic",
            EModel.Headers          => "amq.headers",
            EModel.None             => "",
            _                       => throw new ArgumentOutOfRangeException(nameof(exchangeType), exchangeType, null)
        };

    /// <summary>
    ///     <para xml:lang="en">Generic event configurator for fluent API chaining</para>
    ///     <para xml:lang="zh">泛型事件配置器，用于流畅API链式调用</para>
    /// </summary>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">Event type</para>
    ///     <para xml:lang="zh">事件类型</para>
    /// </typeparam>
    public sealed class EventConfigurator<TEvent> where TEvent : IEvent
    {
        private readonly RabbitBusBuilder _builder;

        internal EventConfigurator(RabbitBusBuilder builder)
        {
            _builder = builder;
        }

        /// <summary>
        ///     <para xml:lang="en">Configure QoS for the event</para>
        ///     <para xml:lang="zh">为事件配置QoS</para>
        /// </summary>
        /// <param name="prefetchCount">
        ///     <para xml:lang="en">Prefetch count</para>
        ///     <para xml:lang="zh">预取数量</para>
        /// </param>
        /// <param name="prefetchSize">
        ///     <para xml:lang="en">Prefetch size</para>
        ///     <para xml:lang="zh">预取大小</para>
        /// </param>
        /// <param name="global">
        ///     <para xml:lang="en">Whether QoS is global</para>
        ///     <para xml:lang="zh">QoS是否全局</para>
        /// </param>
        public EventConfigurator<TEvent> WithEventQos(ushort prefetchCount = 1, uint prefetchSize = 0, bool global = false)
        {
            _builder.EventRegistry.Configure<TEvent>(config =>
            {
                config.Qos.PrefetchCount = prefetchCount;
                config.Qos.IsConfigured = true;
                config.Qos.PrefetchSize = prefetchSize;
                config.Qos.Global = global;
            });
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Add headers for the event</para>
        ///     <para xml:lang="zh">为事件添加头部</para>
        /// </summary>
        /// <param name="headers">
        ///     <para xml:lang="en">Headers dictionary</para>
        ///     <para xml:lang="zh">头部字典</para>
        /// </param>
        public EventConfigurator<TEvent> WithEventHeaders(Dictionary<string, object?> headers)
        {
            _builder.EventRegistry.Configure<TEvent>(config =>
            {
                foreach (var (key, value) in headers)
                {
                    config.Headers[key] = value;
                }
            });
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Add exchange arguments for the event</para>
        ///     <para xml:lang="zh">为事件添加交换机参数</para>
        /// </summary>
        /// <param name="arguments">
        ///     <para xml:lang="en">Exchange arguments</para>
        ///     <para xml:lang="zh">交换机参数</para>
        /// </param>
        public EventConfigurator<TEvent> WithEventExchangeArgs(Dictionary<string, object?> arguments)
        {
            _builder.EventRegistry.Configure<TEvent>(config =>
            {
                foreach (var (key, value) in arguments)
                {
                    config.Exchange.Arguments[key] = value;
                }
            });
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Add queue arguments for the event</para>
        ///     <para xml:lang="zh">为事件添加队列参数</para>
        /// </summary>
        /// <param name="arguments">
        ///     <para xml:lang="en">Queue arguments</para>
        ///     <para xml:lang="zh">队列参数</para>
        /// </param>
        public EventConfigurator<TEvent> WithEventQueueArgs(Dictionary<string, object?> arguments)
        {
            _builder.EventRegistry.Configure<TEvent>(config =>
            {
                foreach (var (key, value) in arguments)
                {
                    config.Queue.Arguments[key] = value;
                }
            });
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Add binding arguments for the event (used with Headers exchange for x-match and matching key-value pairs)</para>
        ///     <para xml:lang="zh">为事件添加绑定参数(用于Headers交换机的x-match及匹配键值对)</para>
        /// </summary>
        /// <param name="arguments">
        ///     <para xml:lang="en">Binding arguments dictionary (should include x-match and matching key-value pairs)</para>
        ///     <para xml:lang="zh">绑定参数字典(应包含x-match及匹配键值对)</para>
        /// </param>
        public EventConfigurator<TEvent> WithBindingArguments(Dictionary<string, object?> arguments)
        {
            _builder.EventRegistry.Configure<TEvent>(config =>
            {
                foreach (var (key, value) in arguments)
                {
                    config.Exchange.BindingArguments[key] = value;
                }
            });
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">
        ///     Override the delay address of this event. By default the address is derived from the exchange configuration so a delayed
        ///     publish reaches the same consumers as a normal one; an explicit address delivers straight into the configured queue and
        ///     must be identical on the publishing and the consuming side
        ///     </para>
        ///     <para xml:lang="zh">
        ///     覆盖此事件的延迟地址。默认地址由交换机配置推导,使延迟发布与普通发布抵达相同的消费者;
        ///     显式指定的地址会让消息直接投递到所配置的队列,且生产端与消费端必须完全一致
        ///     </para>
        /// </summary>
        /// <param name="address">
        ///     <para xml:lang="en">Delay address, must not contain spaces</para>
        ///     <para xml:lang="zh">延迟地址,不能包含空格</para>
        /// </param>
        public EventConfigurator<TEvent> WithDelayAddress(string address)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(address);
            _builder.EventRegistry.Configure<TEvent>(config => config.DelayAddress = address);
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Configure the event with custom settings</para>
        ///     <para xml:lang="zh">使用自定义设置配置事件</para>
        /// </summary>
        /// <param name="configure">
        ///     <para xml:lang="en">Event configuration action</para>
        ///     <para xml:lang="zh">事件配置操作</para>
        /// </param>
        public EventConfigurator<TEvent> ConfigureEvent(Action<EventConfiguration> configure)
        {
            _builder.EventRegistry.Configure<TEvent>(configure);
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Return to the main builder</para>
        ///     <para xml:lang="zh">返回主构建器</para>
        /// </summary>
        public RabbitBusBuilder And() => _builder;

        /// <summary>
        ///     <para xml:lang="en">Register a specific handler for the event</para>
        ///     <para xml:lang="zh">为事件注册特定处理器</para>
        /// </summary>
        /// <typeparam name="THandler">
        ///     <para xml:lang="en">Handler type</para>
        ///     <para xml:lang="zh">处理器类型</para>
        /// </typeparam>
        public EventConfigurator<TEvent> WithHandler<THandler>() where THandler : class, IEventHandler<TEvent> => WithHandler<THandler>(0);

        /// <summary>
        ///     <para xml:lang="en">Register a specific handler for the event with explicit execution order</para>
        ///     <para xml:lang="zh">为事件注册特定处理器并指定执行顺序</para>
        /// </summary>
        /// <typeparam name="THandler">
        ///     <para xml:lang="en">Handler type</para>
        ///     <para xml:lang="zh">处理器类型</para>
        /// </typeparam>
        /// <param name="order">
        ///     <para xml:lang="en">
        ///     Handler ordering key used in both sequential and concurrent modes.
        ///     When <c>SequentialHandlerExecution</c> is enabled, handlers with lower values are executed first.
        ///     When it is disabled (concurrent mode), handlers are still sorted by this value, which may affect
        ///     the order in which handler tasks are created, but it does not guarantee the order in which they complete.
        ///     </para>
        ///     <para xml:lang="zh">
        ///     处理器的排序键，在顺序模式和并发模式下都会参与排序。
        ///     当启用 <c>SequentialHandlerExecution</c>（顺序执行）时，数值越小的处理器越先执行。
        ///     当未启用（并发模式）时，处理器仍会按该值排序，从而影响任务创建/启动的先后顺序，
        ///     但并不保证处理完成的先后顺序。
        ///     </para>
        /// </param>
        // ReSharper disable once MemberCanBePrivate.Global
        public EventConfigurator<TEvent> WithHandler<THandler>(int order) where THandler : class, IEventHandler<TEvent>
        {
            _builder.EventRegistry.Configure<TEvent>(config =>
            {
                var handlerType = typeof(THandler);
                if (config.IgnoredHandlers.Contains(handlerType))
                {
                    return;
                }
                // Populate both lists for backward compatibility
                if (!config.Handlers.Contains(handlerType))
                {
                    config.Handlers.Add(handlerType);
                }
                if (config.OrderedHandlers.All(h => h.HandlerType != handlerType))
                {
                    config.OrderedHandlers.Add(new() { HandlerType = handlerType, Order = order });
                }
            });
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Register middleware for this event. Middleware wraps the entire handler execution chain</para>
        ///     <para xml:lang="zh">为此事件注册中间件。中间件包裹整个处理器执行链路</para>
        /// </summary>
        /// <typeparam name="TMiddleware">
        ///     <para xml:lang="en">Middleware type implementing IEventMiddleware&lt;TEvent&gt;</para>
        ///     <para xml:lang="zh">实现 IEventMiddleware&lt;TEvent&gt; 的中间件类型</para>
        /// </typeparam>
        public EventConfigurator<TEvent> WithMiddleware<TMiddleware>() where TMiddleware : class, IEventMiddleware<TEvent>
        {
            _builder.EventRegistry.Configure<TEvent>(config => config.MiddlewareType = typeof(TMiddleware));
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Register a fallback handler for this event, invoked when all handlers fail after retries</para>
        ///     <para xml:lang="zh">为此事件注册回退处理器，当所有处理器在重试后仍失败时调用</para>
        /// </summary>
        /// <typeparam name="TFallback">
        ///     <para xml:lang="en">Fallback handler type implementing IEventFallbackHandler&lt;TEvent&gt;</para>
        ///     <para xml:lang="zh">实现 IEventFallbackHandler&lt;TEvent&gt; 的回退处理器类型</para>
        /// </typeparam>
        public EventConfigurator<TEvent> WithFallbackHandler<TFallback>() where TFallback : class, IEventFallbackHandler<TEvent>
        {
            _builder.EventRegistry.Configure<TEvent>(config => config.FallbackHandlerType = typeof(TFallback));
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Configure a custom resilience pipeline for handler execution of this event</para>
        ///     <para xml:lang="zh">为此事件的处理器执行配置自定义弹性管道</para>
        /// </summary>
        /// <param name="configure">
        ///     <para xml:lang="en">Action to configure the resilience pipeline builder</para>
        ///     <para xml:lang="zh">配置弹性管道构建器的操作</para>
        /// </param>
        public EventConfigurator<TEvent> WithHandlerResilience(Action<ResiliencePipelineBuilder> configure)
        {
            _builder.EventRegistry.Configure<TEvent>(config => config.CustomHandlerResilience = configure);
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Configure handler thread count for the event, this will affect the number of channels, please configure it reasonably</para>
        ///     <para xml:lang="zh">为事件配置处理器线程数,该方法会影响通道数,请合理配置</para>
        /// </summary>
        /// <param name="threadCount">
        ///     <para xml:lang="en">Number of threads to use for processing handlers. 1 or less means single-threaded, greater than 1 means multi-threaded</para>
        ///     <para xml:lang="zh">用于处理处理器的线程数。1或小于1表示单线程，大于1表示多线程</para>
        /// </param>
        public EventConfigurator<TEvent> WithHandlerThreadCount(int threadCount = 1)
        {
            _builder.EventRegistry.Configure<TEvent>(config => config.HandlerThreadCount = threadCount);
            return this;
        }

        /// <summary>
        ///     <para xml:lang="en">Configure exchange settings for the event</para>
        ///     <para xml:lang="zh">为事件配置交换机设置</para>
        /// </summary>
        /// <param name="skipExchangeDeclare">
        ///     <para xml:lang="en">Whether to skip exchange declaration for this event</para>
        ///     <para xml:lang="zh">是否为此事件跳过交换机声明</para>
        /// </param>
        /// <param name="validateExchangeOnStartup">
        ///     <para xml:lang="en">Whether to validate exchange type on startup for this event</para>
        ///     <para xml:lang="zh">是否在启动时为此事件验证交换机类型</para>
        /// </param>
        public EventConfigurator<TEvent> WithExchangeSettings(bool skipExchangeDeclare = false, bool validateExchangeOnStartup = false)
        {
            _builder.EventRegistry.Configure<TEvent>(config =>
            {
                config.SkipExchangeDeclare = skipExchangeDeclare;
                config.ValidateExchangeOnStartup = validateExchangeOnStartup;
            });
            return this;
        }
    }
}