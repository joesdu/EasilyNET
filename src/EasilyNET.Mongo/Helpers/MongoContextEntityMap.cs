using System.Collections.Concurrent;
using System.Reflection;
using MongoDB.Driver;

namespace EasilyNET.Mongo.Helpers;

/// <summary>
/// 实体归属判断结果
/// </summary>
internal enum EntityOwnership
{
    /// <summary>
    /// 属于当前上下文
    /// </summary>
    Owned,

    /// <summary>
    /// 属于其它上下文
    /// </summary>
    OtherContext,

    /// <summary>
    /// 注册了多个上下文且无法确定归属
    /// </summary>
    Ambiguous
}

/// <summary>
/// 判断带有集合/索引特性的实体属于哪个 MongoContext,避免多上下文时同一定义被应用到每个数据库。
/// </summary>
internal static class MongoContextEntityMap
{
    private static readonly ConcurrentDictionary<Type, byte> RegisteredContexts = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> CollectionProperties = new();

    /// <summary>
    /// 由 AddMongoContext 调用,记录已注册的上下文类型
    /// </summary>
    internal static void Register(Type contextType) => RegisteredContexts.TryAdd(contextType, 0);

    /// <summary>
    /// 上下文类型上声明的所有 IMongoCollection&lt;T&gt; 属性(含非公共与继承的公共属性)
    /// </summary>
    internal static PropertyInfo[] GetCollectionProperties(Type contextType) =>
        CollectionProperties.GetOrAdd(contextType, static type =>
        [
            .. type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                   .Where(prop => prop.PropertyType.IsGenericType && prop.PropertyType.GetGenericTypeDefinition() == typeof(IMongoCollection<>))
        ]);

    private static bool Declares(Type contextType, Type entityType) => GetCollectionProperties(contextType).Any(p => p.PropertyType.GetGenericArguments()[0] == entityType);

    /// <summary>
    /// 判断实体是否属于 <paramref name="contextType" />。
    /// 优先级: 特性显式指定的上下文 &gt; 上下文上的 IMongoCollection 属性 &gt; 其它上下文的属性 &gt; 仅注册了一个上下文时归该上下文
    /// </summary>
    internal static EntityOwnership Resolve(Type entityType, Type? declaredContext, Type contextType)
    {
        if (declaredContext is not null)
        {
            return declaredContext.IsAssignableFrom(contextType) ? EntityOwnership.Owned : EntityOwnership.OtherContext;
        }
        if (Declares(contextType, entityType))
        {
            return EntityOwnership.Owned;
        }
        if (RegisteredContexts.Keys.Any(other => other != contextType && Declares(other, entityType)))
        {
            return EntityOwnership.OtherContext;
        }
        // 只有一个上下文时保持旧行为(扫描到的定义都归它),多个上下文时无法判断
        return RegisteredContexts.Keys.Count(other => other != contextType) == 0 ? EntityOwnership.Owned : EntityOwnership.Ambiguous;
    }
}
