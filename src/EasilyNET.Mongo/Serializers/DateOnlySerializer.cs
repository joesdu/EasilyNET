using System.Globalization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

// ReSharper disable UnusedType.Global

namespace EasilyNET.Mongo.Serializers;

/// <summary>
///     <para xml:lang="en">
///     Legacy-compatible <see cref="DateOnly" /> serializer that stores the value as a human-readable string (the scheme used by earlier versions of
///     this library). It is <b>opt-in</b>: without registration the MongoDB driver's official
///     <see cref="MongoDB.Bson.Serialization.Serializers.DateOnlySerializer" /> is used, which stores a BSON date (UTC midnight).
///     </para>
///     <para xml:lang="zh">
///     兼容旧版本的 <see cref="DateOnly" /> 序列化器,以便于阅读的字符串存储(本库早期版本的方案)。需要<b>手动注册</b>才会生效;
///     未注册时使用 MongoDB 驱动官方的 <see cref="MongoDB.Bson.Serialization.Serializers.DateOnlySerializer" />,存储为 BSON 日期(UTC 零点)。
///     </para>
///     <remarks>
///         <para xml:lang="en">
///         Reading is tolerant: strings in the configured format (or <c>yyyy-MM-dd</c>) and the official representations (BSON date, Int64 ticks) are all
///         accepted. Writing uses the string format, unless <c>writeOfficialFormat</c> is <see langword="true" />, which writes the official BSON date —
///         use that to migrate existing data, then remove the registration.
///         </para>
///         <para xml:lang="zh">
///         读取是宽容的: 配置格式(或 <c>yyyy-MM-dd</c>)的字符串与官方表示(BSON 日期、Int64 Ticks)都能读取。写入使用字符串格式;
///         若 <c>writeOfficialFormat</c> 为 <see langword="true" />,则写入官方的 BSON 日期——可借此迁移已有数据,迁移完成后移除注册即可。
///         </para>
///         <para xml:lang="en">
///         Note: a collection that mixes strings and BSON dates cannot be filtered, range-queried or sorted consistently, because the driver renders
///         <see cref="DateOnly" /> filter values in the registered representation. Keep this serializer until the data is migrated.
///         </para>
///         <para xml:lang="zh">
///         注意: 字符串与 BSON 日期混存的集合无法被一致地过滤、范围查询或排序,因为驱动按当前注册的表示渲染 <see cref="DateOnly" /> 查询值。
///         在数据迁移完成前请保留该序列化器。
///         </para>
///         <example>
///             <code>
/// <![CDATA[
/// // 兼容旧数据(字符串格式)
/// builder.Services.RegisterLegacyDateOnlySerializer();
/// // 迁移: 可读取旧字符串,写入时改为官方格式
/// builder.Services.RegisterLegacyDateOnlySerializer(writeOfficialFormat: true);
/// ]]>
/// </code>
///         </example>
///     </remarks>
/// </summary>
public sealed class DateOnlySerializerAsString : StructSerializerBase<DateOnly>
{
    /// <summary>
    ///     <para xml:lang="en">The legacy default string format</para>
    ///     <para xml:lang="zh">旧版默认的字符串格式</para>
    /// </summary>
    public const string DefaultFormat = "yyyy-MM-dd";

    private static readonly DateOnlySerializer Official = new();
    private readonly string _format;
    private readonly bool _writeOfficialFormat;

    /// <summary>
    ///     <para xml:lang="en">Creates the serializer with the legacy default format <see cref="DefaultFormat" /></para>
    ///     <para xml:lang="zh">使用旧版默认格式 <see cref="DefaultFormat" /> 创建序列化器</para>
    /// </summary>
    public DateOnlySerializerAsString() : this(DefaultFormat) { }

    /// <summary>
    ///     <para xml:lang="en">Creates the serializer with the given string format</para>
    ///     <para xml:lang="zh">使用指定的字符串格式创建序列化器</para>
    /// </summary>
    /// <param name="format">
    ///     <para xml:lang="en">Date format</para>
    ///     <para xml:lang="zh">日期格式</para>
    /// </param>
    public DateOnlySerializerAsString(string format) : this(format, false) { }

    /// <summary>
    ///     <para xml:lang="en">Creates the serializer</para>
    ///     <para xml:lang="zh">创建序列化器</para>
    /// </summary>
    /// <param name="format">
    ///     <para xml:lang="en">Date format used for legacy strings</para>
    ///     <para xml:lang="zh">旧字符串使用的日期格式</para>
    /// </param>
    /// <param name="writeOfficialFormat">
    ///     <para xml:lang="en">Write the official BSON date instead of strings (migration mode)</para>
    ///     <para xml:lang="zh">写入官方 BSON 日期而不是字符串(迁移模式)</para>
    /// </param>
    public DateOnlySerializerAsString(string format, bool writeOfficialFormat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        _format = format;
        _writeOfficialFormat = writeOfficialFormat;
    }

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, DateOnly value)
    {
        if (_writeOfficialFormat)
        {
            Official.Serialize(context, args, value);
            return;
        }
        context.Writer.WriteString(value.ToString(_format, CultureInfo.InvariantCulture));
    }

    /// <inheritdoc />
    public override DateOnly Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        if (context.Reader.GetCurrentBsonType() != BsonType.String)
        {
            // 官方表示(BSON 日期、Int64 Ticks 或文档形式)交给官方序列化器
            return Official.Deserialize(context, args);
        }
        var str = context.Reader.ReadString();
        if (DateOnly.TryParseExact(str, _format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) ||
            DateOnly.TryParseExact(str, DefaultFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
        {
            return result;
        }
        throw new BsonSerializationException($"Invalid DateOnly value: {str}. Expected format: {_format}");
    }
}

/// <summary>
///     <para xml:lang="en"><see cref="DateOnly" /> serialization method, using Ticks to record the date</para>
///     <para xml:lang="zh"><see cref="DateOnly" /> 序列化方式,使用Ticks来记录日期</para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">
///     Obsolete: the storage is identical to the driver's official <c>new DateOnlySerializer(BsonType.Int64)</c>. Register that instead, or switch to the
///     official default (BSON date) — the official serializer also reads existing tick values.
///     </para>
///     <para xml:lang="zh">
///     已过时: 存储格式与驱动官方的 <c>new DateOnlySerializer(BsonType.Int64)</c> 完全相同,请改为注册它;或改用官方默认方案(BSON 日期)——
///     官方序列化器同样能读取已有的 Ticks 数据。
///     </para>
/// </remarks>
[Obsolete("Storage is identical to the driver's built-in new DateOnlySerializer(BsonType.Int64). Register that instead, or use the official default (BSON date).")]
public sealed class DateOnlySerializerAsTicks : StructSerializerBase<DateOnly>
{
    private static readonly DateOnlySerializer OfficialTicks = new(BsonType.Int64);

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, DateOnly value) => OfficialTicks.Serialize(context, args, value);

    /// <inheritdoc />
    public override DateOnly Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) => OfficialTicks.Deserialize(context, args);
}
