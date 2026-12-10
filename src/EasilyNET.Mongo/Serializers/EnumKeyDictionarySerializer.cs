using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

namespace EasilyNET.Mongo.Serializers;

/// <summary>
///     <para xml:lang="en">Generic dictionary serializer for handling dictionaries with enum keys</para>
///     <para xml:lang="zh">通用的字典序列化器，用于处理使用枚举值作为键的字典类型数据</para>
///     <remarks>
///         <example>
///             <para xml:lang="en">Usage:</para>
///             <para xml:lang="zh">使用方法:</para>
///             <code>
/// <![CDATA[
/// BsonSerializer.RegisterGenericSerializerDefinition(typeof(Dictionary<,>), typeof(EnumKeyDictionarySerializer<,>));
/// ]]>
/// </code>
///         </example>
///     </remarks>
/// </summary>
/// <typeparam name="TKey">
///     <para xml:lang="en">Type of the dictionary key</para>
///     <para xml:lang="zh">字典键的类型</para>
/// </typeparam>
/// <typeparam name="TValue">
///     <para xml:lang="en">Type of the dictionary value</para>
///     <para xml:lang="zh">字典值的类型</para>
/// </typeparam>
public sealed class EnumKeyDictionarySerializer<TKey, TValue> : SerializerBase<Dictionary<TKey, TValue>> where TKey : struct, Enum
{
    /// <summary>
    ///     <para xml:lang="en">
    ///     Static cache mapping enum values to their string representations to avoid repeated <see cref="Enum.ToString()" /> calls
    ///     during serialization. This trades a small amount of memory per <typeparamref name="TKey" /> for faster lookups
    ///     and reduced allocations on hot paths.
    ///     </para>
    ///     <para xml:lang="zh">
    ///     按 <typeparamref name="TKey" /> 进行静态缓存的枚举到字符串映射，用于在序列化期间避免重复调用
    ///     <see cref="Enum.ToString()" />。这是一个典型的“以空间换时间”的优化：为每个枚举类型占用少量额外内存，
    ///     以换取更快的查找速度和更少的临时分配。
    ///     </para>
    /// </summary>
    private static readonly Dictionary<TKey, string> _enumToString = Enum.GetValues<TKey>().ToDictionary(k => k, k => k.ToString());

    /// <summary>
    ///     <para xml:lang="en">
    ///     Static cache mapping string representations back to enum values to avoid repeated calls during deserialization. This improves performance at the
    ///     cost of keeping a per-
    ///     <typeparamref name="TKey" />
    ///     lookup table in memory.
    ///     </para>
    ///     <para xml:lang="zh">
    ///     按 <typeparamref name="TKey" /> 进行静态缓存的字符串到枚举映射，用于在反序列化期间避免重复调用（及类似解析方法）。通过在内存中为每个枚举类型
    ///     保留一份查找表来提升性能，同样属于“用内存换速度”的优化。
    ///     </para>
    /// </summary>
    // Cache String to Enum mapping to avoid repeated Enum.TryParse calls.
    // Use a custom factory to safely handle potential duplicate string representations.
    private static readonly Dictionary<string, TKey> _stringToEnum = CreateStringToEnumMap();

    private readonly IBsonSerializer<TValue> _valueSerializer = BsonSerializer.LookupSerializer<TValue>();

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, Dictionary<TKey, TValue> value)
    {
        WriteEntries(context, value);
    }

    /// <summary>
    /// 直接枚举任意键值对序列写出文档,接口类型的字典无需先复制成 Dictionary;null 写为 BSON null
    /// </summary>
    internal void WriteEntries(BsonSerializationContext context, IEnumerable<KeyValuePair<TKey, TValue>>? value)
    {
        if (value is null)
        {
            // A null dictionary field must serialize to BSON null, not throw a NullReferenceException in the foreach.
            context.Writer.WriteNull();
            return;
        }
        context.Writer.WriteStartDocument();
        foreach (var kvp in value)
        {
            // Use cached string if available, otherwise fallback to ToString() (e.g. for flags or invalid values)
            if (!_enumToString.TryGetValue(kvp.Key, out var keyStr))
            {
                keyStr = kvp.Key.ToString();
            }
            context.Writer.WriteName(keyStr);
            _valueSerializer.Serialize(context, kvp.Value);
        }
        context.Writer.WriteEndDocument();
    }

    /// <inheritdoc />
    public override Dictionary<TKey, TValue> Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        if (context.Reader.CurrentBsonType == BsonType.Null)
        {
            // A BSON null (written by Serialize for a null field) deserializes to a non-null empty dictionary.
            // Returning a non-null collection avoids both the `!` null-suppression and NRE-prone null returns,
            // and matches the non-nullable return contract of the base serializer.
            context.Reader.ReadNull();
            return [];
        }
        var dictionary = new Dictionary<TKey, TValue>();
        context.Reader.ReadStartDocument();
        while (context.Reader.ReadBsonType() != BsonType.EndOfDocument)
        {
            var keyString = context.Reader.ReadName();
            // Use cached enum value if available
            if (_stringToEnum.TryGetValue(keyString, out var key))
            {
                var value = _valueSerializer.Deserialize(context);
                dictionary.Add(key, value);
            }
            else if (Enum.TryParse(keyString, out key))
            {
                var value = _valueSerializer.Deserialize(context);
                dictionary.Add(key, value);
            }
            else
            {
                throw new BsonSerializationException($"Cannot deserialize enum key '{keyString}' to {typeof(TKey)}.");
            }
        }
        context.Reader.ReadEndDocument();
        return dictionary;
    }

    /// <summary>
    ///     <para xml:lang="en">
    ///     Builds the string-to-enum map for <typeparamref name="TKey" /> in a safe way, avoiding
    ///     <see cref="ArgumentException" /> during type initialization when duplicate string
    ///     representations exist.
    ///     </para>
    ///     <para xml:lang="zh">
    ///     为 <typeparamref name="TKey" /> 构建字符串到枚举值的映射，并在存在重复字符串表示时
    ///     通过忽略后续重复项来避免在类型初始化期间抛出 <see cref="ArgumentException" />。
    ///     </para>
    /// </summary>
    /// <returns>
    ///     <para xml:lang="en">A dictionary mapping enum string representations to their values.</para>
    ///     <para xml:lang="zh">一个将枚举字符串表示映射到其对应值的字典。</para>
    /// </returns>
    private static Dictionary<string, TKey> CreateStringToEnumMap()
    {
        // Use Ordinal for deterministic, case-sensitive matching.
        var map = new Dictionary<string, TKey>(StringComparer.Ordinal);
        foreach (var value in Enum.GetValues<TKey>())
        {
            var key = value.ToString();
            // If multiple enum members share the same string representation,
            // keep the first occurrence and ignore subsequent ones to avoid
            // throwing during static initialization.
            map.TryAdd(key, value);
        }
        return map;
    }
}

