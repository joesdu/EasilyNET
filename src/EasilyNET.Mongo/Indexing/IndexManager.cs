using EasilyNET.Mongo.Options;
using EasilyNET.Mongo.Core.Enums;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace EasilyNET.Mongo.Indexing;

/// <summary>
/// 索引生命周期管理器，负责索引的比对、创建、更新和删除
/// </summary>
internal static class IndexManager
{
    /// <summary>
    /// 获取集合中现有的所有索引
    /// </summary>
    internal static async Task<Dictionary<string, IndexDefinition>> GetExistingIndexesAsync(IMongoCollection<BsonDocument> collection, ILogger? logger, CancellationToken ct)
    {
        var existingIndexes = new Dictionary<string, IndexDefinition>();
        try
        {
            using var cursor = await collection.Indexes.ListAsync(cancellationToken: ct).ConfigureAwait(false);
            var indexDocs = await cursor.ToListAsync(ct).ConfigureAwait(false);
            if (logger is not null && logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug("Found {Count} existing indexes in collection {CollectionName}.", indexDocs.Count, collection.CollectionNamespace.CollectionName);
            }
            foreach (var indexDoc in indexDocs)
            {
                var indexName = indexDoc["name"].AsString;

                // 跳过默认的 _id 索引
                if (indexName == "_id_")
                {
                    continue;
                }
                var indexDef = new IndexDefinition
                {
                    Name = indexName,
                    // 规范化后再参与比较: 文本索引以 {_fts:"text",_ftsx:1} 返回,数值方向可能是 double/long
                    Keys = NormalizeKeys(indexDoc["key"].AsBsonDocument, indexDoc.GetValue("weights", BsonNull.Value) as BsonDocument),
                    Unique = indexDoc.Contains("unique") && indexDoc["unique"].AsBoolean,
                    Sparse = indexDoc.Contains("sparse") && indexDoc["sparse"].AsBoolean,
                    // expireAfterSeconds may be stored as Int32/Int64/Double; ToInt32() coerces, AsInt32 would throw.
                    ExpireAfterSeconds = indexDoc.Contains("expireAfterSeconds") ? indexDoc["expireAfterSeconds"].ToInt32() : null
                };

                // 解析排序规则
                if (indexDoc.Contains("collation"))
                {
                    var collationDoc = indexDoc["collation"].AsBsonDocument;
                    if (collationDoc.Contains("locale"))
                    {
                        indexDef.Collation = new(collationDoc["locale"].AsString);
                    }
                }

                // 解析文本索引权重
                if (indexDoc.Contains("weights"))
                {
                    indexDef.Weights = indexDoc["weights"].AsBsonDocument;
                }

                // 解析默认语言
                if (indexDoc.Contains("default_language"))
                {
                    indexDef.DefaultLanguage = indexDoc["default_language"].AsString;
                }
                existingIndexes[indexName] = indexDef;
            }
        }
        catch (Exception ex)
        {
            if (logger is not null && logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to retrieve existing indexes for collection {CollectionName}.", collection.CollectionNamespace.CollectionName);
            }
            throw;
        }
        return existingIndexes;
    }

