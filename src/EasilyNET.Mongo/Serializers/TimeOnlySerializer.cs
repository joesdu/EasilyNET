using System.Globalization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

// ReSharper disable UnusedType.Global

namespace EasilyNET.Mongo.Serializers;

/// <summary>
///     <para xml:lang="en">
///     Legacy-compatible <see cref="TimeOnly" /> serializer that stores the value as a human-readable string (the scheme used by earlier versions of
///     this library). It is <b>opt-in</b>: without registration the MongoDB driver's official
///     <see cref="MongoDB.Bson.Serialization.Serializers.TimeOnlySerializer" /> (Int64 ticks) is used.
///     </para>
///     <para xml:lang="zh">
///     兼容旧版本的 <see cref="TimeOnly" /> 序列化器,以便于阅读的字符串存储(本库早期版本的方案)。需要<b>手动注册</b>才会生效;
///     未注册时使用 MongoDB 驱动官方的 <see cref="MongoDB.Bson.Serialization.Serializers.TimeOnlySerializer" />(Int64 Ticks)。
///     </para>
///     <remarks>
///         <para xml:lang="en">
///         Reading is tolerant: legacy strings (the configured format, or any invariant time string including 7 fractional digits) and the official
///         numeric representations are both accepted, so collections that contain a mix of both formats can be read. Writing uses the string format,
///         unless <c>writeOfficialFormat</c> is <see langword="true" />, which writes the official Int64 ticks — use that to migrate existing data to the
///         official format, then remove the registration.
///         </para>
///         <para xml:lang="zh">
///         读取是宽容的: 旧字符串(配置的格式,或任何不变区域性的时间字符串,含 7 位小数)与官方数值表示都能读取,因此新旧格式混存的集合也可正常读取。
///         写入使用字符串格式;若 <c>writeOfficialFormat</c> 为 <see langword="true" />,则写入官方的 Int64 Ticks——可借此把已有数据迁移到官方格式,
///         迁移完成后移除注册即可。
///         </para>
///         <para xml:lang="en">Only one serializer per type can be registered globally; register it before any MongoDB usage.</para>
///         <para xml:lang="zh">同一类型全局只能注册一个序列化器,请在使用 MongoDB 之前注册。</para>
///         <example>
///             <code>
/// <![CDATA[
/// // 兼容旧数据(字符串格式)
/// builder.Services.RegisterLegacyTimeOnlySerializer();
/// // 迁移: 可读取旧字符串,写入时改为官方格式
/// builder.Services.RegisterLegacyTimeOnlySerializer(writeOfficialFormat: true);
/// ]]>
/// </code>
///         </example>
///     </remarks>
/// </summary>
public sealed class TimeOnlySerializerAsString : StructSerializerBase<TimeOnly>
{
    /// <summary>
    ///     <para xml:lang="en">The legacy default string format</para>
    ///     <para xml:lang="zh">旧版默认的字符串格式</para>
    /// </summary>
    public const string DefaultFormat = "HH:mm:ss.ffffff";

    private static readonly TimeOnlySerializer Official = new();
    private readonly string _format;
    private readonly bool _writeOfficialFormat;

    /// <summary>
    ///     <para xml:lang="en">Creates the serializer with the legacy default format <see cref="DefaultFormat" /></para>
    ///     <para xml:lang="zh">使用旧版默认格式 <see cref="DefaultFormat" /> 创建序列化器</para>
    /// </summary>
    public TimeOnlySerializerAsString() : this(DefaultFormat) { }

    /// <summary>
    ///     <para xml:lang="en">Creates the serializer with the given string format</para>
    ///     <para xml:lang="zh">使用指定的字符串格式创建序列化器</para>
    /// </summary>
    /// <param name="format">
    ///     <para xml:lang="en">Time format</para>
    ///     <para xml:lang="zh">时间格式</para>
    /// </param>
    public TimeOnlySerializerAsString(string format) : this(format, false) { }

    /// <summary>
    ///     <para xml:lang="en">Creates the serializer</para>
    ///     <para xml:lang="zh">创建序列化器</para>
    /// </summary>
    /// <param name="format">
    ///     <para xml:lang="en">Time format used for legacy strings</para>
    ///     <para xml:lang="zh">旧字符串使用的时间格式</para>
    /// </param>
    /// <param name="writeOfficialFormat">
    ///     <para xml:lang="en">Write the official Int64 ticks instead of strings (migration mode)</para>
    ///     <para xml:lang="zh">写入官方 Int64 Ticks 而不是字符串(迁移模式)</para>
    /// </param>
    public TimeOnlySerializerAsString(string format, bool writeOfficialFormat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        _format = format;
        _writeOfficialFormat = writeOfficialFormat;
    }

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, TimeOnly value)
    {
        if (_writeOfficialFormat)
        {
            Official.Serialize(context, args, value);
            return;
        }
        context.Writer.WriteString(value.ToString(_format, CultureInfo.InvariantCulture));
    }

    /// <inheritdoc />
    public override TimeOnly Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        if (context.Reader.GetCurrentBsonType() != BsonType.String)
        {
            // 官方表示(Int64/Int32/Double Ticks 或文档形式)交给官方序列化器
            return Official.Deserialize(context, args);
        }
        var time = context.Reader.ReadString();
        if (TimeOnly.TryParseExact(time, _format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) ||
            TimeOnly.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
        {
            return result;
        }
        throw new BsonSerializationException($"Invalid TimeOnly value: {time}. Expected format: {_format}");
    }
}

/// <summary>
///     <para xml:lang="en"><see cref="TimeOnly" /> serialization method, stored as Ticks</para>
///     <para xml:lang="zh"><see cref="TimeOnly" /> 序列化方式,存储为 Ticks</para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">
///     Obsolete: the MongoDB driver's official <see cref="MongoDB.Bson.Serialization.Serializers.TimeOnlySerializer" /> is used by default and stores
///     exactly the same Int64 ticks. Remove the registration; existing data stays readable.
///     </para>
///     <para xml:lang="zh">
///     已过时: 驱动官方的 <see cref="MongoDB.Bson.Serialization.Serializers.TimeOnlySerializer" /> 默认生效,且存储的同样是 Int64 Ticks。
///     删除注册即可,已有数据不受影响。
///     </para>
/// </remarks>
[Obsolete("The MongoDB driver's built-in TimeOnlySerializer is used by default and stores the same Int64 ticks. Remove this registration.")]
public sealed class TimeOnlySerializerAsTicks : StructSerializerBase<TimeOnly>
{
    private static readonly TimeOnlySerializer Official = new();

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, TimeOnly value) => Official.Serialize(context, args, value);

    /// <inheritdoc />
    public override TimeOnly Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) => Official.Deserialize(context, args);
}
