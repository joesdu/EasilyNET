using EasilyNET.Mongo.Serializers;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

// ReSharper disable CheckNamespace
// ReSharper disable UnusedMethodReturnValue.Global
// ReSharper disable MemberCanBePrivate.Global
// ReSharper disable UnusedMember.Global
// ReSharper disable UnusedType.Global

#pragma warning disable IDE0130 // 命名空间与文件夹结构不匹配
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
///     <para xml:lang="en">Service registration extension class</para>
///     <para xml:lang="zh">服务注册扩展类</para>
/// </summary>
public static class SerializersCollectionExtensions
{
    private static int _enumDictionarySerializerRegistered;

    /// <param name="services">
    ///     <see cref="IServiceCollection" />
    /// </param>
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     <para xml:lang="en">Add custom serialization rules</para>
        ///     <para xml:lang="zh">添加自定义序列化规则</para>
        ///     <remarks>
        ///         <para xml:lang="en">
        ///         Add custom serializers for MongoDB, such as types not supported by MongoDB.
        ///         </para>
        ///         <para xml:lang="zh">
        ///         为MongoDB添加自定义序列化器,比如MongoDB不支持的类型。
        ///         </para>
        ///         <example>
        ///             <para>Usage:</para>
        ///             <code>
        /// <![CDATA[
        /// builder.Services.RegisterSerializer(new TimeOnlySerializerAsString());
        /// ]]>
        /// </code>
        ///         </example>
        ///     </remarks>
        /// </summary>
        /// <typeparam name="T">
        ///     <para xml:lang="en">Data type</para>
        ///     <para xml:lang="zh">数据类型</para>
        /// </typeparam>
        /// <param name="serializer">
        ///     <para xml:lang="en">Custom serializer class</para>
        ///     <para xml:lang="zh">自定义序列化类</para>
        /// </param>
        public IServiceCollection RegisterSerializer<T>(IBsonSerializer<T> serializer)
        {
            BsonSerializer.RegisterSerializer(serializer);
            return services;
        }

        /// <summary>
        ///     <para xml:lang="en">
        ///     Opt in to the legacy string format for <see cref="TimeOnly" /> (compatibility with data written by earlier versions of this library).
        ///     Without this call the MongoDB driver's official <c>TimeOnlySerializer</c> (Int64 ticks) is used.
        ///     </para>
        ///     <para xml:lang="zh">
        ///     显式启用 <see cref="TimeOnly" /> 的旧字符串格式(兼容本库早期版本写入的数据)。不调用时使用 MongoDB 驱动官方的 <c>TimeOnlySerializer</c>(Int64 Ticks)。
        ///     </para>
        /// </summary>
        /// <param name="format">
        ///     <para xml:lang="en">Legacy string format, default <c>HH:mm:ss.ffffff</c></para>
        ///     <para xml:lang="zh">旧字符串格式,默认 <c>HH:mm:ss.ffffff</c></para>
        /// </param>
        /// <param name="writeOfficialFormat">
        ///     <para xml:lang="en">Migration mode: read both formats but write the official Int64 ticks</para>
        ///     <para xml:lang="zh">迁移模式: 两种格式都能读取,但写入官方 Int64 Ticks</para>
        /// </param>
        /// <remarks>
        ///     <para xml:lang="en">Must be called before any MongoDB usage; a serializer can only be registered once per type.</para>
        ///     <para xml:lang="zh">必须在使用 MongoDB 之前调用;同一类型只能注册一次序列化器。</para>
        /// </remarks>
        public IServiceCollection RegisterLegacyTimeOnlySerializer(string format = TimeOnlySerializerAsString.DefaultFormat, bool writeOfficialFormat = false)
        {
            BsonSerializer.RegisterSerializer(new TimeOnlySerializerAsString(format, writeOfficialFormat));
            return services;
        }

