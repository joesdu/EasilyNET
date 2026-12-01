// ReSharper disable UnusedMember.Global
// ReSharper disable UnusedType.Global

namespace EasilyNET.WebCore.JsonConverters;

/// <summary>
///     <para xml:lang="en">
///     JSON converter for <see cref="TimeOnly" /> and nullable <see cref="TimeOnly" /> types (used to convert string types of time
///     to backend-recognizable <see cref="TimeOnly" /> type)
///     </para>
///     <para xml:lang="zh"><see cref="TimeOnly" /> 和可空 <see cref="TimeOnly" /> 类型的 JSON 转换器（用于将字符串类型的时间转换为后端可识别的 <see cref="TimeOnly" /> 类型）</para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">Handles both <c>TimeOnly</c> and <c>TimeOnly?</c>. Malformed input raises <see cref="System.Text.Json.JsonException" /> (HTTP 400 in ASP.NET Core) instead of silently becoming null.</para>
///     <para xml:lang="zh">同时处理 <c>TimeOnly</c> 与 <c>TimeOnly?</c>。非法输入抛出 <see cref="System.Text.Json.JsonException" />(在 ASP.NET Core 中表现为 400),不再静默变为 null。</para>
/// </remarks>
public sealed class TimeOnlyJsonConverter() : ValueAndNullableJsonConverterFactory<TimeOnly>(new TimeOnlyValueConverter());
