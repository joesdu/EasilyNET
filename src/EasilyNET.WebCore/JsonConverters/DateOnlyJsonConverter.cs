// ReSharper disable UnusedMember.Global
// ReSharper disable UnusedType.Global

namespace EasilyNET.WebCore.JsonConverters;

/// <summary>
///     <para xml:lang="en">
///     JSON converter for <see cref="DateOnly" /> and nullable <see cref="DateOnly" /> types (used to convert string types of dates to
///     backend-recognizable
///     <see cref="DateOnly" /> type)
///     </para>
///     <para xml:lang="zh"><see cref="DateOnly" /> 和可空 <see cref="DateOnly" /> 类型的 JSON 转换器（用于将字符串类型的日期转换为后端可识别的 <see cref="DateOnly" /> 类型）</para>
/// </summary>
/// <example>
///     <code>
/// <![CDATA[
///  builder.Services.AddControllers().AddJsonOptions(c => c.JsonSerializerOptions.Converters.Add(new DateOnlyJsonConverter()));
///  ]]>
///  </code>
/// </example>
/// <remarks>
///     <para xml:lang="en">Handles both <c>DateOnly</c> and <c>DateOnly?</c>. Malformed input raises <see cref="System.Text.Json.JsonException" /> (HTTP 400 in ASP.NET Core) instead of silently becoming null.</para>
///     <para xml:lang="zh">同时处理 <c>DateOnly</c> 与 <c>DateOnly?</c>。非法输入抛出 <see cref="System.Text.Json.JsonException" />(在 ASP.NET Core 中表现为 400),不再静默变为 null。</para>
/// </remarks>
public sealed class DateOnlyJsonConverter() : ValueAndNullableJsonConverterFactory<DateOnly>(new DateOnlyValueConverter());