/// <summary>
///     <para xml:lang="en">Serializer for <see cref="IDictionary{TKey,TValue}" /> with enum keys.</para>
///     <para xml:lang="zh">用于枚举键 <see cref="IDictionary{TKey,TValue}" /> 的序列化器。</para>
/// </summary>
public sealed class EnumKeyIDictionarySerializer<TKey, TValue> : SerializerBase<IDictionary<TKey, TValue>> where TKey : struct, Enum
{
    private readonly EnumKeyDictionarySerializer<TKey, TValue> _inner = new();

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, IDictionary<TKey, TValue> value)
    {
        _inner.WriteEntries(context, value);
    }

    /// <inheritdoc />
    public override IDictionary<TKey, TValue> Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) => _inner.Deserialize(context, args);
}

/// <summary>
///     <para xml:lang="en">Serializer for <see cref="IReadOnlyDictionary{TKey,TValue}" /> with enum keys.</para>
///     <para xml:lang="zh">用于枚举键 <see cref="IReadOnlyDictionary{TKey,TValue}" /> 的序列化器。</para>
/// </summary>
public sealed class EnumKeyReadOnlyDictionarySerializer<TKey, TValue> : SerializerBase<IReadOnlyDictionary<TKey, TValue>> where TKey : struct, Enum
{
    private readonly EnumKeyDictionarySerializer<TKey, TValue> _inner = new();

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, IReadOnlyDictionary<TKey, TValue> value)
    {
        _inner.WriteEntries(context, value);
    }

    /// <inheritdoc />
    public override IReadOnlyDictionary<TKey, TValue> Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) => _inner.Deserialize(context, args);
}
/// <summary>
///     <para xml:lang="en">
///     Serialization provider that supplies the enum-key dictionary serializers only for <c>Dictionary&lt;TEnum, TValue&gt;</c>,
///     <c>IDictionary&lt;TEnum, TValue&gt;</c> and <c>IReadOnlyDictionary&lt;TEnum, TValue&gt;</c> whose key is an enum. Every other dictionary type is left to
///     the driver.
///     </para>
///     <para xml:lang="zh">
///     仅为键类型是枚举的 <c>Dictionary&lt;TEnum, TValue&gt;</c>、<c>IDictionary&lt;TEnum, TValue&gt;</c>、<c>IReadOnlyDictionary&lt;TEnum, TValue&gt;</c>
///     提供枚举键字典序列化器的序列化提供程序,其它字典类型交给驱动默认处理。
///     </para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">
///     Registering the open generic definitions directly (<c>RegisterGenericSerializerDefinition</c>) would apply to every closed dictionary type, so after
///     the call any <c>Dictionary&lt;string, X&gt;</c> failed to (de)serialize because the serializer's <c>TKey : Enum</c> constraint was violated.
///     </para>
///     <para xml:lang="zh">
///     直接注册开放泛型定义(<c>RegisterGenericSerializerDefinition</c>)会作用于所有封闭的字典类型,注册后任何 <c>Dictionary&lt;string, X&gt;</c>
///     都会因违反序列化器的 <c>TKey : Enum</c> 约束而无法序列化/反序列化。
///     </para>
/// </remarks>
public sealed class EnumKeyDictionarySerializationProvider : IBsonSerializationProvider
{
    /// <inheritdoc />
    public IBsonSerializer? GetSerializer(Type type)
    {
        if (!type.IsGenericType || type.ContainsGenericParameters)
        {
            return null;
        }
        var arguments = type.GetGenericArguments();
        if (arguments.Length != 2 || !arguments[0].IsEnum)
        {
            return null;
        }
        var definition = type.GetGenericTypeDefinition();
        Type? serializerDefinition = null;
        if (definition == typeof(Dictionary<,>))
        {
            serializerDefinition = typeof(EnumKeyDictionarySerializer<,>);
        }
        else if (definition == typeof(IDictionary<,>))
        {
            serializerDefinition = typeof(EnumKeyIDictionarySerializer<,>);
        }
        else if (definition == typeof(IReadOnlyDictionary<,>))
        {
            serializerDefinition = typeof(EnumKeyReadOnlyDictionarySerializer<,>);
        }
        return serializerDefinition is null ? null : (IBsonSerializer?)Activator.CreateInstance(serializerDefinition.MakeGenericType(arguments));
    }
}
