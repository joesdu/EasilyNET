using EasilyNET.Mongo.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

// ReSharper disable UnusedType.Global
// ReSharper disable UnusedMember.Global

namespace EasilyNET.Mongo.ChangeStreams;

/// <summary>
///     <para xml:lang="en">
///     Abstract base class for consuming MongoDB Change Streams as a hosted background service.
///     Handles cursor lifecycle, resume token management, automatic reconnection with exponential backoff,
///     and graceful shutdown.
///     </para>
///     <para xml:lang="zh">
///     作为托管后台服务消费 MongoDB 变更流的抽象基类。
///     处理游标生命周期、恢复令牌管理、指数退避自动重连和优雅关闭。
///     </para>
///     <example>
///         <code>
///     public class OrderChangeHandler : MongoChangeStreamHandler&lt;Order&gt;
///     {
///         public OrderChangeHandler(MyDbContext db, ILogger&lt;OrderChangeHandler&gt; logger)
///             : base(db.Database, "orders", logger) { }
/// 
///         protected override Task HandleChangeAsync(ChangeStreamDocument&lt;Order&gt; change, CancellationToken ct)
///         {
///             // Process the change
///             return Task.CompletedTask;
///         }
///     }
///         </code>
///     </example>
/// </summary>
/// <typeparam name="TDocument">
///     <para xml:lang="en">The document type being watched</para>
///     <para xml:lang="zh">被监视的文档类型</para>
/// </typeparam>
public abstract class MongoChangeStreamHandler<TDocument>(
    IMongoDatabase database,
    string collectionName,
    ILogger logger,
    ChangeStreamHandlerOptions? options = null) : BackgroundService
{
    private readonly ChangeStreamHandlerOptions _options = options ?? new();
    private long _lastPersistTimestamp;
    private BsonDocument? _resumeToken;
    private BsonDocument? _unpersistedToken;

    /// <summary>
    ///     <para xml:lang="en">
    ///     Override to specify which operation types to watch.
    ///     Defaults to all operation types (no filter).
    ///     </para>
    ///     <para xml:lang="zh">
    ///     重写以指定要监视的操作类型。
    ///     默认为所有操作类型（无过滤）。
    ///     </para>
    /// </summary>
    protected virtual ChangeStreamOperationType[]? WatchOperations => null;

    /// <summary>
    ///     <para xml:lang="en">
    ///     Override to provide a custom pipeline filter for the change stream.
    ///     This is applied in addition to <see cref="WatchOperations" />.
    ///     </para>
    ///     <para xml:lang="zh">
    ///     重写以提供变更流的自定义管道过滤器。
    ///     此过滤器在 <see cref="WatchOperations" /> 之外额外应用。
    ///     </para>
    /// </summary>
    protected virtual PipelineDefinition<ChangeStreamDocument<TDocument>, ChangeStreamDocument<TDocument>>? Pipeline => null;

    /// <summary>
    ///     <para xml:lang="en">
    ///     Process a single change stream event. Implement this method to handle changes.
    ///     Delivery is <b>at-least-once</b>: the resume token only advances after this method completes successfully,
    ///     so after an error or reconnect the same event may be delivered again. Implementations should be idempotent.
    ///     </para>
    ///     <para xml:lang="zh">
    ///     处理单个变更流事件。实现此方法以处理变更。
    ///     投递语义为<b>至少一次</b>：恢复令牌仅在此方法成功完成后才会推进，
    ///     因此在出错或重连后同一事件可能被再次投递。实现应当保证幂等性。
    ///     </para>
    /// </summary>
    /// <param name="change">
    ///     <para xml:lang="en">The change stream document</para>
    ///     <para xml:lang="zh">变更流文档</para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">Cancellation token</para>
    ///     <para xml:lang="zh">取消令牌</para>
    /// </param>
    abstract protected Task HandleChangeAsync(ChangeStreamDocument<TDocument> change, CancellationToken cancellationToken);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.PersistResumeToken)
        {
            Interlocked.Exchange(ref _resumeToken, await LoadResumeTokenAsync(stoppingToken).ConfigureAwait(false));
        }
        var retryCount = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // 有实际进展(成功处理事件,或空批次表示连接正常)即重置重试计数。
                // 旧实现只在 WatchCollectionAsync 正常返回时重置,而它几乎从不返回,导致零星故障在进程生命周期内累积,
                // 第 MaxRetryAttempts+1 次故障(哪怕相隔数月)就会永久停止处理器
                await WatchCollectionAsync(stoppingToken, () => retryCount = 0).ConfigureAwait(false);
                retryCount = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Graceful shutdown
                break;
            }
            catch (Exception ex)
            {
                retryCount++;
                // If the saved resume token is no longer usable (oplog history lost / fatal change-stream error),
                // clear it so the next attempt restarts from the current position instead of retrying forever
                // against the same failing token.
                if (IsResumeTokenInvalid(ex))
                {
                    Interlocked.Exchange(ref _resumeToken, null);
                    if (_options.PersistResumeToken)
                    {
                        await DeleteResumeTokenAsync(stoppingToken).ConfigureAwait(false);
                    }
                    logger.LogWarning(ex, "Resume token for collection {CollectionName} is no longer valid; restarting the change stream from the current position.", collectionName);
                }
                if (_options.MaxRetryAttempts > 0 && retryCount > _options.MaxRetryAttempts)
                {
                    logger.LogError(ex, "Change stream for collection {CollectionName} exceeded max retry attempts ({MaxRetries}). Stopping.",
                        collectionName, _options.MaxRetryAttempts);
                    break;
                }
                var delay = CalculateRetryDelay(retryCount);
                logger.LogWarning(ex, "Change stream for collection {CollectionName} encountered an error. Retrying in {Delay}s (attempt {Attempt}/{MaxAttempts}).",
                    collectionName, delay.TotalSeconds, retryCount, _options.MaxRetryAttempts);
                try
                {
                    await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        logger.LogInformation("Change stream handler for collection {CollectionName} has stopped.", collectionName);
    }

    private async Task WatchCollectionAsync(CancellationToken stoppingToken, Action onProgress)
    {
        var collection = database.GetCollection<TDocument>(collectionName);
        var pipeline = BuildPipeline();
        var changeStreamOptions = new ChangeStreamOptions
        {
            FullDocument = _options.FullDocument
        };
        var resumeToken = Interlocked.CompareExchange(ref _resumeToken, null, null);
        if (resumeToken is not null)
        {
            // StartAfter behaves like ResumeAfter for regular tokens, but additionally allows
            // resuming past an invalidate event (e.g. collection drop/rename).
            changeStreamOptions.StartAfter = resumeToken;
            logger.LogInformation("Resuming change stream for collection {CollectionName} from saved token.", collectionName);
        }
        using var cursor = pipeline is not null
                               ? await collection.WatchAsync(pipeline, changeStreamOptions, stoppingToken).ConfigureAwait(false)
                               : await collection.WatchAsync(changeStreamOptions, stoppingToken).ConfigureAwait(false);
        logger.LogInformation("Change stream started for collection {CollectionName}.", collectionName);
        try
        {
            while (await cursor.MoveNextAsync(stoppingToken).ConfigureAwait(false))
            {
                var batchEmpty = true;
                foreach (var change in cursor.Current)
                {
                    batchEmpty = false;
                    try
                    {
                        await HandleChangeAsync(change, stoppingToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Error handling change event for collection {CollectionName}. OperationType={OperationType}",
                            collectionName, change.OperationType);
                        if (!_options.SkipFailedEvents)
                        {
                            // 不推进恢复令牌,交给外层循环从最后一个成功处理的事件处重新打开变更流,保证失败事件被重新投递(至少一次)。
                            // 旧实现只记录日志并继续,下一个成功事件会把令牌推进到失败事件之后,该事件永久丢失
                            throw new InvalidOperationException($"Change stream handler failed for collection '{collectionName}'; the event will be redelivered.", ex);
                        }
                    }
                    // Update resume token after successful processing (or after a deliberately skipped event)
                    Interlocked.Exchange(ref _resumeToken, change.ResumeToken);
                    if (_options.PersistResumeToken)
                    {
                        await PersistResumeTokenThrottledAsync(change.ResumeToken, stoppingToken).ConfigureAwait(false);
                    }
                    onProgress();
                }
                if (batchEmpty)
                {
                    // 空批次说明与服务端的连接正常
                    onProgress();
                }
            }
        }
        finally
        {
            // Flush any token withheld by throttling so an error/shutdown never loses more
            // progress than a single persist interval.
            await FlushPendingResumeTokenAsync().ConfigureAwait(false);
        }
    }

    private async Task PersistResumeTokenThrottledAsync(BsonDocument resumeToken, CancellationToken ct)
    {
        var interval = _options.ResumeTokenPersistInterval;
        if (interval <= TimeSpan.Zero)
        {
            await SaveResumeTokenAsync(resumeToken, ct).ConfigureAwait(false);
            return;
        }
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastPersistTimestamp) >= interval.TotalMilliseconds)
        {
            Interlocked.Exchange(ref _lastPersistTimestamp, now);
            Interlocked.Exchange(ref _unpersistedToken, null);
            await SaveResumeTokenAsync(resumeToken, ct).ConfigureAwait(false);
        }
        else
        {
            Interlocked.Exchange(ref _unpersistedToken, resumeToken);
        }
    }

    private async Task FlushPendingResumeTokenAsync()
    {
        var pending = Interlocked.Exchange(ref _unpersistedToken, null);
        if (pending is not null && _options.PersistResumeToken)
        {
            // CancellationToken.None: the flush must run even when shutdown has already cancelled stoppingToken.
            await SaveResumeTokenAsync(pending, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private PipelineDefinition<ChangeStreamDocument<TDocument>, ChangeStreamDocument<TDocument>>? BuildPipeline()
    {
        if (Pipeline is not null)
        {
            return Pipeline;
        }
        if (WatchOperations is not { Length: > 0 })
        {
            return null;
        }
        var operationTypes = WatchOperations.Select(op => op.ToString().ToLowerInvariant()).ToArray();
        var matchStage = new BsonDocument("$match", new BsonDocument("operationType", new BsonDocument("$in", new BsonArray(operationTypes))));
        return new EmptyPipelineDefinition<ChangeStreamDocument<TDocument>>().AppendStage<ChangeStreamDocument<TDocument>, ChangeStreamDocument<TDocument>, ChangeStreamDocument<TDocument>>(matchStage);
    }

    private TimeSpan CalculateRetryDelay(int retryCount)
    {
        // 以 double 计算并限制指数: 旧实现 Ticks * 2^(n-1) 在约第 40 次时溢出为负数,Task.Delay 抛异常导致宿主停止
        var factor = Math.Pow(2, Math.Clamp(retryCount - 1, 0, 30));
        var ms = Math.Min(_options.RetryDelay.TotalMilliseconds * factor, _options.MaxRetryDelay.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(Math.Max(ms, 0));
    }

    // MongoDB server error codes that mean the change-stream resume point is gone:
    // 286 = ChangeStreamHistoryLost, 280 = ChangeStreamFatalError.
    private static bool IsResumeTokenInvalid(Exception ex) => ex is MongoCommandException { Code: 286 or 280 };

    private async Task DeleteResumeTokenAsync(CancellationToken ct)
    {
        try
        {
            var tokenCollection = database.GetCollection<BsonDocument>(_options.ResumeTokenCollectionName);
            var handlerName = GetType().FullName ?? GetType().Name;
            await tokenCollection.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", handlerName), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to delete invalid resume token for change stream handler.");
        }
    }

    private async Task<BsonDocument?> LoadResumeTokenAsync(CancellationToken ct)
    {
        try
        {
            var tokenCollection = database.GetCollection<BsonDocument>(_options.ResumeTokenCollectionName);
            var handlerName = GetType().FullName ?? GetType().Name;
            var doc = await tokenCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", handlerName)).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (doc is not null && doc.Contains("resumeToken"))
            {
                logger.LogInformation("Loaded resume token for handler {HandlerName}.", handlerName);
                return doc["resumeToken"].AsBsonDocument;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load resume token for change stream handler. Starting from current position.");
        }
        return null;
    }

    private async Task SaveResumeTokenAsync(BsonDocument resumeToken, CancellationToken ct)
    {
        try
        {
            var tokenCollection = database.GetCollection<BsonDocument>(_options.ResumeTokenCollectionName);
            var handlerName = GetType().FullName ?? GetType().Name;
            var filter = Builders<BsonDocument>.Filter.Eq("_id", handlerName);
            var update = Builders<BsonDocument>.Update
                                               .Set("resumeToken", resumeToken)
                                               .Set("updatedAt", DateTime.UtcNow);
            await tokenCollection.UpdateOneAsync(filter, update, new() { IsUpsert = true }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to persist resume token for change stream handler.");
        }
    }
}