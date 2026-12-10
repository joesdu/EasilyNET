using System.Collections.Concurrent;
using System.Reflection;
using EasilyNET.Core.Misc;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace EasilyNET.Mongo.Helpers;

/// <summary>
/// 通过驱动的 <see cref="BsonClassMap" /> 获取属性实际存储的 BSON 字段名。
/// </summary>
/// <remarks>
/// 与驱动序列化时使用的名称完全一致: 遵循 <c>[BsonElement]</c>、Id 成员映射为 <c>_id</c>,以及已注册的命名约定。
/// 旧实现只做"属性名 + 可选驼峰"的推测,遇到 <c>[BsonElement("x")]</c> 或 Id 属性时生成的索引落在不存在的字段上。
/// 无法从类映射得到名称时(类型无法映射或该成员未被映射),回退到旧的推测规则。
/// </remarks>
internal static class BsonElementNameResolver
{
    private static readonly ConcurrentDictionary<(Type Type, string Member), string?> Cache = new();

    internal static string GetElementName(Type declaringType, PropertyInfo prop, bool useCamelCase) =>
        Cache.GetOrAdd((declaringType, prop.Name), static key => LookupElementName(key.Type, key.Member)) ?? Fallback(prop.Name, useCamelCase);

    /// <summary>
    /// 把以属性名表示的路径(如 "Address.City")解析为 BSON 字段路径;某一段无法按属性解析时原样保留(允许直接写 BSON 字段名)
    /// </summary>
    internal static string ResolvePath(Type rootType, string path, bool useCamelCase)
    {
        var segments = path.Split('.');
        var currentType = (Type?)rootType;
        for (var i = 0; i < segments.Length; i++)
        {
            var prop = currentType?.GetProperty(segments[i], BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop is null || currentType is null)
            {
                // 无法按属性解析的段及其后续段保持原样(可能本来就是 BSON 字段名)
                break;
            }
            segments[i] = GetElementName(currentType, prop, useCamelCase);
            currentType = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
        }
        return string.Join('.', segments);
    }

    private static string Fallback(string name, bool useCamelCase) => useCamelCase ? name.ToLowerCamelCase() : name;

    private static string? LookupElementName(Type declaringType, string memberName)
    {
        if (!declaringType.IsClass || declaringType == typeof(string) || declaringType.IsAbstract && declaringType.IsSealed)
        {
            return null;
        }
        try
        {
            var classMap = BsonClassMap.LookupClassMap(declaringType);
            // AllMemberMaps 包含基类映射的成员;Id 成员的 ElementName 为 "_id"
            return classMap.AllMemberMaps.FirstOrDefault(m => m.MemberName == memberName)?.ElementName;
        }
        catch (Exception ex) when (ex is BsonSerializationException or ArgumentException or InvalidOperationException)
        {
            // 该类型无法建立类映射(例如没有可用的构造方式),回退到推测规则
            return null;
        }
    }
}
