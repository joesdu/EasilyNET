// ReSharper disable UnusedMember.Global
// ReSharper disable UnusedType.Global

namespace EasilyNET.WebCore.JsonConverters;

/// <summary>
///     <para xml:lang="en">
///     JSON converter for <see cref="DateTime" /> and nullable <see cref="DateTime" /> types (used to convert string types of <see cref="DateTime" /> to
///     backend-recognizable date and time types)
///     </para>
///     <para xml:lang="zh"><see cref="DateTime" /> 和可空 <see cref="DateTime" /> 类型的 JSON 转换器（用于将字符串类型的 <see cref="DateTime" /> 转换为后端可识别的时间类型）</para>
/// </summary>
/// <example>
///     <code>
/// <![CDATA[
///  builder.Services.AddControllers().AddJsonOptions(c => c.JsonSerializerOptions.Converters.Add(new DateTimeConverter()));
///  ]]>
///  </code>
/// </example>
/// <remarks>
///     <para xml:lang="en">Handles both <c>DateTime</c> and <c>DateTime?</c>. Malformed input raises <see cref="System.Text.Json.JsonException" /> (HTTP 400 in ASP.NET Core) instead of silently becoming null.</para>
///     <para xml:lang="zh">同时处理 <c>DateTime</c> 与 <c>DateTime?</c>。非法输入抛出 <see cref="System.Text.Json.JsonException" />(在 ASP.NET Core 中表现为 400),不再静默变为 null。</para>
/// </remarks>
public sealed class DateTimeJsonConverter() : ValueAndNullableJsonConverterFactory<DateTime>(new DateTimeValueConverter());
