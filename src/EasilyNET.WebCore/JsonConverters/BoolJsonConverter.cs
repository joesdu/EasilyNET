// ReSharper disable UnusedMember.Global
// ReSharper disable UnusedType.Global

namespace EasilyNET.WebCore.JsonConverters;

/// <summary>
///     <para xml:lang="en">
///     JSON converter for <see cref="bool" />  and nullable <see cref="bool" /> types (used to convert string types <see langword="true" /> or
///     <see langword="false" /> to backend-recognizable boolean types)
///     </para>
///     <para xml:lang="zh">
///     <see cref="bool" /> 和可空 <see cref="bool" /> 类型的 JSON 转换器（用于将字符串类型的 <see langword="true" /> 或 <see langword="false" /> 转换为后端可识别的
///     <see cref="bool" /> 类型）
///     </para>
/// </summary>
/// <example>
///     <code>
/// <![CDATA[
///  builder.Services.AddControllers().AddJsonOptions(c => c.JsonSerializerOptions.Converters.Add(new BoolConverter()));
///  ]]>
///  </code>
/// </example>
/// <remarks>
///     <para xml:lang="en">Handles both <c>bool</c> and <c>bool?</c>. Malformed input raises <see cref="System.Text.Json.JsonException" /> (HTTP 400 in ASP.NET Core) instead of silently becoming null.</para>
///     <para xml:lang="zh">同时处理 <c>bool</c> 与 <c>bool?</c>。非法输入抛出 <see cref="System.Text.Json.JsonException" />(在 ASP.NET Core 中表现为 400),不再静默变为 null。</para>
/// </remarks>
public sealed class BoolJsonConverter() : ValueAndNullableJsonConverterFactory<bool>(new BoolValueConverter());