    /// <summary>
    /// 管理索引：比对现有索引和需要的索引，执行增删改操作
    /// </summary>
    internal static async Task ManageIndexesAsync(IMongoCollection<BsonDocument> collection, Dictionary<string, IndexDefinition> existingIndexes, List<IndexDefinition> requiredIndexes, ILogger? logger, BasicClientOptions options, CancellationToken ct)
    {
        var collectionName = collection.CollectionNamespace.CollectionName;
        var processedExistingIndexes = new HashSet<string>();

        // 1. 检查需要创建或更新的索引
        foreach (var requiredIndex in requiredIndexes)
        {
            ct.ThrowIfCancellationRequested();
            // 首先检查是否有相同字段的索引（基于字段匹配，而不是名称匹配）
            var matchingIndex = FindMatchingIndex(existingIndexes.Values, requiredIndex);
            if (matchingIndex is not null)
            {
                processedExistingIndexes.Add(matchingIndex.Name);
                // 找到相同字段的索引，比较定义(不比较名称: 名称不同但键与选项一致的索引视为已满足,不删除重建)
                if (IsSatisfiedBy(matchingIndex, requiredIndex))
                {
                    if (matchingIndex.Name != requiredIndex.Name && logger is not null && logger.IsEnabled(LogLevel.Information))
                    {
                        logger.LogInformation("Index {RequiredName} is already satisfied by existing index {ExistingName} in collection {CollectionName} (same keys and options, different name); keeping the existing index.", requiredIndex.Name, matchingIndex.Name, collectionName);
                    }
                    else if (logger is not null && logger.IsEnabled(LogLevel.Debug))
                    {
                        // 定义相同，跳过
                        logger.LogDebug("Index with fields {Fields} already exists with matching definition (name: {IndexName}).", string.Join(", ", requiredIndex.Keys.Names), matchingIndex.Name);
                    }
                }
                else if (IsProtected(options, matchingIndex.Name))
                {
                    if (logger is not null && logger.IsEnabled(LogLevel.Warning))
                    {
                        logger.LogWarning("Index {IndexName} in collection {CollectionName} differs from the required definition but is protected by ProtectedIndexPrefixes; leaving it unchanged.", matchingIndex.Name, collectionName);
                    }
                }
                else
                {
                    if (logger is not null && logger.IsEnabled(LogLevel.Information))
                    {
                        // 定义不同，需要更新（删除后重建）
                        logger.LogInformation("Updating index {IndexName} in collection {CollectionName} (definition changed).", matchingIndex.Name, collectionName);
                    }
                    try
                    {
                        // 尝试先创建目标索引，以尽量降低“无索引窗口”。
                        // 若 MongoDB 报冲突（常见于同 key 但不同选项），再回退到 Drop + Create。
                        var createdFirst = await TryCreateIndexWithFallbackAsync(collection, requiredIndex, logger, ct).ConfigureAwait(false);
                        if (!createdFirst)
                        {
                            await DropIndexAsync(collection, matchingIndex.Name, logger, ct).ConfigureAwait(false);
                            await CreateIndexAsync(collection, requiredIndex, logger, ct).ConfigureAwait(false);
                        }
                        else
                        {
                            await DropIndexAsync(collection, matchingIndex.Name, logger, ct).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (logger is not null && logger.IsEnabled(LogLevel.Error))
                        {
                            logger.LogError(ex, "Failed to update index {IndexName} in collection {CollectionName}.", matchingIndex.Name, collectionName);
                        }
                        throw;
                    }
                }
            }
            else
            {
                // 检查是否存在同名但字段不同的索引（名称冲突）
                if (existingIndexes.ContainsKey(requiredIndex.Name))
                {
                    processedExistingIndexes.Add(requiredIndex.Name);
                    if (IsProtected(options, requiredIndex.Name))
                    {
                        if (logger is not null && logger.IsEnabled(LogLevel.Warning))
                        {
                            logger.LogWarning("Index name {IndexName} in collection {CollectionName} is used by a protected index with different keys; skipping creation.", requiredIndex.Name, collectionName);
                        }
                        continue;
                    }
                    if (logger is not null && logger.IsEnabled(LogLevel.Warning))
                    {
                        logger.LogWarning("Index name collision detected for {IndexName} in collection {CollectionName}. Dropping existing index with different keys.", requiredIndex.Name, collectionName);
                    }
                    try
                    {
                        await DropIndexAsync(collection, requiredIndex.Name, logger, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        if (logger is not null && logger.IsEnabled(LogLevel.Error))
                        {
                            logger.LogError(ex, "Failed to drop colliding index {IndexName} in collection {CollectionName}.", requiredIndex.Name, collectionName);
                        }
                        throw;
                    }
                }
                if (logger is not null && logger.IsEnabled(LogLevel.Information))
                {
                    // 索引不存在，需要创建
                    logger.LogInformation("Creating new index {IndexName} in collection {CollectionName}.", requiredIndex.Name, collectionName);
                }
                try
                {
                    await CreateIndexAsync(collection, requiredIndex, logger, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (logger is not null && logger.IsEnabled(LogLevel.Error))
                    {
                        logger.LogError(ex, "Failed to create index {IndexName} in collection {CollectionName}.", requiredIndex.Name, collectionName);
                    }
                    throw;
                }
            }
        }

        // 2. 检查需要删除的索引（存在于数据库但不在需要的索引中且未被处理过）
        foreach (var existingIndexName in existingIndexes.Keys.Where(existingIndexName => !processedExistingIndexes.Contains(existingIndexName)))
        {
            ct.ThrowIfCancellationRequested();
            if (!options.DropUnmanagedIndexes)
            {
                // 安全模式：仅记录未管理的索引，不删除
                if (logger is not null && logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation("Unmanaged index detected: {IndexName} in collection {CollectionName}. Set DropUnmanagedIndexes=true to remove.", existingIndexName, collectionName);
                }
                continue;
            }
            // 检查是否为受保护的索引前缀
            if (IsProtected(options, existingIndexName))
            {
                if (logger is not null && logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation("Skipping protected index {IndexName} in collection {CollectionName}.", existingIndexName, collectionName);
                }
                continue;
            }
            if (logger is not null && logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning("Dropping unmanaged index {IndexName} from collection {CollectionName}.", existingIndexName, collectionName);
            }
            await DropIndexAsync(collection, existingIndexName, logger, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 创建索引
    /// </summary>
    private static async Task CreateIndexAsync(IMongoCollection<BsonDocument> collection, IndexDefinition indexDef, ILogger? logger, CancellationToken ct)
    {
        var builder = Builders<BsonDocument>.IndexKeys;
        IndexKeysDefinition<BsonDocument> keysDef;

        // 根据索引类型创建不同的索引定义
        // ReSharper disable once ConvertIfStatementToSwitchStatement
        if (indexDef.IndexType == EIndexType.Wildcard)
        {
            // driver 的 Wildcard() 会自动追加 ".$**"，需要先去掉已有的后缀避免重复
            var wildcardField = indexDef.Keys.Names.First();
            var baseField = wildcardField.EndsWith(".$**") ? wildcardField[..^4] : wildcardField;
            keysDef = baseField.Length == 0 ? builder.Wildcard() : builder.Wildcard(baseField);
        }
        else if (indexDef.IndexType == EIndexType.Text)
        {
            var textFields = indexDef.Keys.Names.Where(name => indexDef.Keys[name].AsString == "text");
            keysDef = builder.Combine(textFields.Select(f => builder.Text(f)));
        }
        else if (indexDef.Keys.ElementCount > 1)
        {
            // 复合索引
            var keyDefinitions = (from element in indexDef.Keys
                                  let fieldName = element.Name
                                  let fieldValue = element.Value
                                  select fieldValue switch
                                  {
                                      BsonInt32 { Value: 1 }           => builder.Ascending(fieldName),
                                      BsonInt32 { Value: -1 }          => builder.Descending(fieldName),
                                      BsonString { Value: "2d" }       => builder.Geo2D(fieldName),
                                      BsonString { Value: "2dsphere" } => builder.Geo2DSphere(fieldName),
                                      BsonString { Value: "hashed" }   => builder.Hashed(fieldName),
                                      BsonString { Value: "text" }     => builder.Text(fieldName),
                                      _                                => throw new NotSupportedException($"不支持的索引字段类型: {fieldValue}")
                                  }).ToList();
            keysDef = builder.Combine(keyDefinitions);
        }
        else
        {
            // 单字段索引
            var fieldName = indexDef.Keys.Names.First();
            var fieldValue = indexDef.Keys[fieldName];
            keysDef = fieldValue switch
            {
                BsonInt32 { Value: 1 }           => builder.Ascending(fieldName),
                BsonInt32 { Value: -1 }          => builder.Descending(fieldName),
                BsonString { Value: "2d" }       => builder.Geo2D(fieldName),
                BsonString { Value: "2dsphere" } => builder.Geo2DSphere(fieldName),
                BsonString { Value: "hashed" }   => builder.Hashed(fieldName),
                _                                => throw new NotSupportedException($"不支持的索引类型: {fieldValue}")
            };
        }
        var options = new CreateIndexOptions
        {
            Name = indexDef.Name,
            Unique = indexDef.Unique
            // Note: CreateIndexOptions.Background is a no-op since MongoDB 4.2 (index builds use an optimized
            // build process that no longer blocks); intentionally omitted to avoid implying non-blocking behavior.
        };
        // 只在非时序集合时设置 Sparse
        if (indexDef.Sparse)
        {
            options.Sparse = true;
        }
        if (indexDef.ExpireAfterSeconds.HasValue)
        {
            options.ExpireAfter = TimeSpan.FromSeconds(indexDef.ExpireAfterSeconds.Value);
        }
        if (indexDef.Collation != null)
        {
            options.Collation = indexDef.Collation;
        }
        if (indexDef.Weights != null)
        {
            options.Weights = indexDef.Weights;
        }
        if (!string.IsNullOrEmpty(indexDef.DefaultLanguage))
        {
            options.DefaultLanguage = indexDef.DefaultLanguage;
        }
        try
        {
            await collection.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(keysDef, options), cancellationToken: ct).ConfigureAwait(false);
            if (logger is not null && logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Successfully created index {IndexName} on collection {CollectionName}.", indexDef.Name, collection.CollectionNamespace.CollectionName);
            }
        }
        catch (Exception ex)
        {
            if (logger is not null && logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to create index {IndexName} on collection {CollectionName}.", indexDef.Name, collection.CollectionNamespace.CollectionName);
            }
            throw;
        }
    }

    private static async Task DropIndexAsync(IMongoCollection<BsonDocument> collection, string indexName, ILogger? logger, CancellationToken ct)
    {
        try
        {
            await collection.Indexes.DropOneAsync(indexName, ct).ConfigureAwait(false);
        }
        catch (MongoCommandException ex) when (ex.CodeName == "IndexNotFound" || ex.Message.Contains("index not found", StringComparison.OrdinalIgnoreCase))
        {
            // Ignore
        }
        catch (Exception ex)
        {
            if (logger is not null && logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to drop index {IndexName} from collection {CollectionName}.", indexName, collection.CollectionNamespace.CollectionName);
            }
            throw;
        }
    }

    private static async Task<bool> TryCreateIndexWithFallbackAsync(IMongoCollection<BsonDocument> collection, IndexDefinition requiredIndex, ILogger? logger, CancellationToken ct)
    {
        try
        {
            await CreateIndexAsync(collection, requiredIndex, logger, ct).ConfigureAwait(false);
            return true;
        }
        catch (MongoCommandException ex) when (ex.CodeName is "IndexOptionsConflict" or "IndexKeySpecsConflict" ||
                                               ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase) ||
                                               ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase))
        {
            if (logger is not null && logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning(ex,
                    "Cannot create replacement index {IndexName} before drop on collection {CollectionName}. Falling back to Drop+Create, which introduces a short no-index window.",
                    requiredIndex.Name, collection.CollectionNamespace.CollectionName);
            }
            return false;
        }
    }

    /// <summary>
    /// 基于字段匹配找到相同的索引（而不是基于名称匹配）
    /// </summary>
    private static IndexDefinition? FindMatchingIndex(IEnumerable<IndexDefinition> existingIndexes, IndexDefinition requiredIndex)
    {
        return existingIndexes.FirstOrDefault(existingIndex => IndexKeysEqual(existingIndex.Keys, requiredIndex.Keys));
    }

    /// <summary>
    /// 比较两个索引键是否相等
    /// </summary>
    private static bool IndexKeysEqual(BsonDocument keys1, BsonDocument keys2)
    {
        if (keys1.ElementCount != keys2.ElementCount)
        {
            return false;
        }
        // 普通字段的顺序有意义(复合索引),按位置比较;
        // 文本字段的顺序由服务端 weights 决定、不一定与属性声明顺序一致,按集合比较
        var plain1 = keys1.Where(e => !IsTextKey(e)).ToList();
        var plain2 = keys2.Where(e => !IsTextKey(e)).ToList();
        if (plain1.Count != plain2.Count)
        {
            return false;
        }
        for (var i = 0; i < plain1.Count; i++)
        {
            if (plain1[i].Name != plain2[i].Name || !KeyValueEquals(plain1[i].Value, plain2[i].Value))
            {
                return false;
            }
        }
        var text1 = keys1.Where(IsTextKey).Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        return text1.SetEquals(keys2.Where(IsTextKey).Select(e => e.Name));

        static bool IsTextKey(BsonElement e) => e.Value is BsonString { Value: "text" };
    }

    // 数值方向按数值比较: 部分工具(旧版 shell、GUI)以 double 发送 1/-1,BsonInt32(1).Equals(BsonDouble(1.0)) 为 false
    private static bool KeyValueEquals(BsonValue v1, BsonValue v2) => v1.IsNumeric && v2.IsNumeric ? v1.ToDouble().Equals(v2.ToDouble()) : v1.Equals(v2);

    private static bool IsProtected(BasicClientOptions options, string indexName) =>
        options.ProtectedIndexPrefixes.Count > 0 && options.ProtectedIndexPrefixes.Any(prefix => indexName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 把 listIndexes 返回的键规范化为与本库生成的定义相同的形式:
    /// 文本索引的 {_fts:"text", _ftsx:1} 按 weights 中的字段还原为 {field:"text", ...}(保留前后的普通字段);整数值的数值方向统一为 Int32
    /// </summary>
    internal static BsonDocument NormalizeKeys(BsonDocument keys, BsonDocument? weights)
    {
        var normalized = new BsonDocument();
        foreach (var element in keys)
        {
            switch (element.Name)
            {
                case "_fts":
                    if (weights is not null)
                    {
                        foreach (var weight in weights)
                        {
                            normalized[weight.Name] = "text";
                        }
                    }
                    break;
                case "_ftsx":
                    break;
                default:
                    var value = element.Value;
                    normalized[element.Name] = value.IsNumeric && value.ToDouble() is var d && d == Math.Truncate(d) && d is >= int.MinValue and <= int.MaxValue
                                                   ? new BsonInt32((int)d)
                                                   : value;
                    break;
            }
        }
        return normalized;
    }

    /// <summary>
    /// 判断现有索引是否满足所需定义(不比较名称)。
    /// 服务端总会为文本索引返回 weights(默认各字段为 1)与 default_language(默认 english),
    /// 因此只有在所需定义显式指定了这些选项时才比较
    /// </summary>
    internal static bool IsSatisfiedBy(IndexDefinition existing, IndexDefinition required)
    {
        if (!IndexKeysEqual(existing.Keys, required.Keys) ||
            existing.Unique != required.Unique ||
            existing.Sparse != required.Sparse ||
            existing.ExpireAfterSeconds != required.ExpireAfterSeconds ||
            existing.Collation?.Locale != required.Collation?.Locale)
        {
            return false;
        }
        if (required.Weights is not null)
        {
            if (existing.Weights is null || !WeightsEqual(existing.Weights, required.Weights))
            {
                return false;
            }
        }
        else if (existing.Weights is not null && existing.Weights.Any(w => !w.Value.IsNumeric || w.Value.ToDouble() != 1d))
        {
            return false;
        }
        return required.DefaultLanguage is null || string.Equals(existing.DefaultLanguage, required.DefaultLanguage, StringComparison.OrdinalIgnoreCase);
    }

    private static bool WeightsEqual(BsonDocument existing, BsonDocument required) =>
        existing.ElementCount == required.ElementCount &&
        required.All(r => existing.TryGetValue(r.Name, out var e) && KeyValueEquals(e, r.Value));
}
