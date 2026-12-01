using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

// ReSharper disable UnusedMember.Global
// ReSharper disable UnusedType.Global

namespace EasilyNET.Core.Aggregator;

/// <summary>
///     <para xml:lang="en">A simple event aggregator used to decouple communication between multiple objects, similar to IMessenger in WPF.</para>
///     <para xml:lang="zh">简单的事件发布聚合器，用于解耦多个对象之间的通信，类似 WPF 中的 IMessenger。</para>
/// </summary>
public sealed class SimpleEventAggregator : IEventAggregator, IDisposable
{
    private readonly ConcurrentDictionary<Type, IMessageSubscriptions> _subscriptions = new();
    private bool _disposed;

    /// <summary>
    ///     <para xml:lang="en">Disposes the event aggregator and clears all registered recipients.</para>
    ///     <para xml:lang="zh">释放事件聚合器并清除所有注册的接收者。</para>
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _subscriptions.Clear();
        _disposed = true;
    }

    /// <inheritdoc />
    public void Register<TMessage>(object recipient, Action<TMessage> action) where TMessage : class
    {
        Register(recipient, action, false);
    }

    /// <inheritdoc />
    public void Unregister<TMessage>(object recipient) where TMessage : class
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ThrowIfDisposed();
        if (_subscriptions.TryGetValue(typeof(TMessage), out var wrapper))
        {
            wrapper.Unregister(recipient);
        }
    }

    /// <inheritdoc />
    public void Send<TMessage>(TMessage message) where TMessage : class
    {
        ArgumentNullException.ThrowIfNull(message);
        ThrowIfDisposed();
        if (_subscriptions.TryGetValue(typeof(TMessage), out var wrapper))
        {
            ((MessageSubscriptions<TMessage>)wrapper).Send(message);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Registers a recipient to receive messages of type <typeparamref name="TMessage" />.</para>
    ///     <para xml:lang="zh">注册一个接收者以接收类型为 <typeparamref name="TMessage" /> 的消息。</para>
    /// </summary>
    /// <typeparam name="TMessage">
    ///     <para xml:lang="en">The type of message to subscribe to.</para>
    ///     <para xml:lang="zh">要订阅的消息类型。</para>
    /// </typeparam>
    /// <param name="recipient">
    ///     <para xml:lang="en">The recipient object that will receive the messages.</para>
    ///     <para xml:lang="zh">将接收消息的接收者对象。</para>
    /// </param>
    /// <param name="action">
    ///     <para xml:lang="en">The action to be executed when a message of type <typeparamref name="TMessage" /> is sent.</para>
    ///     <para xml:lang="zh">当发送类型为 <typeparamref name="TMessage" /> 的消息时要执行的操作。</para>
    /// </param>
    /// <param name="keepSubscriberReferenceAlive">
    ///     <para xml:lang="en">
    ///     If <see langword="true" />, the <see cref="SimpleEventAggregator" /> will keep a strong reference to the subscriber,
    ///     otherwise it will keep a weak reference.
    ///     </para>
    ///     <para xml:lang="zh">如果为 <see langword="true" />，<see cref="SimpleEventAggregator" /> 将保留对订阅者的强引用，否则将保留弱引用。</para>
    /// </param>
    // ReSharper disable once MemberCanBePrivate.Global
    public void Register<TMessage>(object recipient, Action<TMessage> action, bool keepSubscriberReferenceAlive) where TMessage : class
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(action);
        ThrowIfDisposed();
        var subscriptions = (MessageSubscriptions<TMessage>)_subscriptions.GetOrAdd(typeof(TMessage), _ => new MessageSubscriptions<TMessage>());
        subscriptions.Add(recipient, action, keepSubscriberReferenceAlive);
    }

    /// <summary>
    ///     <para xml:lang="en">Unregisters a recipient from all messages.</para>
    ///     <para xml:lang="zh">取消注册接收者的所有消息。</para>
    /// </summary>
    /// <param name="recipient">
    ///     <para xml:lang="en">The recipient object to be unregistered.</para>
    ///     <para xml:lang="zh">要取消注册的接收者对象。</para>
    /// </param>
    public void Unregister(object recipient)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ThrowIfDisposed();
        foreach (var wrapper in _subscriptions.Values)
        {
            wrapper.Unregister(recipient);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, typeof(SimpleEventAggregator));
    }

    private interface IMessageSubscriptions
    {
        void Unregister(object recipient);
    }

    private sealed class MessageSubscriptions<TMessage> : IMessageSubscriptions where TMessage : class
    {
        private readonly Lock _lock = new();

        // 弱订阅的委托存放在以订阅者为键的 ConditionalWeakTable 中: 委托与订阅者同生命周期,
        // 即使委托(闭包)捕获了订阅者也不会使其无法回收,且可直接调用委托而无需反射
        private readonly ConditionalWeakTable<object, List<Action<TMessage>>> _weakHandlers = new();

        // 写时复制的订阅快照: Send 无需加锁、无需分配
        private Entry[] _entries = [];

        public void Unregister(object recipient)
        {
            lock (_lock)
            {
                _weakHandlers.Remove(recipient);
                _entries = Array.FindAll(_entries, e => !e.Matches(recipient));
            }
        }

        public void Add(object recipient, Action<TMessage> action, bool strong)
        {
            lock (_lock)
            {
                if (strong)
                {
                    _entries = [.. _entries, new(null, recipient, action)];
                    return;
                }
                if (_weakHandlers.TryGetValue(recipient, out var handlers))
                {
                    // 同一订阅者的多个处理器共用一个条目;替换为新列表,避免与正在遍历旧列表的 Send 冲突
                    _weakHandlers.AddOrUpdate(recipient, [.. handlers, action]);
                    return;
                }
                _weakHandlers.Add(recipient, [action]);
                _entries = [.. _entries, new(new(recipient), null, null)];
            }
        }

        /// <summary>
        /// 依次通知所有订阅者。单个订阅者抛出的异常不会中断对其余订阅者的投递,
        /// 全部执行完后统一抛出(一个异常时原样抛出,多个时包装为 <see cref="AggregateException" />)。
        /// </summary>
        public void Send(TMessage message)
        {
            var entries = Volatile.Read(ref _entries);
            List<Exception>? errors = null;
            var hasDead = false;
            foreach (var entry in entries)
            {
                try
                {
                    if (entry.StrongAction is { } strongAction)
                    {
                        strongAction(message);
                        continue;
                    }
                    if (entry.WeakRecipient is null || !entry.WeakRecipient.TryGetTarget(out var target) || !_weakHandlers.TryGetValue(target, out var handlers))
                    {
                        hasDead = true;
                        continue;
                    }
                    foreach (var handler in handlers)
                    {
                        try
                        {
                            handler(message);
                        }
                        catch (Exception ex)
                        {
                            (errors ??= []).Add(ex);
                        }
                    }
                }
                catch (Exception ex)
                {
                    (errors ??= []).Add(ex);
                }
            }
            if (hasDead)
            {
                lock (_lock)
                {
                    _entries = Array.FindAll(_entries, e => e.StrongAction is not null || (e.WeakRecipient is not null && e.WeakRecipient.TryGetTarget(out _)));
                }
            }
            switch (errors)
            {
                case null:
                    return;
                case [var single]:
                    ExceptionDispatchInfo.Capture(single).Throw();
                    break;
                default:
                    throw new AggregateException($"One or more recipients of {typeof(TMessage).Name} threw an exception.", errors);
            }
        }

        private sealed record Entry(WeakReference<object>? WeakRecipient, object? StrongRecipient, Action<TMessage>? StrongAction)
        {
            public bool Matches(object recipient) =>
                StrongRecipient is not null
                    ? ReferenceEquals(StrongRecipient, recipient)
                    : WeakRecipient is not null && WeakRecipient.TryGetTarget(out var target) && ReferenceEquals(target, recipient);
        }
    }
}