        /// <summary>
        ///     <para xml:lang="en">
        ///     Opt in to the legacy string format for <see cref="DateOnly" /> (compatibility with data written by earlier versions of this library).
        ///     Without this call the MongoDB driver's official <c>DateOnlySerializer</c> (BSON date, UTC midnight) is used.
        ///     </para>
        ///     <para xml:lang="zh">
        ///     显式启用 <see cref="DateOnly" /> 的旧字符串格式(兼容本库早期版本写入的数据)。不调用时使用 MongoDB 驱动官方的 <c>DateOnlySerializer</c>(BSON 日期,UTC 零点)。
        ///     </para>
        /// </summary>
        /// <param name="format">
        ///     <para xml:lang="en">Legacy string format, default <c>yyyy-MM-dd</c></para>
        ///     <para xml:lang="zh">旧字符串格式,默认 <c>yyyy-MM-dd</c></para>
        /// </param>
        /// <param name="writeOfficialFormat">
        ///     <para xml:lang="en">Migration mode: read both formats but write the official BSON date</para>
        ///     <para xml:lang="zh">迁移模式: 两种格式都能读取,但写入官方 BSON 日期</para>
        /// </param>
        /// <remarks>
        ///     <para xml:lang="en">Must be called before any MongoDB usage; a serializer can only be registered once per type.</para>
        ///     <para xml:lang="zh">必须在使用 MongoDB 之前调用;同一类型只能注册一次序列化器。</para>
        /// </remarks>
        public IServiceCollection RegisterLegacyDateOnlySerializer(string format = DateOnlySerializerAsString.DefaultFormat, bool writeOfficialFormat = false)
        {
            BsonSerializer.RegisterSerializer(new DateOnlySerializerAsString(format, writeOfficialFormat));
            return services;
        }

        /// <summary>
        ///     <para xml:lang="en">Register dynamic type [<see langword="dynamic" /> | <see langword="object" />] serialization support</para>
        ///     <para xml:lang="zh">注册动态类型 [<see langword="dynamic" /> | <see langword="object" />] 序列化支持</para>
        ///     <remarks>
        ///         <para xml:lang="en">
        ///         Add dynamic type support for MongoDB, supporting anonymous types, making it convenient to quickly verify some functions without declaring
        ///         entity objects.
        ///         </para>
        ///         <para xml:lang="zh">
        ///         为MongoDB添加动态类型支持,支持匿名类型,方便某些时候进行快速验证一些功能使用,不用声明实体对象。
        ///         </para>
        ///         <example>
        ///             <para>Usage:</para>
        ///             <code>
        /// <![CDATA[
        /// builder.Services.RegisterDynamicSerializer();
        /// ]]>
        /// </code>
        ///         </example>
        ///     </remarks>
        /// </summary>
        public IServiceCollection RegisterDynamicSerializer()
        {
            var objectSerializer = new ObjectSerializer(type => ObjectSerializer.DefaultAllowedTypes(type) || (type.FullName is not null && type.FullName.StartsWith("<>f__AnonymousType")));
            BsonSerializer.RegisterSerializer(objectSerializer);
            return services;
        }

        /// <summary>
        ///     <para xml:lang="en">Register global dictionary serializer for handling dictionaries with enum keys</para>
        ///     <para xml:lang="zh">注册全局字典序列化器，用于处理使用枚举值作为键的字典类型数据</para>
        ///     <remarks>
        ///         <para xml:lang="en">
        ///         Add a global dictionary serializer for MongoDB to handle dictionaries with enum keys.
        ///         </para>
        ///         <para xml:lang="zh">
        ///         为MongoDB添加全局字典序列化器，以处理使用枚举值作为键的字典类型数据。
        ///         </para>
        ///         <example>
        ///             <para>Usage:</para>
        ///             <code>
        /// <![CDATA[
        /// builder.Services.RegisterGlobalEnumKeyDictionarySerializer();
        /// ]]>
        /// </code>
        ///         </example>
        ///     </remarks>
        /// </summary>
        public IServiceCollection RegisterGlobalEnumKeyDictionarySerializer()
        {
            if (Interlocked.CompareExchange(ref _enumDictionarySerializerRegistered, 1, 0) != 0)
            {
                return services;
            }
            // 使用序列化提供程序,只对"键为枚举"的字典生效。
            // 旧实现直接注册开放泛型定义,会接管所有字典类型,导致 Dictionary<string, X> 等因违反 TKey : Enum 约束而无法序列化
            BsonSerializer.RegisterSerializationProvider(new EnumKeyDictionarySerializationProvider());
            return services;
        }
    }
}