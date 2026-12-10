// ReSharper disable ClassNeverInstantiated.Global

namespace EasilyNET.Mongo.Core.Attributes;

/// <summary>
///     <para xml:lang="en">Marks a class as a capped collection with specified size and document limits</para>
///     <para xml:lang="zh">标记一个类为固定大小集合，并指定大小和文档数量限制</para>
///     <see href="https://www.mongodb.com/docs/manual/core/capped-collections/" />
/// </summary>
/// <param name="collectionName">
///     <para xml:lang="en">The name of the capped collection to create</para>
///     <para xml:lang="zh">要创建的固定大小集合的名称</para>
/// </param>
/// <param name="maxSize">
///     <para xml:lang="en">The maximum size of the collection in bytes. Must be greater than 0.</para>
///     <para xml:lang="zh">集合的最大大小（字节）。必须大于 0。</para>
/// </param>
[AttributeUsage(AttributeTargets.Class)]
public sealed class CappedCollectionAttribute(string collectionName, long maxSize) : Attribute
{
    /// <summary>
    ///     <para xml:lang="en">The name of the capped collection</para>
    ///     <para xml:lang="zh">固定大小集合的名称</para>
    /// </summary>
    public string CollectionName { get; } = collectionName;

    /// <summary>
    ///     <para xml:lang="en">The maximum size of the collection in bytes</para>
    ///     <para xml:lang="zh">集合的最大大小（字节）</para>
    /// </summary>
    public long MaxSize { get; } = maxSize > 0 ? maxSize : throw new ArgumentOutOfRangeException(nameof(maxSize), "MaxSize must be greater than 0.");

    /// <summary>
    ///     <para xml:lang="en">
    ///     Optional. The maximum number of documents allowed in the capped collection.
    ///     If not set, MongoDB only enforces the size limit.
    ///     </para>
    ///     <para xml:lang="zh">
    ///     可选。固定大小集合中允许的最大文档数量。
    ///     如果未设置，MongoDB 仅强制执行大小限制。
    ///     </para>
    /// </summary>
    /// <remarks>小于等于 0 表示不限制文档数量(默认 0)。可空类型不能作为特性参数,旧的 <c>long?</c> 声明导致无法在特性中设置该值。</remarks>
    public long MaxDocuments { get; set; }

    /// <summary>
    ///     <para xml:lang="en">
    ///     Optional. The <c>MongoContext</c> type this definition belongs to; it is then applied only to that context's database.
    ///     When not set, the entity belongs to the context that declares an <c>IMongoCollection&lt;TEntity&gt;</c> property for it; if no context declares it
    ///     and exactly one context is registered, that context is used. With several contexts and no declaration, the definition is skipped with a warning.
    ///     </para>
    ///     <para xml:lang="zh">
    ///     可选。该定义所属的 <c>MongoContext</c> 类型,设置后只会应用到该上下文的数据库。
    ///     未设置时,归属于声明了 <c>IMongoCollection&lt;TEntity&gt;</c> 属性的上下文;若没有上下文声明且只注册了一个上下文,则归该上下文;
    ///     注册了多个上下文又无法确定归属时,跳过并记录警告。
    ///     </para>
    /// </summary>
    public Type? ContextType { get; set; }
}