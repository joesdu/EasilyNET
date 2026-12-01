// ReSharper disable UnusedMember.Global
// ReSharper disable UnusedType.Global

namespace EasilyNET.WebCore.JsonConverters;

/// <summary>
///     <para xml:lang="en">
///     JSON converter for <see cref="decimal" /> and nullable <see cref="decimal" /> data types (used to convert string types of
///     numbers to backend-recognizable <see cref="decimal" /> type)
///     </para>
///     <para xml:lang="zh"><see cref="decimal" /> 和可空 <see cref="decimal" /> 数据类型的 JSON 转换器（用于将字符串类型的数字转换为后端可识别的 <see cref="decimal" /> 类型）</para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">Handles both <c>decimal</c> and <c>decimal?</c>. Malformed input raises <see cref="System.Text.Json.JsonException" /> (HTTP 400 in ASP.NET Core) instead of silently becoming null.</para>
///     <para xml:lang="zh">同时处理 <c>decimal</c> 与 <c>decimal?</c>。非法输入抛出 <see cref="System.Text.Json.JsonException" />(在 ASP.NET Core 中表现为 400),不再静默变为 null。</para>
/// </remarks>
public sealed class DecimalJsonConverter() : ValueAndNullableJsonConverterFactory<decimal>(new DecimalValueConverter());
